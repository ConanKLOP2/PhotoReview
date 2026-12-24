using System.Collections.Concurrent;
using System.Diagnostics;
using PhotoReview.Core.Catalog;
using PhotoReview.Imaging.Decoding.Wic;
using System.Threading.Channels;
using PhotoReview.Imaging.Pixels;
using PhotoReview.Core.Caching;
using PhotoReview.Core.Localization;

namespace PhotoReview.Imaging.Caching;

/// <summary>
/// Owns preview decode, the bounded RAM cache, in-flight decode de-duplication and
/// the cache invalidation epoch. Extracted from MainWindow so the decode/cache
/// contract can be exercised without constructing a WPF window.
/// The current loading mode and target decode box are supplied by the caller
/// (they are UI/settings state) instead of being read from MainWindow.
/// </summary>
public sealed class PreviewImageService : IPreloadTarget
{
    private readonly BoundedLruCache<ImageCacheKey, IDecodedImage> _cache;
    // Single-token channel = async cancellable gate (same non-disposable pattern as _viewerSlots).
    private readonly Channel<byte> _originalDecodeGate = CreateSlotTokens(1);
    private readonly ConcurrentDictionary<(ImageCacheKey Key, long Epoch), Lazy<Task<IDecodedImage>>> _previewLoads = new();
    // IMG-02: bounded (entry-count LRU; each entry is a key plus two ints) so a multi-day session over
    // very large libraries cannot grow this for the life of the process.
    private readonly BoundedLruCache<ImageCacheKey, (int Width, int Height)> _originalDimensions;
    /// <summary>Default entry cap for the original-dimensions cache.</summary>
    public const int DefaultOriginalDimensionsCapacity = 200_000;
    private readonly object _cacheLifecycleGate = new();
    private long _cacheEpoch;
    private readonly ReviewMetrics _metrics;
    private readonly Func<bool> _isOriginalLoadingMode;
    private readonly Func<DecodeBox> _targetDecodeBox;
    private readonly string _diskCacheDirectory;

    /// <summary>Effective (post-clamp) RAM budget of the preview cache; use it for full-folder preload decisions.</summary>
    public long CapacityBytes { get; }
    private readonly DiskCacheStore _diskStore;
    private readonly Func<DecoderBackend> _currentBackend;
    private readonly IImageDecoderFactory? _decoderFactory;
    private readonly IImageDecoder _decoder;
    // Perf: decoders (WicDirectDecoder, TurboJpegDecoder, and the
    // FallbackImageDecoder wrapping them) hold no mutable instance state -- every field is
    // readonly and every COM/native handle is scoped to a single Decode() call -- so they are
    // safe to share across concurrent decodes. Caching one instance per backend avoids
    // reconstructing (and, for TurboJpeg, Activator.CreateInstance-ing) a fresh
    // FallbackImageDecoder + primary/fallback pair on every single preview decode.
    private readonly ConcurrentDictionary<DecoderBackend, IImageDecoder> _decodersByBackend = new();
    private readonly ILog _log;
    // D10: precedence is the explicit test parameter, then the diagnostic environment
    // variable, then "disk cache enabled" (unset behavior). Read once in the constructor so
    // a mid-process environment change never makes DecodeAndCacheAsync and PersistToDiskCache
    // disagree about whether the disk cache is on.
    private readonly bool _disableDiskCache;
    private readonly SourceBytesCache? _sourceBytesCache;
    private readonly ISourceReader _sourceReader;
    private readonly IImageDecoder? _rawFullDecoder;
    private readonly Lazy<IImageDecoder?>? _rawFullDecoderLazy;
    private readonly Func<bool> _isRawFullDecodeEnabled;

    public DiskCacheStore DiskStore => _diskStore;
    public string DiskDirectory => _diskCacheDirectory;

    // Persistence (PNG-encode + write + prune) runs outside the decode semaphore, so it
    // needs its own bound: without one, a preload burst spawns one Task.Run per decoded
    // preview with no cap, competing with live decodes for CPU/disk and keeping each
    // bitmap's closure (and the RAM it references) alive until its write finishes.
    // A small fixed worker pool with a bounded queue caps that instead (a preview that finds it full is parked, see _persistDeferred).
    private const int PersistWorkerCount = 2;
    private const int PersistQueueCapacity = 16; // queued bitmaps stay alive outside the RAM cache budget until written
    // WP-04: the queue holds the decoded image itself (framework-agnostic); the worker borrows/copies its pixels through
    // _platformCodec (C-02 ToPixels) only when it actually writes.
    private readonly Channel<(IDecodedImage Image, string CachePath, long Epoch)> _persistQueue =
        Channel.CreateBounded<(IDecodedImage, string, long)>(
            new BoundedChannelOptions(PersistQueueCapacity) { FullMode = BoundedChannelFullMode.Wait }); // Wait: a full TryWrite returns false (DropWrite returned true and silently lost the item)
    // IMG-PERSIST-PRIORITY-DROP: a preview that found the queue full used to be dropped for good (the next session re-read its
    // source). Only its identity is parked here (no bitmap, so no RAM held outside the cache budget); a worker that has caught up
    // fetches the bitmap from the RAM cache again, or skips it when it was evicted meanwhile.
    private const int PersistDeferredCapacity = 4096;
    private readonly ConcurrentQueue<(ImageCacheKey Key, string CachePath, long Epoch)> _persistDeferred = new();
    private int _persistDeferredCount;
    private readonly IPlatformImageCodec _platformCodec;
    private readonly Task[] _persistWorkers;

    // Newest epoch that started writing each cache path. A worker that went stale mid-write deletes its file only while it is
    // still the newest writer of that path: a newer-epoch worker may have replaced the file, and deleting that would lose a
    // current entry. Guarded by itself; entries are removed when the last in-flight writer of the path finishes.
    private readonly Dictionary<string, (long Epoch, int Writers)> _persistOwnerEpochs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Width-only overload (height unconstrained), kept for benchmark profiles and tests that pin
    /// a single decode width. The app wires the viewport box overload instead.
    /// </summary>
    public PreviewImageService(
        ReviewMetrics metrics,
        Func<bool> isOriginalLoadingMode,
        Func<int> targetDecodeWidth,
        IPlatformImageCodec platformCodec,
        long capacityBytes = 16L * 1024 * 1024 * 1024,
        string? diskCacheDirectory = null,
        long diskCacheCapacityBytes = 4L * 1024 * 1024 * 1024,
        bool? disableDiskCacheOverride = null,
        IImageDecoder? decoder = null,
        ILog? log = null,
        Func<DecoderBackend>? currentBackend = null,
        IImageDecoderFactory? decoderFactory = null,
        SourceBytesCache? sourceBytesCache = null,
        int originalDimensionsCapacity = DefaultOriginalDimensionsCapacity,
        int? cacheRamPercent = null,
        PreloadWindow? preloadWindow = null,
        ISourceReader? sourceReader = null,
        IImageDecoder? rawFullDecoder = null,
        Func<bool>? isRawFullDecodeEnabled = null,
        Func<IImageDecoder?>? rawFullDecoderFactory = null)
        : this(metrics, isOriginalLoadingMode, WidthOnly(targetDecodeWidth), platformCodec, capacityBytes, diskCacheDirectory,
            diskCacheCapacityBytes, disableDiskCacheOverride, decoder, log, currentBackend, decoderFactory, sourceBytesCache,
            originalDimensionsCapacity, cacheRamPercent, preloadWindow, sourceReader, rawFullDecoder, isRawFullDecodeEnabled, rawFullDecoderFactory)
    {
    }

