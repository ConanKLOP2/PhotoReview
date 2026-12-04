using System.IO;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Imaging.Tests.Fixtures;

namespace PhotoReview.Imaging.Tests.Caching;

/// <summary>
/// Disk-cache and lifecycle fault paths of PreviewImageService, in the default (non-Slow) gate: every shape of unusable
/// .pv4 entry must be a miss that is re-decoded from the source, and concurrent readers racing cache clears must all
/// still get a valid image.
/// </summary>
[Trait("Category", "HotPath")]
public sealed class PreviewImageServiceFaultTests : IDisposable
{
    private readonly TempRoot _root = new("preview-faults");
    private readonly string _source;

    public PreviewImageServiceFaultTests()
    {
        _source = Path.Combine(_root.Dir("source"), "a.png");
        File.WriteAllBytes(_source, TestImages.OpaquePng); // opaque: a translucent preview is never disk-cached
    }

    public void Dispose() => _root.Dispose();

    private static PreviewImageService NewService(ReviewMetrics metrics, string diskDir, int width = 32) =>
        new(metrics, () => false, () => width, PixelBufferImageCodec.Instance, capacityBytes: 64L * 1024 * 1024, diskCacheDirectory: diskDir);

    /// <summary>Decodes once with a fresh service so its persist worker writes the entry, and returns that entry's path and bytes.</summary>
    private async Task<(string Path, byte[] Bytes)> WriteEntryAsync(string diskDir)
    {
        var writer = NewService(new ReviewMetrics(), diskDir);
        await writer.GetPreviewAsync(_source);
        await writer.ShutdownPersistWorkersAsync(); // returns only after the queued write completed
        Assert.True(await writer.WaitForPruneAsync(TimeSpan.FromSeconds(10)));
        var path = Assert.Single(Directory.GetFiles(diskDir, "*.pv4"));
        return (path, await File.ReadAllBytesAsync(path));
    }

    public static TheoryData<string> BrokenEntries() =>
    [
        "zero-bytes",
        "one-byte",
        "header-only",
        "cut-mid-payload",
        "bad-magic",
        "future-version",
        "orientation-0",
        "backend-255",
        "width-negative",
        "exif-length-past-eof",
        "garbage-payload",
        // Header, EXIF block and end-of-image marker are all valid, so PreviewCacheFile.Read reaches the WIC decoder,
        // which then rejects the payload with whatever exception type it picks (not only IO/NotSupported/FileFormat).
        "garbage-with-eoi",
        "jpeg-soi-garbage-eoi",
        "jpeg-header-mangled-eoi",
        // WP-04: "damaged-exif-segment" moved to DamagedExifSegment_PixelsIntact_IsAHit -- WIC decodes the pixels without parsing
        // the APP1 segment (WPF's BitmapImage failed in EndInit with ArgumentException), so such an entry is a valid hit now.
    ];

    private static byte[] Break(string kind, byte[] valid)
    {
        var bytes = (byte[])valid.Clone();
        switch (kind)
        {
            case "zero-bytes": return [];
            case "one-byte": return [(byte)'P'];
            case "header-only": return bytes[..24];
            case "cut-mid-payload": return bytes[..(bytes.Length - Math.Max(4, bytes.Length / 3))];
            case "bad-magic": bytes[0] = (byte)'X'; break;
            case "future-version": bytes[4] = (byte)(PreviewCacheFile.CurrentVersion + 1); break;
            case "orientation-0": bytes[6] = 0; break;
            case "backend-255": bytes[5] = 255; break;
            case "width-negative": bytes[11] = 0x80; break;
            case "exif-length-past-eof": bytes[24] = 0xFF; bytes[25] = 0x03; break; // 1023: within the codec maximum, beyond the file
            case "garbage-payload": for (var i = 26; i < bytes.Length; i++) bytes[i] = (byte)(i * 31); break;
            case "garbage-with-eoi":
                for (var i = 26; i < bytes.Length; i++) bytes[i] = (byte)(i * 31 | 1);
                bytes[^2] = 0xFF; bytes[^1] = 0xD9;
                break;
            case "jpeg-soi-garbage-eoi":
                for (var i = 26; i < bytes.Length; i++) bytes[i] = (byte)(i * 31 | 1);
                bytes[26] = 0xFF; bytes[27] = 0xD8; bytes[28] = 0xFF; bytes[29] = 0xE0;
                bytes[^2] = 0xFF; bytes[^1] = 0xD9;
                break;
            case "jpeg-header-mangled-eoi":
                // Keep the payload's SOI and tail, zero the middle (frame header/tables/scan data).
                for (var i = 40; i < bytes.Length - 2; i++) bytes[i] = 0;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }

        return bytes;
    }

