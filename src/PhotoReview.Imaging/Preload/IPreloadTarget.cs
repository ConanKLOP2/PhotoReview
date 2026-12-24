using PhotoReview.Core.Catalog;

namespace PhotoReview.Imaging.Preload;

/// <summary>
/// Abstraction of the target preview cache that PreloadScheduler warms and queries.
/// </summary>
public interface IPreloadTarget
{
    bool TryGetCachedPreview(string path);
    bool TryGetCachedPreview(ImageCacheKey key);

    /// <summary>
    /// IMG-PRELOAD-DOUBLE-KICK-PROMOTE: same answer as <see cref="TryGetCachedPreview(ImageCacheKey)"/> but must not refresh the
    /// entry's recency. The scheduler probes every image of the folder per pass; promoting them reorders eviction by scan order.
    /// Defaults to the promoting lookup for targets without an LRU.
    /// </summary>
    bool PeekCachedPreview(ImageCacheKey key) => TryGetCachedPreview(key);

    Task PreloadAsync(string path, CancellationToken cancellationToken = default);
    ImageCacheKey GetCurrentCacheKey(string path);

    /// <summary>Reuses the entry's Length/LastWriteUtc (from the folder scan) instead of stat-ing the path.</summary>
    ImageCacheKey GetCurrentCacheKey(CatalogEntry entry);
    int CacheCount { get; }
    long CacheBytes { get; }

    /// <summary>
    /// perf(preload): viewer decodes (the image being navigated to) running right now.
    /// While non-zero, preload holds back to its burst concurrency so the viewer's decode gets the CPU.
    /// Default 0 for targets without a viewer (test fakes).
    /// </summary>
    int ActiveViewerDecodes => 0;

    /// <summary>
    /// Q-R17: decoded size of the cached preview for <paramref name="key"/>, or null when it is not
    /// cached. Feeds the measured whole-folder estimate. Default null for targets without real sizes.
    /// </summary>
    long? CachedPreviewBytes(ImageCacheKey key) => null;

    /// <summary>
    /// True when the on-disk preview cache holds an entry for <paramref name="key"/>, so a decode would read it
    /// instead of the original (the source-bytes prefetch is skipped then). Default false for targets without one.
    /// </summary>
    bool HasDiskCachedPreview(ImageCacheKey key) => false;

    /// <summary>
    /// IMG-STALE-CACHE-FILL: drops cached previews that can no longer be hit because they belong to another folder than
    /// <paramref name="entries"/> or to a decode box other than <paramref name="box"/>, so the whole-folder fill limit measures
    /// the open folder only. Returns the bytes freed. Default 0 for targets without a real cache.
    /// </summary>
    long TrimStaleCache(IReadOnlyList<CatalogEntry> entries, DecodeBox box) => 0;
}
