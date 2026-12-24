using System.IO;

namespace PhotoReview.Imaging.Tests.Caching;

[Trait("Category", "HotPath")]
public sealed class ThumbnailCacheTests : IDisposable
{
    private static readonly byte[] ValidPng1x1 = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private readonly string _tempDir;
    private readonly string _diskDir;
    private readonly string _imagePath;
    private readonly string _jpegWithThumbnailPath;
    private readonly string _jpegWithoutThumbnailPath;

    public ThumbnailCacheTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PhotoReview-ThumbTests-" + Guid.NewGuid().ToString("N"));
        _diskDir = Path.Combine(_tempDir, "disk");
        Directory.CreateDirectory(_diskDir);
        _imagePath = Path.Combine(_tempDir, "test.png");
        File.WriteAllBytes(_imagePath, ValidPng1x1);

        _jpegWithThumbnailPath = Path.Combine(_tempDir, "with-thumb.jpg");
        File.WriteAllBytes(_jpegWithThumbnailPath, EmbeddedThumbnailJpegFixture.CreateWithThumbnail(mainSize: 64, thumbnailSize: 16));

        _jpegWithoutThumbnailPath = Path.Combine(_tempDir, "without-thumb.jpg");
        File.WriteAllBytes(_jpegWithoutThumbnailPath, EmbeddedThumbnailJpegFixture.CreateWithoutThumbnail(size: 64));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    [Fact(DisplayName = "Constructor validates arguments")]
    public void ConstructorValidatesArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxDiskBytes: 0));
    }

    [Fact(DisplayName = "GetAsync returns IDecodedImage and serves from RAM on second call")]
    public async Task GetAsyncReturnsDecodedImageAndCachesInRam()
    {
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024);

        var first = await cache.GetAsync(_jpegWithThumbnailPath, null);
        Assert.NotNull(first);
        Assert.True(first!.PixelWidth > 0);
        Assert.True(first.EstimatedBytes > 0);

        var second = await cache.GetAsync(_jpegWithThumbnailPath, null);
        Assert.Same(first, second);
    }

    [Fact(DisplayName = "A thumbnail PNG already in the disk cache is served without reading the source's embedded thumbnail")]
    public async Task GetAsyncServesAnExistingDiskCacheEntry()
    {
        ThumbnailCacheFiles.Write(_diskDir, _jpegWithThumbnailPath, ValidPng1x1);
        var readerCalls = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024, embeddedThumbnailReader: (path, ct) =>
        {
            Interlocked.Increment(ref readerCalls);
            return Task.FromResult(EmbeddedThumbnailReader.TryRead(path, PixelBufferImageCodec.Instance));
        });

        var image = await cache.GetAsync(_jpegWithThumbnailPath, null);

        Assert.NotNull(image);
        Assert.Equal(1, image!.PixelWidth); // the 1x1 cached PNG, not the 16px embedded thumbnail
        Assert.Equal(0, readerCalls);
    }

    [Fact(DisplayName = "ClearMemory drops RAM cache entries")]
    public async Task ClearMemoryDropsRamCache()
    {
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024);

        var first = await cache.GetAsync(_jpegWithThumbnailPath, null);
        cache.ClearMemory();
        var second = await cache.GetAsync(_jpegWithThumbnailPath, null);

        Assert.NotSame(first, second);
    }

    [Fact(DisplayName = "On a cache miss, GetAsync returns the JPEG's embedded EXIF thumbnail, not a full source decode")]
    public async Task GetAsyncReturnsEmbeddedThumbnailOnMiss()
    {
        // The embedded thumbnail (16px) and the main frame (64px) are deliberately different
        // sizes: if this ever fell back to a full source decode, PixelWidth would be 64, not 16.
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024);

        var thumbnail = await cache.GetAsync(_jpegWithThumbnailPath, null);

        Assert.NotNull(thumbnail);
        Assert.Equal(16, thumbnail!.PixelWidth);
        Assert.Equal(16, thumbnail.PixelHeight);
        // perf(dims): the reader already parsed the *main* frame's header (to read the embedded
        // thumbnail from it), so OriginalWidth/Height report the main image's real size (64) --
        // not the embedded thumbnail's own size (16) that PixelWidth/Height report above.
        Assert.Equal(64, thumbnail.OriginalWidth);
        Assert.Equal(64, thumbnail.OriginalHeight);
    }

    private sealed class RecordingLog : PhotoReview.Core.Abstractions.ILog
    {
        private readonly List<string> _errors = [];
        public bool Enabled => true;
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { lock (_errors) _errors.Add(message); }
        public string[] Errors { get { lock (_errors) return [.. _errors]; } }
    }

    [Fact(DisplayName = "A corrupt cached thumbnail that cannot be deleted logs the failed delete instead of swallowing it")]
    public async Task CorruptCachedThumbnailThatCannotBeDeleted_LogsTheFailedDelete()
    {
        var log = new RecordingLog();
        // The entry exists before the cache starts (BG-08: a directory without a .png at start-up skips the disk branch).
        var cached = ThumbnailCacheFiles.Write(_diskDir, _jpegWithThumbnailPath, ValidPng1x1);
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024, log: log);

        // Corrupt the file, then hold it open without FileShare.Delete: reading still works (and fails to decode), deleting cannot.
        File.WriteAllBytes(cached, [1, 2, 3, 4]);
        using var hold = new FileStream(cached, FileMode.Open, FileAccess.Read, FileShare.Read);
        await cache.GetAsync(_jpegWithThumbnailPath, null);

        Assert.Contains(log.Errors, e => e.Contains("Delete failed", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "The embedded-thumbnail reader is used instead of a full source decode -- proven via an injected fake")]
    public async Task GetAsyncNeverPerformsAFullSourceDecodeOnMiss()
    {
        var readerCalls = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            _diskDir,
            maxRamBytes: 16 * 1024 * 1024,
            embeddedThumbnailReader: (path, ct) =>
            {
                Interlocked.Increment(ref readerCalls);
                return Task.FromResult(EmbeddedThumbnailReader.TryRead(path, PixelBufferImageCodec.Instance));
            });

        await cache.GetAsync(_jpegWithThumbnailPath, null);

        Assert.Equal(1, readerCalls);
    }

    [Fact(DisplayName = "A source with no embedded EXIF thumbnail produces no thumbnail (not a full decode fallback)")]
    public async Task GetAsyncReturnsNullWhenSourceHasNoEmbeddedThumbnail()
    {
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024);

        var thumbnail = await cache.GetAsync(_jpegWithoutThumbnailPath, null);

        Assert.Null(thumbnail);
    }

    [Fact(DisplayName = "A non-JPEG source (no EXIF thumbnails at all) produces no thumbnail")]
    public async Task GetAsyncReturnsNullForNonJpegSource()
    {
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _diskDir, maxRamBytes: 16 * 1024 * 1024);

        var thumbnail = await cache.GetAsync(_imagePath, null); // .png fixture from the constructor

        Assert.Null(thumbnail);
    }

    [Fact(DisplayName = "Q-R29 C: GetAsync with the caller's stat keys by that version -- the same key a fresh stat gives, a new one for a changed file")]
    public async Task GetAsyncWithKnownStat_KeysByThatVersion()
    {
        var readerCalls = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            _diskDir,
            maxRamBytes: 16 * 1024 * 1024,
            embeddedThumbnailReader: (path, ct) =>
            {
                Interlocked.Increment(ref readerCalls);
                return Task.FromResult(EmbeddedThumbnailReader.TryRead(path, PixelBufferImageCodec.Instance));
            });
        var info = new FileInfo(_jpegWithThumbnailPath);
        var current = new PhotoReview.Core.Abstractions.FileStat(info.Length, info.LastWriteTimeUtc);

        var first = await cache.GetAsync(_jpegWithThumbnailPath, current);
        // The stat-free key equals the fresh-stat key for an unchanged file: RAM (and the disk cache) keep hitting.
        var viaFreshStat = await cache.GetAsync(_jpegWithThumbnailPath, null);
        Assert.Same(first, viaFreshStat);
        Assert.Equal(1, readerCalls);

        // A different version (as the navigation's stat reports after an edit) must never hit the old entry, although
        // the file on disk is unchanged here: the key comes from the stat passed in, not from a stat of its own.
        var edited = new PhotoReview.Core.Abstractions.FileStat(info.Length + 1, info.LastWriteTimeUtc.AddSeconds(1));
        var second = await cache.GetAsync(_jpegWithThumbnailPath, edited);
        Assert.NotSame(first, second);
        Assert.Equal(2, readerCalls);
    }
}

