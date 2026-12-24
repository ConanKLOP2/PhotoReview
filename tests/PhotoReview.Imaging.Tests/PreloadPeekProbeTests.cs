using System.Collections.Concurrent;
using PhotoReview.Core.Caching;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Diagnostics;

namespace PhotoReview.Imaging.Tests;

/// <summary>IMG-PRELOAD-DOUBLE-KICK-PROMOTE: scheduler probes must not reorder the LRU.</summary>
[Trait("Category", "HotPath")]
public sealed class PreloadPeekProbeTests
{
    [Fact(DisplayName = "BoundedLruCache.TryPeek finds the entry without refreshing its recency; TryGet does")]
    public void TryPeek_DoesNotPromote()
    {
        var cache = new BoundedLruCache<string, string>(2, _ => 1);
        cache.Set("a", "A");
        cache.Set("b", "B");

        Assert.True(cache.TryPeek("a", out var peeked));
        Assert.Equal("A", peeked);
        cache.Set("c", "C"); // evicts the least recently used: still "a" after a peek
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out _));

        cache.Set("d", "D"); // "b" was promoted by TryGet, so "c" goes
        Assert.False(cache.TryPeek("c", out _));
        Assert.True(cache.TryPeek("b", out _));
    }

    [Fact(DisplayName = "A scheduler pass over a fully cached folder probes with the non-promoting lookup only")]
    public async Task SchedulerPass_NeverUsesThePromotingLookup()
    {
        var target = new CachedTarget(400);
        using var scheduler = new PreloadScheduler(target, new ReviewMetrics(), () => target.Entries,
            new PreloadOptions(WorkerCount: 4, FullFolderThresholdBytes: 1_000_000_000L) { Window = new PreloadWindow(8, 2) },
            new FakeMemoryProbe(true));

        await scheduler.PreloadAroundAsync(200).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(target.Peeks >= 390, $"peeks={target.Peeks}");
        Assert.Equal(0, target.Promotes);
    }

    private sealed class CachedTarget : IPreloadTarget
    {
        private readonly Dictionary<string, CatalogEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);
        private int _peeks;
        private int _promotes;

        public CachedTarget(int count)
        {
            var written = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Entries = Enumerable.Range(0, count)
                .Select(i => new CatalogEntry($@"C:\peek-probe\img-{i:D4}.jpg").WithMetadata(1000 + i, written)).ToArray();
            foreach (var e in Entries) _byPath[e.Path] = e;
        }

        public CatalogEntry[] Entries { get; }
        public int Peeks => Volatile.Read(ref _peeks);
        public int Promotes => Volatile.Read(ref _promotes);
        public int CacheCount => Entries.Length;
        public long CacheBytes => 0;

        public bool TryGetCachedPreview(string path) { Interlocked.Increment(ref _promotes); return true; }
        public bool TryGetCachedPreview(ImageCacheKey key) { Interlocked.Increment(ref _promotes); return true; }
        public bool PeekCachedPreview(ImageCacheKey key) { Interlocked.Increment(ref _peeks); return true; }
        public ImageCacheKey GetCurrentCacheKey(string path) => GetCurrentCacheKey(_byPath[path]);
        public ImageCacheKey GetCurrentCacheKey(CatalogEntry entry) => ImageCacheKey.Create(entry, false, new DecodeBox(100, 100));
        public Task PreloadAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