    [Theory(DisplayName = "An unusable .pv4 entry of any shape is a miss: the preview is decoded from the source again and the bad entry is replaced or removed")]
    [MemberData(nameof(BrokenEntries))]
    public async Task BrokenEntry_IsAMiss(string kind)
    {
        var diskDir = _root.Dir("disk-" + kind);
        var (entry, valid) = await WriteEntryAsync(diskDir);
        var broken = Break(kind, valid);
        await File.WriteAllBytesAsync(entry, broken);

        var metrics = new ReviewMetrics();
        var reader = NewService(metrics, diskDir);
        var image = await reader.GetPreviewAsync(_source);
        await reader.ShutdownPersistWorkersAsync();
        await reader.WaitForPruneAsync(TimeSpan.FromSeconds(10));
        var snapshot = metrics.Snapshot();

        Assert.True(image.PixelWidth > 0 && image.PixelHeight > 0);
        Assert.Equal(1, snapshot.SourceReads);
        Assert.Equal(0, snapshot.DiskCacheHits);
        // Whatever is at the entry path now must not be the broken bytes any more (deleted, or rewritten by the fresh decode).
        if (File.Exists(entry)) Assert.False((await File.ReadAllBytesAsync(entry)).AsSpan().SequenceEqual(broken), "the broken entry was left in place");
    }