    private static Func<DecodeBox> WidthOnly(Func<int> targetDecodeWidth)
    {
        ArgumentNullException.ThrowIfNull(targetDecodeWidth);
        return () => new DecodeBox(targetDecodeWidth(), 0);
    }

    /// <param name="targetDecodeBox">
    /// Preview decode box (device pixels) read on every key build; previews decode to the largest
    /// size inside it (see <see cref="DecodeBox.Fit"/>). <see cref="DecodeBox.Unbounded"/> = full size.
    /// </param>
    public PreviewImageService(
        ReviewMetrics metrics,
        Func<bool> isOriginalLoadingMode,
        Func<DecodeBox> targetDecodeBox,
        IPlatformImageCodec platformCodec,
        long capacityBytes = 16L * 1024 * 1024 * 1024,
        string? diskCacheDirectory = null,
        long diskCacheCapacityBytes = 4L * 1024 * 1024 * 1024,
        bool? disableDiskCacheOverride = null,
        IImageDecoder? decoder = null,
        ILog? log = null,
        Func<DecoderBackend>? currentBackend = null,
        IImageDecoderFactory? decoderFactory = null,
        SourceBytesCache? sourceBytesCache = null,
        int originalDimensionsCapacity = DefaultOriginalDimensionsCapacity,
        int? cacheRamPercent = null,
        PreloadWindow? preloadWindow = null,
        ISourceReader? sourceReader = null,
        IImageDecoder? rawFullDecoder = null,
        Func<bool>? isRawFullDecodeEnabled = null,
        Func<IImageDecoder?>? rawFullDecoderFactory = null)
    {
        // WP-04/WP-06: disk-cache reads/writes go through PixelBuffer + WIC; this codec turns pixels into the platform image the
        // presenter shows and back. Required (no default): the shell passes PixelBufferImageCodec.
        _platformCodec = platformCodec ?? throw new ArgumentNullException(nameof(platformCodec));
        _sourceReader = sourceReader ?? PhysicalSourceReader.Instance;
        _rawFullDecoder = rawFullDecoder;
        // Null result = no full-decode backend available (same meaning as a null rawFullDecoder); resolved once, on first need.
        if (rawFullDecoder is null && rawFullDecoderFactory is not null) _rawFullDecoderLazy = new Lazy<IImageDecoder?>(rawFullDecoderFactory);
        _isRawFullDecodeEnabled = isRawFullDecodeEnabled ?? (() => false);
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _isOriginalLoadingMode = isOriginalLoadingMode ?? throw new ArgumentNullException(nameof(isOriginalLoadingMode));
        _targetDecodeBox = targetDecodeBox ?? throw new ArgumentNullException(nameof(targetDecodeBox));
        _currentBackend = currentBackend ?? (() => DecoderBackend.Wpf);
        _diskCacheDirectory = diskCacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoReview", "cache");
        _log = log ?? NullLog.Instance;
        // perf(cache) v4: single-file entries (see PreviewCacheFile), no ".meta" companion.
        _diskStore = new DiskCacheStore(_diskCacheDirectory, "*.pv4", diskCacheCapacityBytes, _log);
        // F-IMG-4: a capacity of 0 (or less) means "preview disk cache off": no reads, writes or prunes (a 0-byte quota
        // would otherwise write every entry and immediately prune it). An explicit override still wins.
        _disableDiskCache = disableDiskCacheOverride
            ?? (diskCacheCapacityBytes <= 0 || Environment.GetEnvironmentVariable("PHOTOREVIEW_DIAG_DISABLE_DISKCACHE") == "1");
        _decoderFactory = decoderFactory;
        _sourceBytesCache = sourceBytesCache;
        // No decoder and no factory: WIC Direct with the injected codec (WP-06: this assembly has no WPF decoder).
        _decoder = decoder ?? (_decoderFactory?.Create(_currentBackend()) ?? new WicDirectDecoder(_platformCodec, _sourceReader));
        _originalDimensions = new BoundedLruCache<ImageCacheKey, (int Width, int Height)>(
            originalDimensionsCapacity, _ => 1);
        // IMG-11: clamp to the user's share of physical RAM (or half of it without a percent) and log what is in effect.
        capacityBytes = ResolveCapacity(capacityBytes, cacheRamPercent, RamBudgetPolicy.GetPhysicalMemoryBytes(),
            sourceBytesCache?.CapacityBytes, out var budgetLine, preloadWindow);
        CapacityBytes = capacityBytes;
        _log.Info(budgetLine);
        _cache = new BoundedLruCache<ImageCacheKey, IDecodedImage>(
            capacityBytes, image => image.EstimatedBytes);
        // Two workers: enough to keep the disk-cache warm without letting persistence
        // saturate CPU/disk against live decodes. The production singleton in MainWindow
        // runs these for the process lifetime and never shuts them down (each write is
        // already atomic, so there's nothing to lose on process exit); a short-lived
        // instance (e.g. one benchmark run) should call ShutdownPersistWorkersAsync
        // instead of leaking these tasks and everything their closures hold alive.
        _persistWorkers = new Task[PersistWorkerCount];
        for (var i = 0; i < PersistWorkerCount; i++) _persistWorkers[i] = RunPersistWorkerAsync();
        ScheduleLegacyCacheCleanup();
    }

    /// <summary>
    /// Effective preview-cache capacity plus the start-up "Memory budgets" log line. With a <paramref name="ramPercent"/>
    /// and known RAM, the budget is that percent (clamped to [system minimum, 90]) minus the source-bytes cache; otherwise
    /// <paramref name="requestedBytes"/> clamped to half of physical RAM (IMG-11, R2-A-06).
    /// </summary>
    internal static long ResolveCapacity(long requestedBytes, int? ramPercent, long physicalBytes, long? sourceBytesCapacity,
        out string logLine, PreloadWindow? preloadWindow = null)
    {
        const long mib = 1024 * 1024;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var source = sourceBytesCapacity ?? 0;
        var sourcePart = sourceBytesCapacity is null
            ? ", source-bytes cache off"
            : string.Create(inv, $", source-bytes cache {source / mib} MiB");
        if (ramPercent is { } requestedPercent && physicalBytes > 0)
        {
            // Q-R31: the percent floor follows the user's configured preload window, so a bigger window can never
            // end up with a cache smaller than the previews the scheduler keeps in flight.
            var window = preloadWindow ?? PreloadWindow.Default;
            var percent = RamBudgetPolicy.ClampCachePercent(requestedPercent, physicalBytes, window);
            var capacity = RamBudgetPolicy.PreviewBytesForPercent(percent, physicalBytes, source, window);
            var clampPart = percent != requestedPercent
                ? string.Create(inv, $" (requested {requestedPercent}% clamped to {percent}%; allowed {RamBudgetPolicy.MinimumCachePercent(physicalBytes, window)}-{PhotoReview.Core.Settings.PerformanceOptions.MaxImageCacheRamPercent}%)")
                : "";
            logLine = string.Create(inv,
                $"Memory budgets: preview cache {capacity / mib} MiB; cache share {percent}% of {physicalBytes / mib} MiB physical RAM = {RamBudgetPolicy.BytesForPercent(percent, physicalBytes) / mib} MiB for preview + source-bytes{clampPart}{sourcePart}.");
            return capacity;
        }

        var clamped = Math.Max(1, RamBudgetPolicy.ClampPreviewToPhysicalMemory(requestedBytes, physicalBytes, source));
        var reason = physicalBytes <= 0 ? " (physical RAM unknown: byte budget used)" : "";
        logLine = string.Create(inv, $"Memory budgets: preview cache {clamped / mib} MiB{reason}")
            + (clamped != requestedBytes ? string.Create(inv, $" (clamped from {requestedBytes / mib} MiB to 50% of physical RAM)") : "")
            + sourcePart + ".";
        return clamped;
    }

