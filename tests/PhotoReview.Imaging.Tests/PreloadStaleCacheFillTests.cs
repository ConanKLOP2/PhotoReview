using System.Collections.Concurrent;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Diagnostics;

namespace PhotoReview.Imaging.Tests;

/// <summary>IMG-STALE-CACHE-FILL: previews of another folder/box must not stop a whole-folder warm-up of the open folder.</summary>
[Trait("Category", "HotPath")]
public sealed class PreloadStaleCacheFillTests
{
    private const long Threshold = 1_000_000_000L;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(20);

    [Theory(DisplayName = "A cache filled by stale previews is trimmed once, then the whole folder is warmed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StaleBytes_DoNotBlockWholeFolderWarmUp(bool trimFreesBytes)
    {
        var target = new FakeTarget(300) { Bytes = (long)(Threshold * 0.95), FreedByTrim = trimFreesBytes ? (long)(Threshold * 0.95) : 0 };
        using var scheduler = new PreloadScheduler(target, new ReviewMetrics(), () => target.Entries,
            new PreloadOptions(WorkerCount: 4, FullFolderThresholdBytes: Threshold) { Window = new PreloadWindow(8, 2) },
            new FakeMemoryProbe(true));

        await scheduler.PreloadAroundAsync(150).WaitAsync(Guard);

        Assert.Equal(1, target.TrimCalls);
        Assert.Equal(trimFreesBytes ? 299 : 10, target.PreloadedPaths.Count); // window 8 ahead + 2 behind, or everything
    }

    private sealed class FakeTarget : IPreloadTarget
    {
        private readonly ConcurrentDictionary<string, byte> _cached = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CatalogEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);
        private int _trimCalls;

        public FakeTarget(int count)
        {
            var written = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Entries = Enumerable.Range(0, count)
                .Select(i => new CatalogEntry($@"C:\stale-fill\img-{i:D4}.jpg").WithMetadata(1000 + i, written)).ToArray();
            foreach (var e in Entries) _byPath[e.Path] = e;
        }

        public CatalogEntry[] Entries { get; }
        public long Bytes { get => Volatile.Read(ref _bytes); set => Volatile.Write(ref _bytes, value); }
        public long FreedByTrim { get; set; }
        public int TrimCalls => Volatile.Read(ref _trimCalls);
        public ConcurrentDictionary<string, byte> PreloadedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int CacheCount => _cached.Count;
        public long CacheBytes => Bytes;
        private long _bytes;

        public long TrimStaleCache(IReadOnlyList<CatalogEntry> entries, DecodeBox box)
        {
            Interlocked.Increment(ref _trimCalls);
            var freed = FreedByTrim;
            Bytes = Math.Max(0, Bytes - freed);
            return freed;
        }

        public bool TryGetCachedPreview(string path) => _cached.ContainsKey(path);
        public bool TryGetCachedPreview(ImageCacheKey key) => _cached.ContainsKey(key.Path);
        public ImageCacheKey GetCurrentCacheKey(string path) => GetCurrentCacheKey(_byPath[path]);
        public ImageCacheKey GetCurrentCacheKey(CatalogEntry entry) => ImageCacheKey.Create(entry, false, new DecodeBox(100, 100));

        public async Task PreloadAsync(string path, CancellationToken cancellationToken = default)
        {
            PreloadedPaths[path] = 0;
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            _cached.TryAdd(GetCurrentCacheKey(path).Path, 0);
        }
    }
}
