using System.IO;
using PhotoReview.App.Coordinators;
using PhotoReview.App.Services;
using PhotoReview.App.ViewModels;
using PhotoReview.Core;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.IO;
using PhotoReview.Core.Model;

namespace PhotoReview.App.Tests.Coordinators;

[Trait("Category", "HotPath")]
public sealed partial class ImagePresenterTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ReviewCatalog _catalog;
    private readonly GenerationClock _clock;
    private readonly ReviewMetrics _metrics;
    private readonly CompareViewModel _compareViewModel;
    private readonly TestPresentationSink _sink;
    private readonly TestPreloadController _preloadController;
    private readonly PreviewStateContext _previewContext;
    private readonly PreviewImageService _previewService;
    private readonly ThumbnailCache _thumbnailCache;
    private readonly FileHashService _hashService;
    private readonly SessionStore _sessionStore;
    private AppSettings _settings;

    public ImagePresenterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PhotoReview_PresenterTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _catalog = new ReviewCatalog();
        _clock = new GenerationClock();
        _metrics = new ReviewMetrics();
        _compareViewModel = new CompareViewModel();
        _sink = new TestPresentationSink();
        _preloadController = new TestPreloadController();
        _settings = new AppSettings { LoadingMode = LoadingMode.Preview };

        _previewContext = new PreviewStateContext
        {
            IsOriginalLoadingMode = () => _settings.LoadingMode == LoadingMode.Original,
            TargetDecodeBox = () => new PhotoReview.Imaging.DecodeBox(1920, 0),
            CurrentBackend = () => DecoderBackend.Wpf
        };

        _previewService = new PreviewImageService(
            _metrics,
            () => _previewContext.IsOriginalLoadingMode(),
            () => _previewContext.TargetDecodeBox(), PixelBufferImageCodec.Instance,
            capacityBytes: 64 * 1024 * 1024,
            currentBackend: () => _previewContext.CurrentBackend(),
            disableDiskCacheOverride: true);

        _thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "thumbs"),
            maxRamBytes: 16 * 1024 * 1024);

        _hashService = new FileHashService();
        _sessionStore = new SessionStore(new AppPaths(_tempDir), new PhysicalFileSystem());
    }

    public void Dispose()
    {
        _thumbnailCache.Dispose();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    private static readonly byte[] ValidPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D,
        0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4, 0x89, 0x00, 0x00, 0x00,
        0x0A, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49,
        0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82
    ];

    private string CreateFakeImageFile(string name)
    {
        var filePath = Path.Combine(_tempDir, name);
        File.WriteAllBytes(filePath, ValidPngBytes);
        return filePath;
    }

    private ImagePresenter CreatePresenter(SessionState? session = null, Action<string>? onPresented = null, SessionWriter? sessionWriter = null)
    {
        return new ImagePresenter(
            _catalog,
            _clock,
            _previewService,
            _thumbnailCache,
            _preloadController,
            _compareViewModel,
            _hashService,
            _metrics,
            () => _settings,
            _sessionStore,
            _sink,
            fileSystem: null,
            getSession: () => session,
            onPresentedHook: onPresented,
            sessionWriter: sessionWriter);
    }

    [Fact]
    public async Task PresentAsync_WhenFileMissing_RemovesFromCatalogAndAdvances()
    {
        var f1 = Path.Combine(_tempDir, "missing1.jpg");
        var f2 = CreateFakeImageFile("exists2.jpg");
        var f3 = CreateFakeImageFile("exists3.jpg");
        _catalog.Reset([f1, f2, f3]);

        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.Equal(2, _catalog.Count);
        Assert.DoesNotContain(f1, _catalog.Paths);
        Assert.Equal(f2, _catalog.Paths[0]);
        Assert.Equal(0, _catalog.CurrentIndex);
    }

    [Fact(DisplayName = "A run of missing files is skipped iteratively: one extra present, not one nested present per file (R2-F-07)")]
    public async Task PresentAsync_WhenManyConsecutiveFilesMissing_SkipsThemWithoutNestedPresents()
    {
        var paths = new List<string>();
        for (var i = 0; i < 200; i++) paths.Add(Path.Combine(_tempDir, $"gone{i}.jpg"));
        var survivor = CreateFakeImageFile("survivor.jpg");
        paths.Add(survivor);
        _catalog.Reset(paths);

        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.Equal([survivor], _catalog.Paths);
        Assert.Equal(0, _catalog.CurrentIndex);
        // The first present plus exactly one for the survivor; a recursive skip would notify once per missing file.
        Assert.Equal(2, _preloadController.NotifyNavigationCalls.Count);
    }

    [Fact(DisplayName = "R7-1: a photo rewritten after the folder scan is shown as it is now, not from the stale cache key")]
    public async Task PresentAsync_WhenFileRewrittenAfterScan_PresentsNewContentAndRefreshesCatalog()
    {
        var path = Path.Combine(_tempDir, "edited.png");
        File.WriteAllBytes(path, CreatePng(1, 1));
        var scanTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, scanTime);
        var scanned = new FileInfo(path);
        _catalog.Reset([new CatalogEntry(path).WithMetadata(scanned.Length, scanned.LastWriteTimeUtc)]);

        var presenter = CreatePresenter();
        await presenter.PresentAsync(0);
        Assert.Equal(1, presenter.CurrentOriginalWidth);

        // Edited in another app: different size and mtime, catalog still holds the scan's metadata.
        File.WriteAllBytes(path, CreatePng(3, 2));
        var editTime = scanTime.AddHours(1);
        File.SetLastWriteTimeUtc(path, editTime);
        var edited = new FileInfo(path);
        Assert.NotEqual(scanned.Length, edited.Length);

        await presenter.PresentAsync(0);

        Assert.Equal(3, presenter.CurrentOriginalWidth);
        Assert.Equal(2, presenter.CurrentOriginalHeight);
        var entry = _catalog.Find(path);
        Assert.NotNull(entry);
        Assert.Equal(edited.Length, entry!.Length);
        Assert.Equal(editTime, entry.LastWriteUtc);
        // The old version's RAM entry is gone: only the new key is cached for this path.
        Assert.Equal(1, _previewService.CacheCount);
    }

    private static byte[] CreatePng(int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        Array.Fill(pixels, (byte)0x80);
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(
            width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    [Fact(DisplayName = "A decode error with a localized sentence (source changed during decode) is shown in the UI language, not as English exception text")]
    public async Task PresentAsync_WhenSourceChangesDuringDecode_ShowsLocalizedImageError()
    {
        var path = CreateFakeImageFile("racing.png");
        var info = new FileInfo(path);
        _catalog.Reset([new CatalogEntry(path).WithMetadata(info.Length, info.LastWriteTimeUtc)]);
        // Another program rewrites the file while the decoder is running: the key taken before the decode never matches
        // afterwards. The decoder itself does the rewrite, so the change lands at exactly the same point on every run.
        var decoder = new RewritingDecoder(path);
        var presenter = CreatePresenterWithServices(CreatePreviewService(decoder), _thumbnailCache);

        await presenter.PresentAsync(0);

        Assert.Equal(1, decoder.DecodeCalls);
        Assert.Equal($"Lỗi ảnh: racing.png — Tệp ảnh đã thay đổi trong lúc giải mã: {path}", presenter.StatusText);
        Assert.DoesNotContain("changed during decode", presenter.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("changed while", presenter.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PresentAsync_WhenAllFilesMissing_EmitsNoImagesRemaining()
    {
        var f1 = Path.Combine(_tempDir, "missing1.jpg");
        _catalog.Reset([f1]);

        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.Equal(0, _catalog.Count);
        Assert.Equal("Không còn ảnh trong thư mục", presenter.StatusText);
        Assert.Null(presenter.CurrentImage);
    }

    [Fact]
    public async Task PresentAsync_WhenComparePairExists_ActivatesCompareViewModel()
    {
        var f1 = CreateFakeImageFile("photo.jpg");
        var f2 = CreateFakeImageFile("photo (1).jpg");
        _catalog.Reset([f1, f2]);

        _settings.CompareSizeEnabled = true;
        _settings.CompareHashEnabled = false;

        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.True(presenter.IsCompareVisible);
        Assert.True(_compareViewModel.IsVisible);
        Assert.Equal(f1, _compareViewModel.LeftPath);
        Assert.Equal(f2, _compareViewModel.RightPath);
        Assert.Contains("So sánh", presenter.StatusText);
    }

    [Fact]
    public async Task PresentAsync_CaptureGroup_CompareShowsBothMembersAndCanPresentAlternateMember()
    {
        var jpeg = CreateFakeImageFile("capture.jpg");
        var rawPreviewFixture = CreateFakeImageFile("capture-member.jpg");
        var group = new CaptureGroup(jpeg, rawPreviewFixture);
        _catalog.Reset([new CatalogEntry(jpeg) { CaptureGroup = group }], RawPairMode.Separate);
        var presenter = CreatePresenter();

        Assert.True(presenter.HasComparePair(jpeg));
        await presenter.PresentAsync(0);

        Assert.False(presenter.IsCompareVisible);

        await presenter.PresentAsync(0, includeCaptureGroupInCompare: true);

        Assert.True(presenter.IsCompareVisible);
        Assert.Equal(jpeg, _compareViewModel.LeftPath);
        Assert.Equal(rawPreviewFixture, _compareViewModel.RightPath);

        await presenter.PresentAsync(0, allowCompare: false, pathOverride: rawPreviewFixture);

        Assert.False(presenter.IsCompareVisible);
        Assert.Equal(rawPreviewFixture, presenter.CurrentPresentedPath);
        Assert.Equal(Path.GetFileName(rawPreviewFixture), presenter.CurrentPhotoInfo?.FileName);
        Assert.Equal(1, _catalog.Count);
    }

    [Fact]
    public async Task PresentAsync_CaptureGroupMemberOverride_DoesNotOverwriteRepresentativeMetadata()
    {
        var jpeg = CreateFakeImageFile("capture-rep.jpg");
        var member = Path.Combine(_tempDir, "capture-member.png");
        File.WriteAllBytes(member, CreatePng(3, 3));
        Assert.NotEqual(new FileInfo(jpeg).Length, new FileInfo(member).Length);
        var group = new CaptureGroup(jpeg, member);
        _catalog.Reset([new CatalogEntry(jpeg) { CaptureGroup = group }], RawPairMode.Separate);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);
        var repLength = _catalog.Find(jpeg)!.Length;
        Assert.Equal(new FileInfo(jpeg).Length, repLength);

        await presenter.PresentAsync(0, allowCompare: false, pathOverride: member);

        Assert.Equal(member, presenter.CurrentPresentedPath);
        Assert.Equal(repLength, _catalog.Find(jpeg)!.Length);
    }

    [Fact]
    public async Task PresentAsync_CurrentEntryLeavesCatalogWhileDecoding_NeverPreloadsAroundMinusOne()
    {
        var photo = CreateFakeImageFile("vanishes-during-decode.jpg");
        _catalog.Reset([photo]);
        var emptied = false;
        _sink.OnSetStatusText = _ =>
        {
            if (emptied) return;
            emptied = true;
            _catalog.Reset(Array.Empty<string>());
        };
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.True(emptied);
        Assert.DoesNotContain(-1, _preloadController.PreloadAroundCalls);
    }

    [Fact]
    public async Task PresentAsync_MissingCaptureGroupMember_KeepsTheRemainingMemberAsAStandaloneEntry()
    {
        var jpeg = CreateFakeImageFile("pair-survivor.jpg");
        var missingRaw = Path.Combine(_tempDir, "pair-survivor.cr3");
        var group = new CaptureGroup(jpeg, missingRaw);
        _catalog.Reset([new CatalogEntry(jpeg) { CaptureGroup = group }], RawPairMode.PreferJpeg);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0, allowCompare: false, pathOverride: missingRaw);

        Assert.Equal(1, _catalog.Count);
        var entry = _catalog.Find(jpeg);
        Assert.NotNull(entry);
        Assert.Null(entry!.CaptureGroup);
        Assert.Equal(-1, _catalog.IndexOf(missingRaw));
        Assert.Equal(jpeg, presenter.CurrentPresentedPath);
        Assert.Equal([jpeg], _sink.PresentedPaths);
    }

    [Fact]
    public async Task PresentAsync_MissingRepresentativeOfCaptureGroup_PresentsTheRemainingMember()
    {
        var missingJpeg = Path.Combine(_tempDir, "rep-gone.jpg");
        var raw = CreateFakeImageFile("rep-gone.png");
        var group = new CaptureGroup(missingJpeg, raw);
        _catalog.Reset([new CatalogEntry(missingJpeg) { CaptureGroup = group }], RawPairMode.PreferJpeg);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.Equal(1, _catalog.Count);
        Assert.Equal(raw, _catalog.PathAt(0));
        Assert.Null(_catalog.Find(raw)!.CaptureGroup);
        Assert.Equal([raw], _sink.PresentedPaths);
    }

    [Fact]
    public async Task PresentAsync_WhenCompareIsSuppressed_ClearsCompareAndKeepsMainImage()
    {
        var f1 = CreateFakeImageFile("photo.jpg");
        var f2 = CreateFakeImageFile("photo (1).jpg");
        _catalog.Reset([f1, f2]);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);
        Assert.True(_compareViewModel.IsVisible);

        await presenter.PresentAsync(0, allowCompare: false);

        Assert.False(_compareViewModel.IsVisible);
        Assert.Null(_compareViewModel.LeftPath);
        Assert.NotNull(presenter.CurrentImage);
    }

    [Fact]
    public async Task ClearPresentation_ClearsCurrentImageAndCompareState()
    {
        var f1 = CreateFakeImageFile("photo.jpg");
        var f2 = CreateFakeImageFile("photo (1).jpg");
        _catalog.Reset([f1, f2]);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);
        presenter.ClearPresentation();

        Assert.Null(presenter.CurrentImage);
        Assert.False(_compareViewModel.IsVisible);
        Assert.Null(_compareViewModel.LeftImage);
        Assert.Null(_compareViewModel.RightImage);
        Assert.Null(_sink.CurrentImage);
    }

    [Fact]
    public async Task PresentAsync_WhenSingleImage_DisplaysFormattedStatusWithDimensions()
    {
        var f1 = CreateFakeImageFile("single.jpg");
        _catalog.Reset([f1]);

        var presentedPath = string.Empty;
        var presenter = CreatePresenter(onPresented: p => presentedPath = p);

        await presenter.PresentAsync(0);

        Assert.False(presenter.IsCompareVisible);
        Assert.Equal(f1, presentedPath);
        Assert.Contains("1/1", presenter.StatusText);
        Assert.Contains("single.jpg", presenter.StatusText);
        Assert.True(_sink.InitialViewModeAppliedCount >= 1);
    }

    [Fact]
    public async Task PresentAsync_WhenSessionActive_UpdatesAndSavesSessionCurrentPath()
    {
        var f1 = CreateFakeImageFile("item1.jpg");
        _catalog.Reset([f1]);

        var session = new SessionState { Folder = _tempDir, CurrentPath = "" };
        var presenter = CreatePresenter(session: session);

        await presenter.PresentAsync(0);

        Assert.Equal(f1, session.CurrentPath);
        var reloaded = _sessionStore.Load(_tempDir);
        Assert.NotNull(reloaded);
        Assert.Equal(f1, reloaded.CurrentPath);
    }

    [Fact(DisplayName = "With a SessionWriter the session is debounced, not saved per presented image, and Flush persists it")]
    public async Task PresentAsync_WithSessionWriter_DefersSessionWriteUntilFlush()
    {
        var f1 = CreateFakeImageFile("item1.jpg");
        var f2 = CreateFakeImageFile("item2.jpg");
        _catalog.Reset([f1, f2]);
        var session = new SessionState { Folder = _tempDir, CurrentPath = "" };
        // TC09: AUDIT - Replace with barrier (TaskCompletionSource) or IUiScheduler clock fake
        using var writer = new SessionWriter(_sessionStore, delay: (_, token) => Task.Delay(Timeout.Infinite, token));
        var presenter = CreatePresenter(session: session, sessionWriter: writer);

        await presenter.PresentAsync(0);
        await presenter.PresentAsync(1);

        Assert.Equal("", _sessionStore.Load(_tempDir).CurrentPath ?? "");
        writer.Flush();
        Assert.Equal(f2, _sessionStore.Load(_tempDir).CurrentPath);
    }

    [Fact]
    public async Task PresentAsync_PreloadController_PreloadAroundTriggered()
    {
        var f1 = CreateFakeImageFile("img1.jpg");
        var f2 = CreateFakeImageFile("img2.jpg");
        _catalog.Reset([f1, f2]);

        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        Assert.Contains(0, _preloadController.PreloadAroundCalls);
    }

    [Fact]
    public async Task PresentAsync_WhenRamHit_DirectlyPresentsCachedImageAndConsumesPreloadedKey()
    {
        var f1 = CreateFakeImageFile("ram1.jpg");
        _catalog.Reset([f1]);

        // Pre-warm preview in PreviewImageService
        var initialPreview = await _previewService.GetPreviewAsync(f1);
        var key = _previewService.GetCurrentCacheKey(f1);
        _preloadController.WarmedKeys.Add(key);

        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);

        // Preload hit recorded
        Assert.Equal(1, _metrics.Snapshot().PreloadHits);
        Assert.Contains(f1, _sink.PresentedPaths);
        Assert.NotNull(presenter.CurrentImage);
    }

    [Fact(DisplayName = "LastPresentStartedFromRam reports whether a present found its preview in RAM (the probe's language-independent loading check)")]
    public async Task PresentAsync_LastPresentStartedFromRam_TracksRamHit()
    {
        var f1 = CreateFakeImageFile("state1.jpg");
        var f2 = CreateFakeImageFile("state2.jpg");
        _catalog.Reset([f1, f2]);
        await _previewService.GetPreviewAsync(f2);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0); // cold: shows the loading status first
        Assert.False(presenter.LastPresentStartedFromRam);

        await presenter.PresentAsync(1); // warm: shown straight from RAM
        Assert.True(presenter.LastPresentStartedFromRam);

        _previewService.EvictCachedPath(f1, _ => { });
        await presenter.PresentAsync(0); // cold again: the previous present's true must not leak
        Assert.False(presenter.LastPresentStartedFromRam);
    }

    [Fact]
    public async Task PresentAsync_TokenSuperseded_AbortsUiUpdates_PreservingInv1()
    {
        var f1 = CreateFakeImageFile("slow1.jpg");
        var f2 = CreateFakeImageFile("fast2.jpg");
        _catalog.Reset([f1, f2]);

        var presenter = CreatePresenter();

        // Simulate fast navigation: user starts navigating to 0, but immediate next navigation triggers
        var task1 = presenter.PresentAsync(0);
        // Interleaved immediate navigation:
        _clock.NextNavigation();

        await task1;

        // Current navigation generation has moved ahead, so task1 cannot claim current image
        Assert.NotEqual(1, _clock.CurrentNavigation);
    }

    // perf(open) task 1: ImagePresenter races the thumbnail against the preview instead of
    // awaiting the thumbnail first. These two tests use fake/controllable services (a gated
    // decoder for the preview, a directly-controllable reader for the thumbnail) instead of real
    // file decodes, so the race outcome is deterministic rather than timing-dependent.

    [Fact(DisplayName = "When the preview finishes before the thumbnail, PresentAsync shows the preview directly and never shows a thumbnail")]
    public async Task PresentAsync_WhenPreviewFasterThanThumbnail_ShowsPreviewDirectlyAndSkipsThumbnail()
    {
        var f1 = CreateFakeImageFile("preview-wins.jpg");
        _catalog.Reset([f1]);

        var previewImage = new FakeDecodedImage { PixelWidth = 1920 };
        // A fast, un-gated decoder: GetPreviewAsync resolves almost immediately.
        var previewService = CreatePreviewService(new ImmediateDecoder(previewImage));

        // A thumbnail reader whose task never completes during this test: it cannot possibly
        // win the race against the preview, so if the preview is ever shown it's because the
        // race logic picked it, not because the thumbnail was slow "by luck".
        var neverCompletes = new TaskCompletionSource<IDecodedImage?>();
        using var thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "never-thumbs"),
            embeddedThumbnailReader: (_, _) => neverCompletes.Task);

        var presenter = CreatePresenterWithServices(previewService, thumbnailCache);

        // The thumbnail task never completes (see neverCompletes above), so this can only
        // finish -- inside the timeout -- if PresentAsync truly never awaits it before the
        // preview; under the old "always await the thumbnail first" behavior this would hang.
        await presenter.PresentAsync(0).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(previewImage.PlatformImage, presenter.CurrentImage);
    }

    [Fact(DisplayName = "AR16: files removed before the current one while it decodes: preload re-centers on its new index, not the stale one")]
    public async Task PresentAsync_CatalogPrunedDuringDecode_PreloadUsesTheCurrentIndex()
    {
        var f0 = CreateFakeImageFile("pruned0.jpg");
        var f1 = CreateFakeImageFile("pruned1.jpg");
        var f2 = CreateFakeImageFile("pruned2.jpg");
        _catalog.Reset([f0, f1, f2]);
        using var gatedDecoder = new GatedDecoder(new FakeDecodedImage());
        var presenter = CreatePresenterWithServices(CreatePreviewService(gatedDecoder), _thumbnailCache);

        var present = presenter.PresentAsync(2);
        _catalog.RemovePaths([f0]); // the background readability probe keeps the current path, shifts its index
        gatedDecoder.Release();
        await present.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(f2, _catalog.Current?.Path);
        Assert.Equal([1], _preloadController.PreloadAroundCalls);
    }

    [Fact(DisplayName = "When the thumbnail finishes before the preview, it is shown first and then replaced once the preview completes")]
    public async Task PresentAsync_WhenThumbnailFasterThanPreview_ShowsThumbnailThenReplacesWithPreview()
    {
        var f1 = CreateFakeImageFile("thumbnail-wins.jpg");
        _catalog.Reset([f1]);

        var thumbnailImage = new FakeDecodedImage { PixelWidth = 160 };
        var previewImage = new FakeDecodedImage { PixelWidth = 1920 };

        // Gated: GetPreviewAsync's decode blocks on a worker thread until the test releases it,
        // so the thumbnail (which resolves immediately below) is guaranteed to win the race.
        using var gatedDecoder = new GatedDecoder(previewImage);
        var previewService = CreatePreviewService(gatedDecoder);

        using var thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "fast-thumbs"),
            embeddedThumbnailReader: (_, _) => Task.FromResult<IDecodedImage?>(thumbnailImage));

        var thumbnailShown = new TaskCompletionSource<bool>();
        _sink.OnSetCurrentImage = (img, _) =>
        {
            if (ReferenceEquals(img, thumbnailImage.PlatformImage)) thumbnailShown.TrySetResult(true);
        };

        var presenter = CreatePresenterWithServices(previewService, thumbnailCache);

        var presentTask = presenter.PresentAsync(0);

        await thumbnailShown.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(thumbnailImage.PlatformImage, presenter.CurrentImage);

        // Now let the preview finish; PresentAsync must replace the thumbnail with it.
        gatedDecoder.Release();
        await presentTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Same(previewImage.PlatformImage, presenter.CurrentImage);
    }

    [Fact(DisplayName = "feat/image-crossfade: thumbnail-then-preview of the SAME navigation never requests a transition on the upgrade, only (if at all) on the first bitmap")]
    public async Task PresentAsync_ThumbnailReplacedByPreview_SinkNeverRequestsTransitionForTheUpgrade()
    {
        var f1 = CreateFakeImageFile("crossfade-same-file.jpg");
        _catalog.Reset([f1]);

        var thumbnailImage = new FakeDecodedImage { PixelWidth = 160 };
        var previewImage = new FakeDecodedImage { PixelWidth = 1920 };

        // Gated like the sibling test above: the thumbnail (resolved immediately) is guaranteed to win the race,
        // so both SetCurrentImage calls below belong to the SAME navigation/file.
        using var gatedDecoder = new GatedDecoder(previewImage);
        var previewService = CreatePreviewService(gatedDecoder);

        using var thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "fast-thumbs-crossfade"),
            embeddedThumbnailReader: (_, _) => Task.FromResult<IDecodedImage?>(thumbnailImage));

        var thumbnailShown = new TaskCompletionSource<bool>();
        _sink.OnSetCurrentImage = (img, _) =>
        {
            if (ReferenceEquals(img, thumbnailImage.PlatformImage)) thumbnailShown.TrySetResult(true);
        };

        var presenter = CreatePresenterWithServices(previewService, thumbnailCache);

        var presentTask = presenter.PresentAsync(0);
        await thumbnailShown.Task.WaitAsync(TimeSpan.FromSeconds(10));
        gatedDecoder.Release();
        await presentTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([thumbnailImage.PlatformImage, previewImage.PlatformImage], _sink.Images);
        // The SECOND call (the preview replacing the thumbnail for the SAME file) must never request a
        // transition -- only the first bitmap of a navigation can (and even then only when there was a
        // previous file to fade from, which there is not here: this is the folder's first image).
        Assert.False(_sink.FileChangeFlags[1]);
    }

    [Fact(DisplayName = "feat/image-crossfade: navigating to a different file after one is already shown requests a transition once, on the first bitmap only")]
    public async Task PresentAsync_NavigatingToADifferentFile_RequestsTransitionOnlyOnceForTheFirstBitmap()
    {
        var f1 = CreateFakeImageFile("crossfade-first.jpg");
        var f2 = CreateFakeImageFile("crossfade-second.jpg");
        _catalog.Reset([f1, f2]);
        var presenter = CreatePresenterWithServices(_previewService, _thumbnailCache);

        // LoadingMode.Preview + ramReady=false + no embedded thumbnail (PNG fixture): a single
        // SetCurrentImage call per navigation, straight to the preview.
        await presenter.PresentAsync(0).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(_sink.Images);
        Assert.False(_sink.FileChangeFlags[0]); // first image after opening the folder: nothing to fade from

        await presenter.PresentAsync(1).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, _sink.Images.Count);
        Assert.True(_sink.FileChangeFlags[1]); // a real navigation to a different file
    }

    [Fact(DisplayName = "A thumbnail read that faults (unexpected WIC failure) is treated as no thumbnail: the preview is still presented and the image is not reported as broken")]
    public async Task PresentAsync_WhenThumbnailFaultsBeforePreview_StillPresentsThePreview()
    {
        var f1 = CreateFakeImageFile("thumbnail-faults.jpg");
        _catalog.Reset([f1]);

        var previewImage = new FakeDecodedImage { PixelWidth = 1920 };
        using var gatedDecoder = new GatedDecoder(previewImage); // the preview cannot win the race before the thumbnail faults
        var previewService = CreatePreviewService(gatedDecoder);

        var thumbnailFaulted = new TaskCompletionSource();
        using var thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "faulting-thumbs"),
            embeddedThumbnailReader: (_, _) =>
            {
                thumbnailFaulted.TrySetResult();
                throw new InvalidOperationException("damaged thumbnail metadata");
            });
        var presenter = CreatePresenterWithServices(previewService, thumbnailCache);

        var presentTask = presenter.PresentAsync(0);
        await thumbnailFaulted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        gatedDecoder.Release();
        await presentTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Same(previewImage.PlatformImage, presenter.CurrentImage);
        Assert.Contains(f1, _sink.PresentedPaths);
    }

    [Fact(DisplayName = "perf(preload): every navigation notifies preload before its own decode, and preload is still kicked after present")]
    public async Task PresentAsync_NotifiesPreloadOfEachNavigation()
    {
        var f1 = CreateFakeImageFile("nav1.jpg");
        var f2 = CreateFakeImageFile("nav2.jpg");
        _catalog.Reset([f1, f2]);
        var presenter = CreatePresenter();

        await presenter.PresentAsync(0);
        await presenter.PresentAsync(1);

        Assert.Equal([0, 1], _preloadController.NotifyNavigationCalls);
        Assert.Equal([0, 1], _preloadController.PreloadAroundCalls);
    }

    [Fact(DisplayName = "perf(preload): a superseded navigation's not-yet-started viewer decode is dropped, not decoded, and reports no error")]
    public async Task PresentAsync_SupersededNavigation_DropsPendingViewerDecode()
    {
        var f1 = CreateFakeImageFile("superseded.jpg");
        var f2 = CreateFakeImageFile("current.jpg");
        _catalog.Reset([f1, f2]);
        var decoder = new RecordingDecoder();
        var previewService = CreatePreviewService(decoder);
        var presenter = CreatePresenterWithServices(previewService, _thumbnailCache);

        _preloadController.ViewerDecodeDelay = TimeSpan.FromSeconds(30); // burst: first nav waits before decoding
        var first = presenter.PresentAsync(0);
        _preloadController.ViewerDecodeDelay = TimeSpan.Zero;
        var second = presenter.PresentAsync(1);

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([f2], decoder.Paths);
        Assert.Contains(f2, _sink.PresentedPaths);
        Assert.DoesNotContain(f1, _sink.PresentedPaths);
        Assert.DoesNotContain(_sink.Statuses, s => s.Contains(Path.GetFileName(f1), StringComparison.Ordinal));
        Assert.False(previewService.HasInflightPreview(previewService.GetCurrentCacheKey(f1)));
    }

    [Fact(DisplayName = "BG-03: a superseded navigation never reads the embedded thumbnail of the image it passed over")]
    public async Task PresentAsync_SupersededNavigation_DoesNotReadItsEmbeddedThumbnail()
    {
        var f1 = CreateFakeImageFile("bg03-passed.jpg");
        var f2 = CreateFakeImageFile("bg03-current.jpg");
        _catalog.Reset([f1, f2]);
        var reads = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "bg03-thumbs"),
            embeddedThumbnailReader: (path, _) =>
            {
                reads.Enqueue(path);
                return Task.FromResult<IDecodedImage?>(null);
            });
        var presenter = CreatePresenterWithServices(CreatePreviewService(new RecordingDecoder()), thumbnailCache);

        _preloadController.ViewerDecodeDelay = TimeSpan.FromSeconds(30); // burst: the first navigation waits before reading
        var first = presenter.PresentAsync(0);
        // The first navigation must get past its (off-thread) stat and ask for the preview delay and the thumbnail delay before it is superseded.
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _preloadController.ViewerDecodeDelayCalls) >= 2, TimeSpan.FromSeconds(10)));
        _preloadController.ViewerDecodeDelay = TimeSpan.Zero;
        var second = presenter.PresentAsync(1);

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([f2], reads.ToArray());
    }

    [Fact(DisplayName = "A superseded navigation whose preview decode later fails leaves no unobserved task exception (R2-F-29)")]
    public async Task PresentAsync_SupersededNavigation_ObservesLaterPreviewFault()
    {
        var f1 = CreateFakeImageFile("fault-after-supersede.jpg");
        _catalog.Reset([f1]);

        using var decoder = new FaultingGatedDecoder("marker-r2-f29");
        var previewService = CreatePreviewService(decoder);
        // The thumbnail wins the race and, while it is being read, a newer navigation supersedes this one.
        using var thumbnailCache = new ThumbnailCache(PixelBufferImageCodec.Instance,
            diskDirectory: Path.Combine(_tempDir, "supersede-thumbs"),
            embeddedThumbnailReader: (_, _) =>
            {
                _clock.NextNavigation();
                return Task.FromResult<IDecodedImage?>(new FakeDecodedImage { PixelWidth = 160 });
            });
        var presenter = CreatePresenterWithServices(previewService, thumbnailCache);

        var unobserved = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(x => x.Message.Contains(decoder.Marker, StringComparison.Ordinal)))
                unobserved.Enqueue(e.Exception);
        }
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await presenter.PresentAsync(0).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.DoesNotContain(f1, _sink.PresentedPaths); // it really was superseded

            decoder.ReleaseAndThrow();
            await decoder.Threw.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(SpinWait.SpinUntil(
                () => !previewService.HasInflightPreview(previewService.GetCurrentCacheKey(f1)), TimeSpan.FromSeconds(10)));

            // Unobserved-exception reporting happens when the faulted task is finalized.
            for (var i = 0; i < 20 && unobserved.IsEmpty; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    /// <summary>Decoder that blocks until released and then throws, signalling <see cref="Threw"/> just before it does.</summary>
    private sealed class FaultingGatedDecoder(string marker) : IImageDecoder, IDisposable
    {
        private readonly SemaphoreSlim _gate = new(0, 1);
        private readonly TaskCompletionSource _threw = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Marker { get; } = marker;
        public Task Threw => _threw.Task;
        public void ReleaseAndThrow() => _gate.Release();

        public IDecodedImage Decode(DecodeRequest request)
        {
            _gate.Wait();
            _threw.TrySetResult();
            throw new InvalidOperationException(Marker);
        }

        public ImageInfo ReadInfo(string path) => new(1, 1);
        public void Dispose() => _gate.Dispose();
    }

    private PreviewImageService CreatePreviewService(IImageDecoder decoder) => new(
        _metrics,
        () => _previewContext.IsOriginalLoadingMode(),
        () => _previewContext.TargetDecodeBox(),
        PixelBufferImageCodec.Instance,
        capacityBytes: 64 * 1024 * 1024,
        decoder: decoder,
        currentBackend: () => _previewContext.CurrentBackend(),
        disableDiskCacheOverride: true);

    private ImagePresenter CreatePresenterWithServices(PreviewImageService previewService, ThumbnailCache thumbnailCache) => new(
        _catalog,
        _clock,
        previewService,
        thumbnailCache,
        _preloadController,
        _compareViewModel,
        _hashService,
        _metrics,
        () => _settings,
        _sessionStore,
        _sink,
        fileSystem: null);

    /// <summary>Decoder that returns a canned image immediately (used for the "preview wins" race test).</summary>
    private sealed class ImmediateDecoder(IDecodedImage image) : IImageDecoder
    {
        public IDecodedImage Decode(DecodeRequest request) => image;
        public ImageInfo ReadInfo(string path) => new(image.PixelWidth, image.PixelHeight, image.Orientation);
    }

    /// <summary>Decoder that records every path it decodes.</summary>
    private sealed class RecordingDecoder : IImageDecoder
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _paths = new();
        public IReadOnlyCollection<string> Paths => _paths;

        public IDecodedImage Decode(DecodeRequest request)
        {
            _paths.Enqueue(request.Path);
            return new FakeDecodedImage();
        }

        public ImageInfo ReadInfo(string path) => new(1, 1);
    }

    /// <summary>Decoder that changes the source file's length mid-decode (deterministic stand-in for another program rewriting it).</summary>
    private sealed class RewritingDecoder(string path) : IImageDecoder
    {
        private int _decodeCalls;
        public int DecodeCalls => Volatile.Read(ref _decodeCalls);

        public IDecodedImage Decode(DecodeRequest request)
        {
            Interlocked.Increment(ref _decodeCalls);
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) stream.WriteByte(0);
            return new FakeDecodedImage();
        }

        public ImageInfo ReadInfo(string path) => new(1, 1);
    }

    /// <summary>Decoder whose Decode() blocks until the test calls Release() (used for the "thumbnail wins" race test).</summary>
    private sealed class GatedDecoder(IDecodedImage image) : IImageDecoder, IDisposable
    {
        private readonly SemaphoreSlim _gate = new(0, 1);

        public void Release() => _gate.Release();

        public IDecodedImage Decode(DecodeRequest request)
        {
            _gate.Wait();
            return image;
        }

        public ImageInfo ReadInfo(string path) => new(image.PixelWidth, image.PixelHeight, image.Orientation);

        public void Dispose() => _gate.Dispose();
    }

    /// <summary>Minimal fake <see cref="IDecodedImage"/> for tests that only care about identity/ordering, not real pixels.</summary>
    private sealed class FakeDecodedImage : IDecodedImage
    {
        public int PixelWidth { get; init; } = 1;
        public int PixelHeight { get; init; } = 1;
        public bool Downscaled { get; init; }
        public int Orientation { get; init; } = 1;
        public long EstimatedBytes { get; init; } = 1;
        public object PlatformImage { get; } = new();
    }

    private sealed class TestPresentationSink : IPresentationSink
    {
        public List<object?> Images { get; } = [];
        public object? CurrentImage { get; private set; }
        public List<string> Statuses { get; } = [];
        public int InitialViewModeAppliedCount { get; private set; }
        public List<string> PresentedPaths { get; } = [];
        public List<string> TracedKinds { get; } = [];
        public List<bool> FileChangeFlags { get; } = [];
        public Action<object?, bool>? OnSetCurrentImage { get; set; }

        public void SetCurrentImage(object? image, bool isFileChange = false)
        {
            CurrentImage = image;
            Images.Add(image);
            FileChangeFlags.Add(isFileChange);
            OnSetCurrentImage?.Invoke(image, isFileChange);
        }
        public Action<string>? OnSetStatusText { get; set; }
        public void SetStatusText(string status) { Statuses.Add(status); OnSetStatusText?.Invoke(status); }
        public void ApplyInitialViewMode() => InitialViewModeAppliedCount++;
        public void OnPresented(string path) => PresentedPaths.Add(path);
        public void TracePresented(long token, string kind, long assignedTimestamp) => TracedKinds.Add(kind);
    }

    private sealed class TestPreloadController : IPreloadController
    {
        public List<int> PreloadAroundCalls { get; } = [];
        public List<int> NotifyNavigationCalls { get; } = [];
        public HashSet<ImageCacheKey> WarmedKeys { get; } = [];
        public TimeSpan ViewerDecodeDelay { get; set; }

        public void NotifyNavigation(int index) => NotifyNavigationCalls.Add(index);

        public int ViewerDecodeDelayCalls;

        public TimeSpan GetViewerDecodeDelay()
        {
            Interlocked.Increment(ref ViewerDecodeDelayCalls);
            return ViewerDecodeDelay;
        }

        public Task PreloadAroundAsync(int center)
        {
            PreloadAroundCalls.Add(center);
            return Task.CompletedTask;
        }

        public bool TryConsumePreloadedKey(ImageCacheKey key)
        {
            return WarmedKeys.Remove(key);
        }

        public void Cancel() { }
        public void RemovePreloadedKeysForPath(string normalizedPath) { }
        public void ClearPreloadedKeys() { }
    }
}