    // perf(cache): bumping the cache key/file version (preview-v3 -> v4, ".png"+".meta" ->
    // ".pv4") leaves any old-version files behind as dead weight instead of naturally aging out
    // through DiskCacheStore's own quota prune (which only ever scans "*.pv4" now). This sweeps
    // them once, lazily (fire-and-forget from the constructor, never blocks startup) and bounded
    // (a single non-recursive directory listing, capped at LegacyCleanupMaxFiles per extension)
    // so a huge leftover pile from a very old install can't turn this into an unbounded scan.
    private const int LegacyCleanupMaxFiles = 5000;

    /// <summary>The start-up cleanup pass (legacy files + stale temp files) started by the constructor; test seam.</summary>
    internal Task StartupCleanup { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Written into the cache folder once the legacy sweep has run to completion: from then on a start-up never lists the
    /// folder for ".png"/".png.meta" again (a version bump that leaves new legacy files would use a new marker name).
    /// It matches neither "*.pv4" nor "*.tmp", so no prune/clear pattern of the store ever touches it.
    /// </summary>
    internal const string LegacyCleanupMarkerName = "legacy-cleaned-v1.marker";

    private void ScheduleLegacyCacheCleanup()
    {
        if (_disableDiskCache) return;
        var directory = _diskCacheDirectory;
        var log = _log;
        // Runs after the first frames (StartupCleanupDelay): the directory walks compete with the first photo for the disk.
        StartupCleanup = DiskCacheStore.RunAfterStartupDelay(() =>
        {
            CleanupLegacyCacheFiles(directory, log, honorMarker: true);
            // Atomic-write temp files orphaned by a killed process: no prune/clear pattern ever matches them.
            DiskCacheStore.DeleteStaleTempFiles(directory, DateTime.UtcNow, LegacyCleanupMaxFiles, log);
        });
    }

    private static void CleanupLegacyCacheFiles(string directory, ILog log, bool honorMarker)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var marker = Path.Combine(directory, LegacyCleanupMarkerName);
            if (honorMarker && File.Exists(marker)) return;
            var png = 0;
            var failed = false;
            foreach (var path in Directory.EnumerateFiles(directory, "*.png").Take(LegacyCleanupMaxFiles))
            {
                if (!DiskCacheStore.TryDelete(path, log) && File.Exists(path)) failed = true;
                png++;
            }

            var meta = 0;
            foreach (var path in Directory.EnumerateFiles(directory, "*.png.meta").Take(LegacyCleanupMaxFiles))
            {
                if (!DiskCacheStore.TryDelete(path, log) && File.Exists(path)) failed = true;
                meta++;
            }

            // A capped pass, or a delete that failed (locked file), may have left files behind: no marker, the next start continues. Otherwise this never runs again.
            if (!failed && png < LegacyCleanupMaxFiles && meta < LegacyCleanupMaxFiles) File.WriteAllBytes(marker, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { log.Error($"Legacy preview cache cleanup failed: {directory}", ex); }
    }

    /// <summary>
    /// Stops accepting new persist requests and waits for in-flight writes to finish.
    /// Only for short-lived instances (benchmark runs); the production singleton never
    /// calls this â€” see the constructor's comment on why that's intentional.
    /// </summary>
    public Task ShutdownPersistWorkersAsync()
    {
        _persistQueue.Writer.TryComplete();
        return Task.WhenAll(_persistWorkers);
    }

    /// <summary>Test seam: runs on the persist worker right after a write completed, before the stale-epoch re-check (null in production).</summary>
    internal Action? AfterPersistWriteForTests { get; set; }

    private async Task RunPersistWorkerAsync()
    {
        var reader = _persistQueue.Reader;
        while (true)
        {
            if (!reader.TryRead(out var request) && !TryTakeDeferredPersist(out request))
            {
                if (await reader.WaitToReadAsync().ConfigureAwait(false)) continue;
                // Shut down: the queue is closed and empty; write what was parked while it was full, then stop.
                while (TryTakeDeferredPersist(out request)) await PersistOneAsync(request).ConfigureAwait(false);
                return;
            }
            await PersistOneAsync(request).ConfigureAwait(false);
        }
    }

    /// <summary>Next parked preview whose bitmap is still in the RAM cache and not yet on disk, or false when none is left.</summary>
    private bool TryTakeDeferredPersist(out (IDecodedImage Image, string CachePath, long Epoch) request)
    {
        while (_persistDeferred.TryDequeue(out var parked))
        {
            Interlocked.Decrement(ref _persistDeferredCount);
            if (parked.Epoch != Volatile.Read(ref _cacheEpoch)) continue;
            if (!_cache.TryPeek(parked.Key, out var image)) continue;
            if (File.Exists(parked.CachePath)) continue;
            request = (image, parked.CachePath, parked.Epoch);
            return true;
        }
        request = default;
        return false;
    }

    private async Task PersistOneAsync((IDecodedImage Image, string CachePath, long Epoch) request)
    {
        // The folder/cache may have moved on since this was queued (folder switch,
        // Clear Cache): the RAM-cache epoch check upstream only stopped the bitmap
        // from entering _cache, not this write, so re-check before doing any I/O.
        if (request.Epoch != Volatile.Read(ref _cacheEpoch)) return;
        try
        {
            var image = request.Image;
            PixelLease lease;
            try
            {
                lease = _platformCodec.ToPixels(image.PlatformImage);
            }
            catch (ArgumentException)
            {
                // A platform image the codec cannot turn into pixels (a test double, a foreign type) is simply not
                // persisted -- what the pre-WP-04 "PlatformImage is BitmapSource" filter did.
                return;
            }
            using var pixels = lease;
            // IMG-01/Q-R7: JPEG would flatten transparency, so alpha-format previews persist only if no pixel is
            // transparent. Scanned here (background) rather than on the decode path that returns the image.
            if (!PixelOps.IsFullyOpaque(pixels.Pixels)) return;
            ClaimPersistPath(request.CachePath, request.Epoch);
            try
            {
                await PreviewCacheFile.WriteAtomicallyAsync(pixels.Pixels, image.ActualBackend, image.Orientation,
                        image.OriginalWidth, image.OriginalHeight, request.CachePath, opacityVerified: true, exif: image.Exif)
                    .ConfigureAwait(false);
                AfterPersistWriteForTests?.Invoke();
                if (request.Epoch != Volatile.Read(ref _cacheEpoch))
                {
                    // Went stale mid-write (e.g. Clear Cache ran concurrently): don't leave
                    // a freshly-written file for a cache generation that was just cleared.
                    // Unless a newer-epoch worker has since claimed (and rewritten) the same path.
                    DeleteStalePersistFile(request.CachePath, request.Epoch);
                    return;
                }
            }
            finally
            {
                ReleasePersistPath(request.CachePath);
            }
            // Coalesced per directory in DiskCacheStore: concurrent preload workers
            // persisting several previews at once must not each scan the whole directory.
            _diskStore.NoteWritten(request.CachePath);
            _diskStore.SchedulePrune();
        }
        catch (Exception ex)
        {
            // Only 2 workers are started for the process lifetime (never restarted):
            // an uncaught exception here would silently and permanently disable disk
            // persistence instead of just failing this one write.
            _log.Error($"Preview disk cache write failed: {request.CachePath}", ex);
        }
    }

    private void ClaimPersistPath(string cachePath, long epoch)
    {
        lock (_persistOwnerEpochs)
        {
            _persistOwnerEpochs.TryGetValue(cachePath, out var entry);
            _persistOwnerEpochs[cachePath] = (Math.Max(entry.Epoch, epoch), entry.Writers + 1);
        }
    }

    private void ReleasePersistPath(string cachePath)
    {
        lock (_persistOwnerEpochs)
        {
            if (!_persistOwnerEpochs.TryGetValue(cachePath, out var entry)) return;
            // The entry outlives its newest writer while an older one is still in flight: that older (stale) writer must still see
            // that a newer epoch rewrote the path.
            if (entry.Writers <= 1) _persistOwnerEpochs.Remove(cachePath);
            else _persistOwnerEpochs[cachePath] = (entry.Epoch, entry.Writers - 1);
        }
    }

    /// <summary>Deletes a stale write's file unless a newer epoch claimed the path (check and delete are atomic against a claim).</summary>
    private void DeleteStalePersistFile(string cachePath, long epoch)
    {
        lock (_persistOwnerEpochs)
        {
            if (_persistOwnerEpochs.TryGetValue(cachePath, out var entry) && entry.Epoch > epoch) return;
            DiskCacheStore.TryDelete(cachePath);
        }
    }

    public int CacheCount => _cache.Count;
    public long CacheBytes => _cache.CurrentSize;

    public bool IsOriginalLoadingMode() => _isOriginalLoadingMode();

    /// <inheritdoc cref="IPreloadTarget.TrimStaleCache"/>
    public long TrimStaleCache(IReadOnlyList<CatalogEntry> entries, DecodeBox box)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var paths = new HashSet<string>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries) paths.Add(Path.GetFullPath(entry.Path).ToUpperInvariant());
        var before = _cache.CurrentSize;
        // An original (zoom) entry of an open-folder path stays; a fitted preview of another box can never be keyed again.
        _cache.RemoveWhere(key => !paths.Contains(key.Path) || (!key.IsOriginal && key.TargetBox != box));
        return Math.Max(0, before - _cache.CurrentSize);
    }

    /// <summary>The <see cref="ImageSourceKind"/> a key for <paramref name="path"/> carries: RAW containers decode through their embedded preview.</summary>
    private static byte SourceKindFor(string path) =>
        ImageFileTypes.RawExtensions.Contains(Path.GetExtension(path)) ? ImageSourceKind.RawPreview : ImageSourceKind.Standard;

    public ImageCacheKey GetCurrentCacheKey(string path) => GetCurrentCacheKey(path, _targetDecodeBox());

    /// <summary>
    /// P-1 startup: the key <see cref="GetCurrentCacheKey(string)"/> would build once the viewport decode box is
    /// <paramref name="targetBox"/> (the launch file's decode starts before the window exists, from a predicted box).
    /// </summary>
    public ImageCacheKey GetCurrentCacheKey(string path, DecodeBox targetBox)
    {
        var isOriginal = IsOriginalLoadingMode();
        var sourceKind = SourceKindFor(path);
        return ImageCacheKey.Create(path, isOriginal, isOriginal ? DecodeBox.Unbounded : targetBox,
            orientationApplied: true, backend: _currentBackend(), sourceKind: sourceKind);
    }

    public ImageCacheKey GetCurrentCacheKey(CatalogEntry entry)
    {
        var isOriginal = IsOriginalLoadingMode();
        var sourceKind = SourceKindFor(entry.Path);
        return ImageCacheKey.Create(entry, isOriginal, isOriginal ? DecodeBox.Unbounded : _targetDecodeBox(),
            orientationApplied: true, backend: _currentBackend(), sourceKind: sourceKind);
    }

    public Task<IDecodedImage> GetPreviewAsync(string path) => GetPreviewAsync(path, GetCurrentCacheKey(path));

    public Task<IDecodedImage> GetPreviewAsync(string path, ImageCacheKey key) =>
        GetPreviewCoreAsync(path, key, viewer: false, TimeSpan.Zero, CancellationToken.None);

    /// <summary>
    /// perf(preload): the viewer's decode of the image currently being navigated to. Unlike
    /// <see cref="GetPreviewAsync(string, ImageCacheKey)"/> (preload / compare), a new decode started
    /// here (a) never waits for thread-pool threads or preload workers -- it runs on a dedicated,
    /// above-normal-priority thread in one of <see cref="ViewerDecodeSlots"/> viewer slots -- and
    /// (b) is dropped, before it starts, once <paramref name="cancellationToken"/> is cancelled
    /// (the navigation was superseded). <paramref name="startDelay"/> (a key-held burst, see
    /// NavigationPace) waits a little first, so a decode the very next key supersedes is never started.
    /// A decode that has already started can't be interrupted inside the decoder: it runs to completion
    /// and its result is kept in the cache like a preloaded image. Joining an in-flight or cached
    /// preview behaves exactly as <see cref="GetPreviewAsync(string, ImageCacheKey)"/>.
    /// </summary>
    public Task<IDecodedImage> GetViewerPreviewAsync(string path, ImageCacheKey key, CancellationToken cancellationToken, TimeSpan startDelay = default) =>
        GetPreviewCoreAsync(path, key, viewer: true, startDelay, cancellationToken);

    /// <summary>Concurrent viewer decodes: one for the current image plus one spare, so a superseded
    /// viewer decode that is already inside the decoder never blocks the next image's decode.</summary>
    public const int ViewerDecodeSlots = 2;
    // A channel pre-filled with one token per slot is an async, cancellable counting gate (read =
    // acquire, write = release) that, unlike SemaphoreSlim, owns nothing disposable -- this service is
    // a process-lifetime singleton that is not IDisposable.
    private readonly Channel<byte> _viewerSlots = CreateSlotTokens(ViewerDecodeSlots);
    private int _activeViewerDecodes;

    /// <inheritdoc cref="IPreloadTarget.ActiveViewerDecodes"/>
    public int ActiveViewerDecodes => Volatile.Read(ref _activeViewerDecodes);

    private static Channel<byte> CreateSlotTokens(int count)
    {
        var channel = Channel.CreateBounded<byte>(count);
        for (var i = 0; i < count; i++) channel.Writer.TryWrite(0);
        return channel;
    }

    private async Task<IDecodedImage> GetPreviewCoreAsync(string path, ImageCacheKey key, bool viewer, TimeSpan startDelay, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // null: the in-flight decode this call joined belonged to a superseded viewer navigation
            // and was dropped before it started; this caller still wants the image, so start its own.
            var image = await GetPreviewOnceAsync(path, key, viewer, startDelay, cancellationToken).ConfigureAwait(false);
            if (image is not null) return image;
        }
    }

    private async Task<IDecodedImage?> GetPreviewOnceAsync(string path, ImageCacheKey key, bool viewer, TimeSpan startDelay, CancellationToken cancellationToken)
    {
        // Read WPF layout/DPI only on the UI thread. The decode below runs on a worker thread.
        var targetBox = key.TargetBox;
        if (_cache.TryGet(key, out var cached)) { _metrics.RecordCacheHit(); return cached; }
        var cacheEpoch = Volatile.Read(ref _cacheEpoch);
        var loadKey = (key, cacheEpoch);
        // GetOrAdd + Lazy makes "is anyone already loading this key" atomic: a plain
        // TryGetValue-then-set-indexer left a window where two concurrent misses (a
        // preload worker and the viewer, say) could each start their own decode, and
        // whichever's Task.Run finished first could remove the OTHER's still-running
        // entry from the dictionary via a bare TryRemove(key), letting a third caller
        // start yet another redundant decode.
        // GetOrAdd(key, factory) can invoke the factory more than once when callers race,
        // discarding every result but the winner's â€” so a closure flag set inside the
        // factory (e.g. "isNewLoad = true") can report CacheMiss for a caller that actually
        // lost the race and joined someone else's in-flight decode. Constructing the
        // candidate up front and comparing it by reference to what GetOrAdd returns
        // identifies the true winner instead.
        var candidate = new Lazy<Task<IDecodedImage>>(() => viewer
                ? DecodeForViewerAsync(path, key, targetBox, cacheEpoch, startDelay, cancellationToken)
                : DecodeAndCacheAsync(path, key, targetBox, cacheEpoch),
            LazyThreadSafetyMode.ExecutionAndPublication);
        var lazy = _previewLoads.GetOrAdd(loadKey, candidate);
        if (ReferenceEquals(lazy, candidate)) _metrics.RecordCacheMiss(); else _metrics.RecordInflightJoin();
        // D04 perf: a joiner records JoinStart/JoinEnd under its own nav; the shared decode
        // itself is traced once, under the nav of whoever created the Lazy (see DecodeAndCacheAsync).
        long perfJoin = 0; long perfNav = 0; var perfPathId = "";
        if (PhotoReviewPerf.Log.IsEnabled() && !ReferenceEquals(lazy, candidate))
        {
            perfNav = PhotoReviewPerf.NavContext; perfPathId = PhotoReviewPerf.PathId(path);
            PhotoReviewPerf.Log.JoinStart(perfNav, perfPathId);
            perfJoin = Stopwatch.GetTimestamp();
        }
        try { return await lazy.Value.ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ReferenceEquals(lazy, candidate) && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        // The creator of a Preload-priority decode that the RAW full-decode gate refused (DecoderBusyException) failed
        // only for ITS priority. A joiner (often the viewer, which must never show an error for a file that decodes
        // fine) retries with its own decode: the finally below removes the failed Lazy first, so the retry either
        // creates its own (viewer priority waits in the gate instead of failing fast) or joins a fresh one.
        // The creator itself still surfaces the busy signal (PreloadScheduler handles it).
        catch (DecoderBusyException) when (!ReferenceEquals(lazy, candidate))
        {
            return null;
        }
        finally
        {
            _previewLoads.TryRemove(new KeyValuePair<(ImageCacheKey, long), Lazy<Task<IDecodedImage>>>(loadKey, lazy));
            if (perfJoin != 0) PhotoReviewPerf.Log.JoinEnd(perfNav, perfPathId, PhotoReviewPerf.Ms(perfJoin));
        }
    }

    // D04 perf: Task.Run captures the ExecutionContext, so PhotoReviewPerf.NavContext read inside
    // the lambda is the nav of the caller that created the Lazy (viewer token or -1 for preload).
    // Q-R29 option C-2: this path is preload/compare (viewer=false at the call site), so its own
    // source-file open (if any) is tagged Preload -- metadata only, see SourceReadPriority.
    private Task<IDecodedImage> DecodeAndCacheAsync(string path, ImageCacheKey key, DecodeBox targetBox, long cacheEpoch) =>
        Task.Run(() => DecodeAndCache(path, key, targetBox, cacheEpoch, SourceReadPriority.Preload));

    // perf(preload): see GetViewerPreviewAsync. The 1.3 s "thumbnail shown, preview late" outlier at
    // the end of a key-held burst was every superseded navigation's decode still running: each nav
    // Task.Run-ed its own decode with no bound and no cancellation, so ~30 of them (plus 8 preload
    // workers) shared 12 cores, the thread pool had to grow to fit them, and the image the burst
    // stopped on decoded ~5x slower than alone. Here a superseded navigation's decode is dropped
    // unless it already started, at most ViewerDecodeSlots run at once, and they run on dedicated
    // threads so neither preload workers nor thread-pool growth delays them.
    private async Task<IDecodedImage> DecodeForViewerAsync(string path, ImageCacheKey key, DecodeBox targetBox, long cacheEpoch,
        TimeSpan startDelay, CancellationToken cancellationToken)
    {
        if (startDelay > TimeSpan.Zero) await Task.Delay(startDelay, cancellationToken).ConfigureAwait(false);
        await _viewerSlots.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var decoding = false;
        try
        {
            // Last point where superseded work can be dropped: once DecodeAndCache starts it runs to
            // completion (the decoder can't be interrupted) and its result is cached for a later visit.
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _activeViewerDecodes);
            decoding = true;
            return await Task.Factory.StartNew(() =>
            {
                // LongRunning = a dedicated thread (not a pool thread), so raising its priority is
                // safe; it lets the current image win the CPU against the (normal-priority) preload
                // decodes without slowing the UI thread, which stays idle while this runs.
                Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
                return DecodeAndCache(path, key, targetBox, cacheEpoch, SourceReadPriority.Viewer);
            }, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default)
                .ConfigureAwait(false);
        }
        finally
        {
            if (decoding) Interlocked.Decrement(ref _activeViewerDecodes);
            _viewerSlots.Writer.TryWrite(0);
        }
    }

    private IDecodedImage DecodeAndCache(string path, ImageCacheKey key, DecodeBox targetBox, long cacheEpoch, SourceReadPriority priority)
    {
        // Invariant (a runtime guard, not a Debug.Assert: Release must enforce it too): this path decodes previews
        // (Standard / RawPreview keys). RawFullDecode keys are only created by DecodeOriginalAsync, which records its own
        // (EWMA-excluded) sample, so every read recorded below belongs in the decode EWMA.
        if (key.SourceKind == ImageSourceKind.RawFullDecode)
            throw new InvalidOperationException("DecodeAndCache never handles RawFullDecode keys; use DecodeOriginalAsync.");
        var perf = PhotoReviewPerf.Log.IsEnabled();
        var perfNav = perf ? PhotoReviewPerf.NavContext : 0;
        var perfPathId = perf ? PhotoReviewPerf.PathId(path) : "";
        long perfT0 = 0;
        var stopwatch = Stopwatch.StartNew();
        var sourceRead = false;
        // L02: computed lazily -- when the disk cache is disabled (below), nothing ever reads or
        // persists under this path, so hashing the key here on every decode would be pure waste.
        string? cachePath = null;
        IDecodedImage decodedImage;

        // D10: PHOTOREVIEW_DIAG_DISABLE_DISKCACHE=1 measures decode/contention without the
        // disk cache muddying the numbers. Treat the cache as if the file didn't exist -- this
        // never deletes an existing entry, it just skips reading (and, below, persisting) it.
        if (!_disableDiskCache)
            cachePath = GetDiskCachePath(key);

        if (cachePath is not null && File.Exists(cachePath))
        {
            try
            {
                if (perf) perfT0 = Stopwatch.GetTimestamp();
                // perf(cache) v4: one file open, one header read, one decode -- no separate
                // ".meta" companion (see PreviewCacheFile). ActualBackend comes from the header,
                // not key.Backend: a fallback-decoded preview (see the persist condition below)
                // is stored under the requested backend's path but its header truthfully records
                // whichever backend actually produced the pixels.
                var cacheEntry = PreviewCacheFile.Read(cachePath);
                decodedImage = PreviewCacheFile.ToDecodedImage(cacheEntry, _platformCodec);
                _metrics.RecordDiskCacheHit();
                _diskStore.NoteAccessed(cachePath);
                if (perf) PhotoReviewPerf.Log.DiskCacheRead(perfNav, perfPathId, PhotoReviewPerf.Ms(perfT0), cacheEntry.FileBytes);
            }
            // A background prune can delete cachePath between the Exists check above and
            // here; re-checking filesystem state in the catch filter (as this used to do)
            // lets that race turn a plain cache miss into an escaping FileNotFoundException
            // instead of the source fallback below. Catch the actual expected read/decode
            // failure types instead of re-querying state that can change mid-catch.
            // InvalidDataException covers PreviewCacheFile.Read's own header validation (bad
            // magic, a version other than PreviewCacheFile.CurrentVersion, or any other
            // structurally invalid header) -- a version bump makes every older entry take this
            // same "corrupt: delete and re-decode" path instead of needing a migration.
            // A well-framed entry with damaged metadata also fails inside WPF with ArgumentException / InvalidOperationException /
            // COMException etc. (DiskCacheStore.IsCacheEntryFailure), and must be a miss too, not an unopenable image.
            catch (Exception ex) when (DiskCacheStore.IsCacheEntryFailure(ex))
            {
                // Best-effort: TryDelete logs and swallows only IO/access failures; the entry is re-decoded from source below.
                DiskCacheStore.TryDelete(cachePath, _log);
                sourceRead = true;
                decodedImage = DecodeFromSource(path, key.Length, key.Backend, targetBox, perf, perfNav, perfPathId, priority);
            }
        }
        else
        {
            sourceRead = true;
            decodedImage = DecodeFromSource(path, key.Length, key.Backend, targetBox, perf, perfNav, perfPathId, priority);
        }

        // A path can be replaced while decode is in flight. Never publish
        // the old pixels under the new source's identity.
        // D04 perf: Verify is only emitted when the check passes (the throw path is not traced).
        if (perf) perfT0 = Stopwatch.GetTimestamp();
        if (!key.MatchesCurrentSource()) throw UserFacingError.Localized(new IOException($"Image source changed during decode: {path}"), () => Tr.ErrIoSourceChangedDuringDecode(path));
        if (perf) PhotoReviewPerf.Log.Verify(perfNav, perfPathId, PhotoReviewPerf.Ms(perfT0));
        // A degraded fallback (a next-best RAW preview accepted after a larger one failed) is returned to the caller but
        // never cached in RAM or on disk, so the next view retries the better source.
        bool degraded = decodedImage.IsDegradedFallback;
        if (!degraded)
            lock (_cacheLifecycleGate)
                if (cacheEpoch == _cacheEpoch) _cache.Set(key, decodedImage);

        // Perf: every decode through this method (viewer-triggered or preload-triggered -- both
        // share this same path, see IPreloadTarget.PreloadAsync) already knows the source's
        // original (post-orientation) dimensions for free, whether that came from a fresh decode
        // header or a disk-cache hit's stored header. Seeding _originalDimensions here means a
        // later GetOriginalDimensionsAsync for the same source (e.g. ImagePresenter showing
        // "WxH" in the status bar) never needs its own decoder ReadInfo call/file open, as long
        // as the image was already decoded once -- including by a background preload.
        // A downscaled decode whose source size was unknown reports its own small size as "original": never seed that.
        if (DecodedImageSize.HasKnownOriginal(decodedImage))
            _originalDimensions.Set(ImageCacheKey.CreateOriginal(key), (decodedImage.OriginalWidth, decodedImage.OriginalHeight));

        // Only cache previews that actually decoded at the downscaled target width: a
        // fallback to full-resolution (see DecodeWithFallback) must never be persisted under the
        // downscaled cache key, and Original-mode's full-resolution decode is slower to persist
        // than just re-decoding the source JPEG, so it would cost more than it saves.
        //
        // perf(cache): this used to also require decodedImage.ActualBackend == key.Backend,
        // which meant a preview whose *backend-level* decode fell back (e.g. an ICC JPEG the
        // configured TurboJpeg backend can't handle, decoded via FallbackImageDecoder's inner
        // Wpf/WicDirect decoder instead) was never disk-cached at all -- every future open re-ran
        // the same fallback chain from source. GetDiskCachePath already hashes key.Backend (the
        // *requested* backend), so this path is still per-requested-backend; the header just
        // records which backend actually produced the pixels (PreviewCacheFile.ReadResult.ActualBackend
        // above), so a disk-cache hit correctly reports the same ActualBackend a fresh fallback
        // decode would have.
        if (cachePath is not null && sourceRead && !degraded && decodedImage.Downscaled)
            PersistToDiskCache(decodedImage, key, cachePath, cacheEpoch);
        stopwatch.Stop();
        // key.Length is the stat already taken to build the cache key (validated above by
        // MatchesCurrentSource); reusing it avoids a redundant stat just for metrics.
        if (sourceRead)
            _metrics.RecordSourceRead(GetSourceBytesRead(decodedImage, key), stopwatch.ElapsedMilliseconds);
        return decodedImage;
    }

    public bool TryGetCachedPreview(string path, out IDecodedImage image)
    {
        try
        {
            return TryGetCachedPreview(GetCurrentCacheKey(path), out image);
        }
        catch (IOException) { image = default!; return false; }
        catch (UnauthorizedAccessException) { image = default!; return false; }
    }

    /// <summary>Builds the key from the entry's scanned length/write time (no stat) when it carries them.</summary>
    public bool TryGetCachedPreview(CatalogEntry entry, out IDecodedImage image)
    {
        try
        {
            return TryGetCachedPreview(GetCurrentCacheKey(entry), out image);
        }
        catch (IOException) { image = default!; return false; }
        catch (UnauthorizedAccessException) { image = default!; return false; }
    }

    public bool TryGetCachedPreview(ImageCacheKey key, out IDecodedImage image)
    {
        try
        {
            if (_cache.TryGet(key, out var cached))
            {
                image = cached;
                return true;
            }
            image = default!;
            return false;
        }
        catch (IOException) { image = default!; return false; }
        catch (UnauthorizedAccessException) { image = default!; return false; }
    }

    /// <summary>Reuses a key the caller already built instead of stat-ing the path again.</summary>
    public bool HasInflightPreview(ImageCacheKey key) => _previewLoads.ContainsKey((key, Volatile.Read(ref _cacheEpoch)));

    /// <param name="alsoInvalidate">
    /// Runs inside the cache lifecycle lock with the normalized path, so callers can drop
    /// their own key-indexed state (e.g. preloaded keys) atomically with the eviction.
    /// </param>
    public void EvictCachedPath(string path, Action<string>? alsoInvalidate = null)
    {
        var normalized = Path.GetFullPath(path).ToUpperInvariant();
        _sourceBytesCache?.Evict(path); // a moved/deleted file must not keep its raw bytes in RAM (per-path, no global bump)
        // No epoch bump: this drops one path only. Bumping would also discard every in-flight
        // preload/viewer decode of OTHER paths (R2-F-02). A decode of this path that is still in flight
        // may publish one stale entry; keys include length+mtime so it is never served for a new file.
        lock (_cacheLifecycleGate)
        {
            _cache.RemoveWhere(key => string.Equals(key.Path, normalized, StringComparison.Ordinal));
            // FEAT-RENAME R16: the original-size lookup is keyed by the same path; a renamed/moved file must not leave its entry behind.
            _originalDimensions.RemoveWhere(key => string.Equals(key.Path, normalized, StringComparison.Ordinal));
            alsoInvalidate?.Invoke(normalized);
        }
    }

    /// <summary>
    /// WP-21 (INV-2): raised after <see cref="ClearCache"/> dropped the RAM cache, on the calling thread. The Win32 shell clears
    /// its GPU image cache with it (a GPU bitmap must not outlive the CPU entry it was uploaded from). No subscriber = no cost.
    /// </summary>
    public event EventHandler? CacheCleared;

    /// <summary>Bumps the cache epoch and drops every cached bitmap.</summary>
    public void ClearCache()
    {
        lock (_cacheLifecycleGate) { _cacheEpoch++; _cache.Clear(); }
        _originalDimensions.Clear();
        CacheCleared?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Deletes the on-disk preview cache. Bumping the epoch first (also done by
    /// <see cref="ClearCache"/>, harmless to do twice) makes any in-flight persist worker
    /// re-check and skip its write instead of recreating a file this just deleted.
    /// </summary>
    public void ClearDisk()
    {
        lock (_cacheLifecycleGate) { _cacheEpoch++; }
        try
        {
            _diskStore.ClearDirectory();
            // An explicit user action ("Clear Cache"), not a background pass: also sweep any
            // leftover pre-v4 files (".png" + ".png.meta") right away instead of waiting for
            // ScheduleLegacyCacheCleanup's bounded, once-per-process pass.
            CleanupLegacyCacheFiles(_diskCacheDirectory, _log, honorMarker: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { _log.Error($"Preview disk cache clear failed: {_diskCacheDirectory}", ex); }
    }

    public Task<bool> WaitForPruneAsync(TimeSpan timeout) => _diskStore.WaitForPruneAsync(timeout);


    public void ClearSourceBytesCache() => _sourceBytesCache?.Clear();

    private IImageDecoder GetDecoder(DecoderBackend backend) =>
        _decoderFactory is null ? _decoder : _decodersByBackend.GetOrAdd(backend, _decoderFactory.Create);

    private IDecodedImage DecodeFromSource(string path, long sourceLength, DecoderBackend backend, DecodeBox targetBox, bool perf, long perfNav, string perfPathId, SourceReadPriority priority = SourceReadPriority.Viewer)
    {
        ReadOnlyMemory<byte>? preReadBytes = null;
        // A file the byte cache cannot hold is not pre-read here (the WPF/WIC decoders stream it; TurboJpeg still reads it whole
        // itself, which needs the full buffer anyway): pre-reading it would allocate the whole file (LOH, and
        // several at once under preload) only to drop it again.
        var isRawSource = ImageFileTypes.RawExtensions.Contains(Path.GetExtension(path));
        if (!isRawSource && _sourceBytesCache is not null && _sourceBytesCache.CanCache(sourceLength))
        {
            preReadBytes = _sourceBytesCache.GetOrRead(path, priority);
        }
        else if (!isRawSource && Environment.GetEnvironmentVariable("PHOTOREVIEW_DIAG_PREREAD") == "1")
        {
            long readStart = perf ? Stopwatch.GetTimestamp() : 0;
            byte[] bytes;
            using (var fileStream = _sourceReader.OpenSource(path, priority))
            {
                bytes = new byte[fileStream.Length];
                var offset = 0;
                int read;
                while (offset < bytes.Length && (read = fileStream.Read(bytes, offset, bytes.Length - offset)) > 0) offset += read;
            }
            if (perf) PhotoReviewPerf.Log.SourceRead(PhotoReviewPerf.NavContext, PhotoReviewPerf.PathId(path), PhotoReviewPerf.Ms(readStart), bytes.LongLength);
            preReadBytes = bytes;
        }

        _metrics.RecordSourceOpen(path);

        long perfT0 = perf ? Stopwatch.GetTimestamp() : 0;
        var decoded = GetDecoder(backend).Decode(new DecodeRequest(path, targetBox, bytes: preReadBytes, priority: priority));
        if (perf) PhotoReviewPerf.Log.Decode(perfNav, perfPathId, PhotoReviewPerf.Ms(perfT0), targetBox.Width, decoded.Downscaled, !targetBox.IsUnbounded && !decoded.Downscaled);
        return decoded;
    }

    private static long GetSourceBytesRead(IDecodedImage image, ImageCacheKey key) =>
        image is ISourceReadMetrics metrics ? metrics.SourceBytesRead : key.Length;

    /// <summary>
    /// Original (post-orientation) dimensions already known for <paramref name="currentKey"/>'s source
    /// -- seeded by any earlier decode, viewer or preload -- without touching the file.
    /// </summary>
    public bool TryGetKnownOriginalDimensions(ImageCacheKey currentKey, out (int Width, int Height) dimensions) =>
        _originalDimensions.TryGet(ImageCacheKey.CreateOriginal(currentKey), out dimensions);

    /// <summary>Whether an original request for this path will use the configured RAW full decoder now.</summary>
    public bool IsRawFullDecodeRequest(string path) => (_rawFullDecoder is not null || _rawFullDecoderLazy is not null) && _isRawFullDecodeEnabled()
        && ImageFileTypes.RawExtensions.Contains(Path.GetExtension(path))
        && ResolveRawFullDecoder() is not null;

    private IImageDecoder? ResolveRawFullDecoder() => _rawFullDecoder ?? _rawFullDecoderLazy?.Value;

    /// <summary>
    /// feat(zoom) (option A for #43): full-resolution decode of one source for the zoomed viewer.
    /// Unlike <see cref="GetPreviewAsync(string, ImageCacheKey)"/> with an original key, the result is
    /// neither put in the RAM LRU nor the disk cache: a 24 MP original is ~96 MB, so the caller holds at
    /// most the current image's original and drops it on navigation (it must not displace dozens of
    /// preloaded previews from the LRU). The decode runs on a dedicated above-normal-priority thread
    /// (not a pool thread, not a viewer slot -- the next navigation's preview must never wait for it)
    /// and is dropped before it starts once <paramref name="cancellationToken"/> is cancelled; a started
    /// decode cannot be interrupted and simply completes unobserved. An original already in the RAM
    /// cache (Original loading mode) is returned as is.
    /// </summary>
    /// <param name="sourceKey">Any key for the source (typically the displayed preview's); its
    /// original-mode twin is derived without re-stating the file.</param>
    public async Task<IDecodedImage> DecodeOriginalAsync(string path, ImageCacheKey sourceKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var useRawFullDecoder = IsRawFullDecodeRequest(path);
        var key = ImageCacheKey.CreateOriginal(sourceKey, useRawFullDecoder ? ImageSourceKind.RawFullDecode : sourceKey.SourceKind);
        if (_cache.TryGet(key, out var cached)) return cached;
        // R2-F-13: at most one full-resolution decode (24-100 MP, ~100+ MB each) runs at a time. Paging quickly at
        // 100 % used to start one dedicated thread per image; now superseded requests wait here and are dropped on
        // cancellation before they ever allocate.
        await _originalDecodeGate.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await DecodeOriginalOnDedicatedThreadAsync(path, key,
                useRawFullDecoder ? ResolveRawFullDecoder() : null, cancellationToken).ConfigureAwait(false);
        }
        finally { _originalDecodeGate.Writer.TryWrite(0); }
    }

    private Task<IDecodedImage> DecodeOriginalOnDedicatedThreadAsync(string path, ImageCacheKey key,
        IImageDecoder? decoderOverride, CancellationToken cancellationToken)
    {
        return Task.Factory.StartNew(() =>
        {
            // Last point where a superseded request can be dropped (see summary).
            cancellationToken.ThrowIfCancellationRequested();
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            var perf = PhotoReviewPerf.Log.IsEnabled();
            var stopwatch = Stopwatch.StartNew();
            var decoded = decoderOverride is null
                ? DecodeFromSource(path, key.Length, key.Backend, DecodeBox.Unbounded, perf,
                    perf ? PhotoReviewPerf.NavContext : 0, perf ? PhotoReviewPerf.PathId(path) : "")
                : decoderOverride is ICancellableImageDecoder cancellableDecoder
                    ? cancellableDecoder.Decode(new DecodeRequest(path, DecodeBox.Unbounded), cancellationToken)
                    : decoderOverride.Decode(new DecodeRequest(path, DecodeBox.Unbounded));
            if (!key.MatchesCurrentSource()) throw UserFacingError.Localized(new IOException($"Image source changed during decode: {path}"), () => Tr.ErrIoSourceChangedDuringDecode(path));
            if (DecodedImageSize.HasKnownOriginal(decoded))
                _originalDimensions.Set(key, (decoded.OriginalWidth, decoded.OriginalHeight));
            _metrics.RecordSourceRead(GetSourceBytesRead(decoded, key), stopwatch.ElapsedMilliseconds,
                includeInDecodeEwma: key.SourceKind != ImageSourceKind.RawFullDecode);
            return decoded;
            // RunContinuationsAsynchronously: the dedicated thread exits right after the decode
            // instead of running the awaiting caller's continuation on its own (above-normal) stack.
        }, CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach | TaskCreationOptions.RunContinuationsAsynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Reuses a key the caller already built for this navigation instead of stat-ing the path again.</summary>
    public async Task<(int Width, int Height)> GetOriginalDimensionsAsync(string path, ImageCacheKey currentKey)
    {
        var key = ImageCacheKey.CreateOriginal(currentKey);
        if (_originalDimensions.TryGet(key, out var dimensions)) return dimensions;
        // Only reached when nothing decoded so far (viewer or preload) has told us this source's
        // original dimensions -- see the seeding in DecodeAndCacheAsync. ReadInfo below genuinely
        // opens the file (a header-only read), so it counts as a source open like any other.
        _metrics.RecordSourceOpen(path);
        var info = await Task.Run(() => GetDecoder(key.Backend).ReadInfo(path)).ConfigureAwait(false);
        dimensions = (info.Width, info.Height);
        if (!key.MatchesCurrentSource()) throw UserFacingError.Localized(new IOException($"Image source changed while reading dimensions: {path}"), () => Tr.ErrIoSourceChangedReadingDimensions(path));
        _originalDimensions.Set(key, dimensions);
        return dimensions;
    }

    private string GetDiskCachePath(ImageCacheKey key)
    {
        // v4 (PreviewCacheFile): a single file carries its own header (backend, orientation,
        // size, version) -- no atomic metadata companion. Bumping "preview-v3" to "preview-v4"
        // here means every old-version file misses on lookup by construction (this hash never
        // matches one); ScheduleLegacyCacheCleanup/ClearDisk sweep the orphaned files themselves.
        // perf(decode) "preview-v5-box": two independent format bumps landed together -- the key
        // is a width x height decode box now (was width-only, "preview-v4-box"), and the on-disk
        // header itself grew original-source-dimension fields (PreviewCacheFile.CurrentVersion
        // 4 -> 5). Either change alone would make old entries miss (a different hash) or fail the
        // header version check (see PreviewCacheFile.Read) and get deleted/re-decoded, but bumping
        // the key prefix past both means every pre-merge entry (box or non-box, v4 or v5 header)
        // misses on lookup by construction instead of taking the slower throw/catch/delete path;
        // ScheduleLegacyCacheCleanup/ClearDisk sweep the orphaned ".pv4" files themselves.
        var identity = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"preview-v5-box|{key.Path}|{key.Length}|{key.LastWriteUtcTicks}|{key.IsOriginal}|{key.TargetWidth}x{key.TargetHeight}|{key.OrientationApplied}|{key.Backend}");
        // The source kind is part of the identity only for non-standard sources (RAW previews), so every existing
        // standard-image entry keeps its hash instead of being orphaned by this change.
        if (key.SourceKind != ImageSourceKind.Standard)
            identity = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{identity}|kind{key.SourceKind}");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(_diskCacheDirectory, hash + ".pv4");
    }

    /// <summary>Queues the decoded preview for background persistence; drops it if the bounded queue is full.</summary>
    private void PersistToDiskCache(IDecodedImage image, ImageCacheKey key, string cachePath, long cacheEpoch)
    {
        if (cacheEpoch != Volatile.Read(ref _cacheEpoch)) return;
        // A full queue means persistence is falling behind decode: do not grow the backlog of bitmaps or block the caller;
        // park the identity instead (bounded) so a worker writes it once it has caught up.
        if (_persistQueue.Writer.TryWrite((image, cachePath, cacheEpoch))) return;
        if (Volatile.Read(ref _persistDeferredCount) >= PersistDeferredCapacity) return;
        Interlocked.Increment(ref _persistDeferredCount);
        _persistDeferred.Enqueue((key, cachePath, cacheEpoch));
    }

    /// <summary>
    /// True when the disk preview cache holds an entry for <paramref name="key"/> (one <see cref="File.Exists"/>, the
    /// same check the decode path makes first). Always false while the disk cache is disabled.
    /// </summary>
    public bool HasDiskCachedPreview(ImageCacheKey key) => !_disableDiskCache && File.Exists(GetDiskCachePath(key));

    bool IPreloadTarget.TryGetCachedPreview(string path) => TryGetCachedPreview(path, out _);
    bool IPreloadTarget.TryGetCachedPreview(ImageCacheKey key) => TryGetCachedPreview(key, out _);
    bool IPreloadTarget.PeekCachedPreview(ImageCacheKey key) => _cache.TryPeek(key, out _);
    long? IPreloadTarget.CachedPreviewBytes(ImageCacheKey key) => _cache.TryPeek(key, out var image) ? image.EstimatedBytes : null;
    Task IPreloadTarget.PreloadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return GetPreviewAsync(path);
    }
}