    [Fact(DisplayName = "WP-04: an entry whose JPEG carries a damaged EXIF segment but intact pixels is a disk hit with the clean entry's pixels")]
    public async Task DamagedExifSegment_PixelsIntact_IsAHit()
    {
        var diskDir = _root.Dir("disk-damaged-exif");
        var (entry, valid) = await WriteEntryAsync(diskDir);
        var clean = PreviewCacheFile.ReadAsDecodedImage(entry, PixelBufferImageCodec.Instance);
        using var cleanPixels = (PhotoReview.Imaging.Pixels.PixelBuffer)clean.PlatformImage;
        await File.WriteAllBytesAsync(entry, DamagedJpegFixture.WithBrokenExifSegment(valid, soiOffset: 26));

        var metrics = new ReviewMetrics();
        var reader = NewService(metrics, diskDir);
        var image = await reader.GetPreviewAsync(_source);
        await reader.ShutdownPersistWorkersAsync();
        var snapshot = metrics.Snapshot();

        Assert.Equal(0, snapshot.SourceReads);
        Assert.Equal(1, snapshot.DiskCacheHits);
        using var served = PhotoReview.TestSupport.Windows.PixelAssert.FromBitmapSource(
            image.ToBitmap(), PhotoReview.Imaging.Pixels.PixelLayout.Bgr32);
        PhotoReview.TestSupport.Windows.PixelAssert.Equal(cleanPixels, served, compareUnusedByte: false);
    }
    [Fact(DisplayName = "An entry file that another process holds open exclusively is a miss (the source is decoded), not an error")]
    public async Task LockedEntry_FallsBackToSource()
    {
        var diskDir = _root.Dir("disk-locked");
        var (entry, _) = await WriteEntryAsync(diskDir);
        await using var held = new FileStream(entry, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var metrics = new ReviewMetrics();
        var reader = NewService(metrics, diskDir);
        var image = await reader.GetPreviewAsync(_source);
        await reader.ShutdownPersistWorkersAsync();

        Assert.True(image.PixelWidth > 0);
        Assert.Equal(1, metrics.Snapshot().SourceReads);
    }

    [Fact(DisplayName = "Readers racing ClearCache, ClearDisk and EvictCachedPath all get a valid image and the service ends quiescent")]
    public async Task ReadersRacingClears_AllGetImages()
    {
        var diskDir = _root.Dir("disk-race");
        var service = NewService(new ReviewMetrics(), diskDir);
        using var barrier = new Barrier(7);
        var stop = 0;
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();

        var readers = Enumerable.Range(0, 6).Select(worker => Task.Run(async () =>
        {
            barrier.SignalAndWait();
            for (var i = 0; i < 60; i++)
            {
                try
                {
                    var image = await service.GetPreviewAsync(_source);
                    if (image.PixelWidth <= 0) failures.Add("empty image");
                }
                catch (Exception ex) { failures.Add($"worker {worker}: {ex.GetType().Name}: {ex.Message}"); }
            }
        })).ToArray();
        var clearer = Task.Run(() =>
        {
            barrier.SignalAndWait();
            var round = 0;
            while (Volatile.Read(ref stop) == 0)
            {
                switch (round++ % 3)
                {
                    case 0: service.ClearCache(); break;
                    case 1: service.ClearDisk(); break;
                    default: service.EvictCachedPath(_source); break;
                }
            }
        });

        await Task.WhenAll(readers);
        Volatile.Write(ref stop, 1);
        await clearer;
        await service.ShutdownPersistWorkersAsync();
        await service.WaitForPruneAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(failures);
        Assert.False(service.HasInflightPreview(service.GetCurrentCacheKey(_source)));
    }

    [Fact(DisplayName = "Threads hammering more images than the RAM cache holds always get valid images, and the cache never exceeds its byte budget")]
    public async Task LruThrash_StaysWithinBudget_AndCorrect()
    {
        var folder = _root.Dir("thrash-source");
        var files = Enumerable.Range(0, 12).Select(i =>
        {
            var path = Path.Combine(folder, $"img{i}.png");
            File.WriteAllBytes(path, TestImages.OpaquePng);
            return path;
        }).ToArray();
        var diskDir = _root.Dir("thrash-disk");
        // 32x32 previews cost 4096 bytes each; the budget holds about three.
        var service = new PreviewImageService(new ReviewMetrics(), () => false, () => 32, PixelBufferImageCodec.Instance, capacityBytes: 3 * 4096 + 100,
            diskCacheDirectory: diskDir, disableDiskCacheOverride: true);
        using var barrier = new Barrier(8);
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            var rng = new Random(worker);
            barrier.SignalAndWait();
            for (var i = 0; i < 150; i++)
            {
                var image = await service.GetPreviewAsync(files[rng.Next(files.Length)]);
                if (image.PixelWidth != 32) failures.Add($"width {image.PixelWidth}");
                if (service.CacheBytes > service.CapacityBytes) failures.Add($"cache {service.CacheBytes} > budget {service.CapacityBytes}");
            }
        })));
        await service.ShutdownPersistWorkersAsync();

        Assert.Empty(failures);
        Assert.InRange(service.CacheCount, 1, 4);
    }

    /// <summary>Decodes for real but only after the test says so, so the test can change the source while the decode is "in flight".</summary>
    private sealed class GatedDecoder(ManualResetEventSlim entered, ManualResetEventSlim release) : IImageDecoder
    {
        private readonly WicDirectDecoder _inner = new(PixelBufferImageCodec.Instance);

        public IDecodedImage Decode(DecodeRequest request)
        {
            var decoded = _inner.Decode(request); // reads the OLD content first ...
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("test gate never released");
            return decoded;                       // ... and returns it after the source was replaced
        }

        public ImageInfo ReadInfo(string path) => _inner.ReadInfo(path);
    }

    [Fact(DisplayName = "A source replaced while its decode is in flight: the stale pixels are never cached in RAM or persisted to disk, and the next request decodes the new file")]
    public async Task SourceReplacedDuringDecode_IsNeverCachedOrPersisted()
    {
        var path = Path.Combine(_root.Dir("replaced"), "changing.png");
        await File.WriteAllBytesAsync(path, TestImages.OpaquePng);
        var diskDir = _root.Dir("replaced-disk");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var service = new PreviewImageService(new ReviewMetrics(), () => false, () => 32, PixelBufferImageCodec.Instance, capacityBytes: 64L * 1024 * 1024,
            diskCacheDirectory: diskDir, decoder: new GatedDecoder(entered, release));

        var pending = service.GetPreviewAsync(path);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        // Same size, later timestamp: only the identity check can tell the new file from the old one.
        await File.WriteAllBytesAsync(path, TestImages.OpaquePng);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(10));
        release.Set();

        await Assert.ThrowsAsync<IOException>(() => pending);
        await service.ShutdownPersistWorkersAsync();
        Assert.Equal(0, service.CacheCount);
        Assert.Empty(Directory.GetFiles(diskDir, "*.pv4"));

        // The failure is not sticky: the next request keys on the new identity and succeeds (the gate stays open).
        var service2 = new PreviewImageService(new ReviewMetrics(), () => false, () => 32, PixelBufferImageCodec.Instance, capacityBytes: 64L * 1024 * 1024,
            diskCacheDirectory: diskDir, disableDiskCacheOverride: true, decoder: new GatedDecoder(entered, release));
        Assert.True((await service2.GetPreviewAsync(path)).PixelWidth > 0);
        Assert.False(service.HasInflightPreview(service.GetCurrentCacheKey(path)));
    }

    private sealed class RecordingDecoder : IImageDecoder
    {
        private readonly WicDirectDecoder _inner = new(PixelBufferImageCodec.Instance);
        public bool? SawPreReadBytes { get; private set; }

        public IDecodedImage Decode(DecodeRequest request)
        {
            SawPreReadBytes = request.Bytes.HasValue;
            return _inner.Decode(request);
        }

        public ImageInfo ReadInfo(string path) => _inner.ReadInfo(path);
    }

    [Theory(DisplayName = "The source is pre-read into memory only when the source-bytes cache could hold it: a larger file is decoded by streaming, not read whole into RAM just to be dropped")]
    [InlineData(100_000, true)]
    [InlineData(60, false)]
    public async Task OversizedSource_IsNotPreReadIntoMemory(long cacheCapacity, bool expectPreRead)
    {
        var path = Path.Combine(_root.Dir("preread-" + cacheCapacity), "big.png");
        await File.WriteAllBytesAsync(path, TestImages.OpaquePng);
        Assert.True(new FileInfo(path).Length > 60 && new FileInfo(path).Length < 100_000);
        var decoder = new RecordingDecoder();
        var service = new PreviewImageService(new ReviewMetrics(), () => false, () => 32, PixelBufferImageCodec.Instance, capacityBytes: 64L * 1024 * 1024,
            diskCacheDirectory: _root.Dir("preread-disk-" + cacheCapacity), disableDiskCacheOverride: true, decoder: decoder,
            sourceBytesCache: new SourceBytesCache(cacheCapacity));

        var image = await service.GetPreviewAsync(path);

        Assert.True(image.PixelWidth > 0);
        Assert.Equal(expectPreRead, decoder.SawPreReadBytes);
    }
}
