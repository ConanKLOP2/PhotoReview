using System.IO;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Composition;
using PhotoReview.App.Services;
using PhotoReview.App.Coordinators;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.LibRaw;
using PhotoReview.Imaging.Raw;

namespace PhotoReview.App.Tests;

[Trait("Category", "HotPath")]
public class CompositionRootTests
{
    [Fact]
    public async Task SharedGraph_RecoveryRetryTakesTheFileActionGate()
    {
        // RV-C08: the Recovery retry must share the app's INV-4 gate, not run alongside a Move/Copy/Delete/Undo.
        using var provider = SharedTestHost.Build();
        var gate = provider.GetRequiredService<FileActionService>();
        var retry = provider.GetRequiredService<RecoveryRetryService>();
        var lease = gate.TryBegin();
        Assert.NotNull(lease);
        try
        {
            // Refused before anything is read: the paths do not need to exist.
            var result = await retry.RetryMoveOrCopyAsync(new JournalEntry("rv-c08", FileOperationType.Move, JournalState.Failed,
                @"Z:\rv-c08\a.jpg", @"Z:\rv-c08\sel\a.jpg", 1, DateTime.UnixEpoch, DateTime.UnixEpoch, "x"));

            Assert.False(result.Succeeded);
            Assert.Equal(PhotoReview.Core.Localization.Tr.CoreRecoveryBusy, result.Message);
        }
        finally
        {
            lease!.Dispose();
        }
    }

    [Fact]
    public void SharedGraph_RegistersAllExpectedCoreServices()
    {
        using var provider = SharedTestHost.Build();

        // 1. Core Abstractions
        Assert.NotNull(provider.GetRequiredService<IAppPaths>());
        Assert.NotNull(provider.GetRequiredService<IFileSystem>());
        Assert.NotNull(provider.GetRequiredService<IClock>());
        Assert.NotNull(provider.GetRequiredService<ILog>());

        // 2. Settings & Session
        Assert.NotNull(provider.GetRequiredService<SettingsStore>());
        Assert.NotNull(provider.GetRequiredService<SessionStore>());

        // 3. Journal & File Actions
        Assert.NotNull(provider.GetRequiredService<OperationJournal>());
        Assert.NotNull(provider.GetRequiredService<RecoveryRetryService>());
        Assert.NotNull(provider.GetRequiredService<FileHashService>());

        // 4. Diagnostics & Metrics
        Assert.NotNull(provider.GetRequiredService<ReviewMetrics>());

        // 5. Platform Services
        Assert.NotNull(provider.GetRequiredService<IExplorerOrderProvider>());
        Assert.NotNull(provider.GetRequiredService<IRecycleBin>());
        Assert.NotNull(provider.GetRequiredService<IMemoryProbe>());
        Assert.NotNull(provider.GetRequiredService<INaturalComparer>());
        Assert.NotNull(provider.GetRequiredService<IKeyNameValidator>());
        Assert.NotNull(provider.GetRequiredService<IUiScheduler>());
        Assert.NotNull(provider.GetRequiredService<ViewportSizeSource>());
        Assert.NotNull(provider.GetRequiredService<IPresentationObserver>());

        // 6. Imaging & Decoding
        Assert.NotNull(provider.GetRequiredService<IImageDecoderFactory>());
        Assert.NotNull(provider.GetRequiredService<ThumbnailCache>());
        Assert.NotNull(provider.GetRequiredService<PreviewStateContext>());
        Assert.NotNull(provider.GetRequiredService<PreviewImageService>());
        Assert.NotNull(provider.GetRequiredService<Func<Func<CatalogEntry[]>, Func<int>, PreloadScheduler>>());
    }

    [Fact]
    public void SharedGraph_DecoderFactoryRoutesEveryBackendThroughRawSupportGate()
    {
        using var provider = SharedTestHost.Build();
        var factory = provider.GetRequiredService<IImageDecoderFactory>();

        Assert.IsType<FormatRoutingDecoder>(factory.Create(DecoderBackend.Wpf));
        Assert.IsType<FormatRoutingDecoder>(factory.Create(DecoderBackend.WicDirect));
    }

    [Fact]
    [Trait("Category", "Native")]
    public void SharedGraph_DecoderFactoryRegistersLibRawOnlyWhenNativeProbeSucceeds()
    {
        using var provider = SharedTestHost.Build();
        var factory = provider.GetRequiredService<IImageDecoderFactory>();
        var available = LibRawAvailability.Probe(out var reason);

        Assert.Equal(available, factory.IsRegistered(DecoderBackend.LibRaw));
        if (available)
        {
            Assert.IsType<FormatRoutingDecoder>(factory.Create(DecoderBackend.LibRaw));
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
    }

    // AR02a step 1: the shared graph must be able to build the view model.
    [Fact]
    public void SharedGraph_ResolvesMainViewModel()
    {
        using var provider = SharedTestHost.Build();

        Assert.NotNull(provider.GetRequiredService<PhotoReview.App.ViewModels.MainViewModel>());
    }

    // MainViewModel.Metrics (read by the benchmark and diagnostics reports) must be the
    // ReviewMetrics singleton the presenter/preview services record into, not a private empty one.
    [Fact]
    public void SharedGraph_MainViewModelMetrics_IsSharedReviewMetricsSingleton()
    {
        using var provider = SharedTestHost.Build();

        var vm = provider.GetRequiredService<PhotoReview.App.ViewModels.MainViewModel>();

        Assert.Same(provider.GetRequiredService<ReviewMetrics>(), vm.Metrics);
    }

    // Q-R27: the app's journal must hold its live markers in the cross-process (named kernel object) registry; the
    // in-process default would let another PhotoReview's startup reconcile fail an operation still running here.
    [Fact]
    public void SharedGraph_JournalUsesWindowsLiveOperationRegistry()
    {
        using var provider = SharedTestHost.Build();

        var registry = provider.GetRequiredService<ILiveOperationRegistry>();

        Assert.IsType<PhotoReview.Platform.Windows.WindowsLiveOperationRegistry>(registry);
        Assert.Same(registry, provider.GetRequiredService<OperationJournal>().LiveOperations);
    }

    // AR02a step 2 (F4): ThumbnailCache/PreviewImageService must read their disk directory from
    // IAppPaths instead of duplicating the hard-coded %LOCALAPPDATA%\PhotoReview\{cache,thumbnails}
    // default independently -- otherwise IAppPaths and the imaging services can silently disagree.
    [Fact]
    public void SharedGraph_ThumbnailCacheAndPreviewImageService_UseAppPathsDiskDirectories()
    {
        using var provider = SharedTestHost.Build();

        var paths = provider.GetRequiredService<IAppPaths>();
        var thumbnailCache = provider.GetRequiredService<ThumbnailCache>();
        var previewImageService = provider.GetRequiredService<PreviewImageService>();

        Assert.Equal(paths.ThumbnailCacheDir, thumbnailCache.DiskDirectory);
        Assert.Equal(paths.PreviewCacheDir, previewImageService.DiskDirectory);
    }

    // Default (no PHOTOREVIEW_DATA_ROOT override) IAppPaths cache directories must equal the
    // literal defaults ThumbnailCache/PreviewImageService used to hard-code themselves, so that
    // routing them through IAppPaths does not orphan an existing user's on-disk cache.
    [Fact]
    public void AppPaths_DefaultCacheDirectories_MatchOldHardCodedDefaults()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var oldThumbnailDefault = Path.Combine(localAppData, "PhotoReview", "thumbnails");
        var oldPreviewDefault = Path.Combine(localAppData, "PhotoReview", "cache");

        var paths = new PhotoReview.Core.AppPaths(localAppData);

        Assert.Equal(oldThumbnailDefault, paths.ThumbnailCacheDir);
        Assert.Equal(oldPreviewDefault, paths.PreviewCacheDir);
    }

    // NOTE: AppPaths deliberately does NOT redirect PreviewCacheDir/ThumbnailCacheDir when
    // PHOTOREVIEW_DATA_ROOT is set (see AppPathsTests.WithOverrideRedirectsJournalSessionsAndLogWhileKeepingConfigAndCache) --
    // only JournalFile/SessionsDir/LogFile move. Isolating on-disk image caches under
    // PHOTOREVIEW_DATA_ROOT is therefore still open (F4 is only fixed for the *duplication*, not
    // the isolation gap) and stays out of AR02a's scope. This test proves the DI wiring reads
    // whatever IAppPaths.ThumbnailCacheDir currently resolves to, override or not.
    [Collection("GlobalState")]
    public sealed class CacheDirectoriesFollowAppPathsUnderDataRootOverride
    {
        [Fact]
        public void SharedGraph_WithDataRootOverride_ThumbnailCacheDiskDirectory_MatchesAppPaths()
        {
            using var dataRoot = new DataRootFixture();

            using var provider = SharedTestHost.Build();

            var paths = provider.GetRequiredService<IAppPaths>();
            var thumbnailCache = provider.GetRequiredService<ThumbnailCache>();

            Assert.Equal(paths.ThumbnailCacheDir, thumbnailCache.DiskDirectory);
        }
    }

    // AR02a step 3 (F3): default ViewportSizeSource.Get returns (0, 0), matching the old
    // hard-coded behavior, until something rewires it.
    [Fact]
    public void SharedGraph_ViewportSizeSource_DefaultsToZeroZero()
    {
        using var provider = SharedTestHost.Build();

        var (w, h) = provider.GetRequiredService<ViewportSizeSource>().Get();

        Assert.Equal(0, w);
        Assert.Equal(0, h);
    }

    // AR02a step 4: the default presentation observer does nothing until a host or a test registers its own.
    [Fact]
    public void SharedGraph_DefaultPresentationObserver_IsNullPresentationObserver()
    {
        using var provider = SharedTestHost.Build();

        Assert.Same(NullPresentationObserver.Instance, provider.GetRequiredService<IPresentationObserver>());
    }

    // AR02a step 5: registering an IPreloadController override must suppress the real
    // PreloadScheduler entirely -- MainViewModelCompositionRoot must not create one it never uses.
    [Fact]
    public void SharedGraph_WithRegisteredPreloadControllerOverride_MainViewModel_UsesOverrideInstead()
    {
        var fake = new FakePreloadController();
        using var provider = SharedTestHost.Build(s => s.AddSingleton<IPreloadController>(fake));

        var viewModel = provider.GetRequiredService<PhotoReview.App.ViewModels.MainViewModel>();

        Assert.Same(fake, viewModel.PreloadController);
    }

    private sealed class FakePreloadController : IPreloadController
    {
        public Task PreloadAroundAsync(int center) => Task.CompletedTask;
        public bool TryConsumePreloadedKey(ImageCacheKey key) => false;
        public void Cancel() { }
        public void RemovePreloadedKeysForPath(string normalizedPath) { }
        public void ClearPreloadedKeys() { }
    }

    // AR02a step 6: with no IMoveOverride registered, FileActionService/UndoService receive a
    // null moveOverride (production moves files for real).
    [Fact]
    public void SharedGraph_WithNoMoveOverrideRegistered_FileActionServiceAndUndoService_HaveNullMoveOverride()
    {
        using var provider = SharedTestHost.Build();

        var fileActions = provider.GetRequiredService<FileActionService>();
        var undo = provider.GetRequiredService<UndoService>();

        var fileActionsOverride = typeof(FileActionService)
            .GetField("_moveOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fileActions);
        var undoOverride = typeof(UndoService)
            .GetField("_moveOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(undo);

        Assert.Null(fileActionsOverride);
        Assert.Null(undoOverride);
    }

    // A registered IMoveOverride must reach both services as their moveOverride delegate.
    [Fact]
    public void SharedGraph_WithMoveOverrideRegistered_FileActionServiceAndUndoService_UseIt()
    {
        var fake = new FakeMoveOverride();
        using var provider = SharedTestHost.Build(s => s.AddSingleton<IMoveOverride>(fake));

        var fileActions = provider.GetRequiredService<FileActionService>();
        var undo = provider.GetRequiredService<UndoService>();

        var fileActionsOverride = (Func<string, string, Task>?)typeof(FileActionService)
            .GetField("_moveOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fileActions);
        var undoOverride = (Func<string, string, Task>?)typeof(UndoService)
            .GetField("_moveOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(undo);

        Assert.NotNull(fileActionsOverride);
        Assert.NotNull(undoOverride);
        Assert.Same(fake, fileActionsOverride!.Target);
        Assert.Same(fake, undoOverride!.Target);
    }

    private sealed class FakeMoveOverride : IMoveOverride
    {
        public Task MoveAsync(string source, string destination) => Task.CompletedTask;
    }

    [Fact]
    public void SharedGraph_SourceBytesCachePolicy_DisabledWhenSettingOff()
    {
        using var provider = SharedTestHost.Build();

        var settingsStore = provider.GetRequiredService<SettingsStore>();
        settingsStore.Current.UseSourceBytesCache = false;

        var policy = provider.GetRequiredService<SourceBytesCachePolicy>();

        Assert.Null(policy.Cache);
    }

    // Lost in T46d together with the decode width: PreviewStateContext.IsOriginalLoadingMode stayed
    // at its default (false), so LoadingMode.Original still produced downscaled previews.
    [Fact]
    public void SharedGraph_PreviewStateContext_IsOriginalLoadingMode_FollowsSettings()
    {
        using var provider = SharedTestHost.Build();

        var settingsStore = provider.GetRequiredService<SettingsStore>();
        _ = provider.GetRequiredService<PreviewImageService>();
        var ctx = provider.GetRequiredService<PreviewStateContext>();

        settingsStore.Current.LoadingMode = PhotoReview.Core.Model.LoadingMode.Original;
        Assert.True(ctx.IsOriginalLoadingMode());
        settingsStore.Current.LoadingMode = PhotoReview.Core.Model.LoadingMode.Preview;
        Assert.False(ctx.IsOriginalLoadingMode());
    }

    [Fact]
    public void SharedGraph_SourceBytesCachePolicy_EnabledSharesSameCacheAcrossConsumers()
    {
        using var provider = SharedTestHost.Build();

        var settingsStore = provider.GetRequiredService<SettingsStore>();
        settingsStore.Current.UseSourceBytesCache = true;

        var policy = provider.GetRequiredService<SourceBytesCachePolicy>();
        Assert.NotNull(policy.Cache);

        var fileHashService = provider.GetRequiredService<FileHashService>();
        var previewImageService = provider.GetRequiredService<PreviewImageService>();

        var fileHashCache = typeof(FileHashService)
            .GetField("_sourceBytesCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(fileHashService);
        var previewCacheField = typeof(PreviewImageService)
            .GetField("_sourceBytesCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(previewImageService);

        Assert.Same(policy.Cache, fileHashCache);
        Assert.Same(policy.Cache, previewCacheField);
    }

    [Fact]
    public void SharedGraph_SingletonsReturnSameInstance()
    {
        using var provider = SharedTestHost.Build();

        var store1 = provider.GetRequiredService<SettingsStore>();
        var store2 = provider.GetRequiredService<SettingsStore>();
        Assert.Same(store1, store2);

        var preview1 = provider.GetRequiredService<PreviewImageService>();
        var preview2 = provider.GetRequiredService<PreviewImageService>();
        Assert.Same(preview1, preview2);

        var metrics1 = provider.GetRequiredService<ReviewMetrics>();
        var metrics2 = provider.GetRequiredService<ReviewMetrics>();
        Assert.Same(metrics1, metrics2);
    }

    [Fact]
    public void SharedGraph_PreloadSchedulerFactory_ProducesValidScheduler()
    {
        using var provider = SharedTestHost.Build();

        var factory = provider.GetRequiredService<Func<Func<CatalogEntry[]>, Func<int>, PreloadScheduler>>();
        var scheduler = factory(() => [new CatalogEntry("image1.jpg")], () => 0);

        Assert.NotNull(scheduler);
        var probeField = typeof(PreloadScheduler).GetField("_memoryProbe", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.Same(provider.GetRequiredService<IMemoryProbe>(), probeField!.GetValue(scheduler));
        scheduler.Dispose();
    }

    [Fact]
    public void SharedGraph_MainViewModel_UsesRealSchedulerWithRegisteredMemoryProbe()
    {
        using var provider = SharedTestHost.Build();

        var viewModel = provider.GetRequiredService<PhotoReview.App.ViewModels.MainViewModel>();
        var controller = Assert.IsType<PreloadControllerAdapter>(viewModel.PreloadController);
        var scheduler = GetScheduler(controller);
        var probeField = typeof(PreloadScheduler).GetField("_memoryProbe", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.Same(provider.GetRequiredService<IMemoryProbe>(), probeField!.GetValue(scheduler));
        controller.Dispose();
    }

    // The window disposes the view model's preload controller when it closes: that must reach the production scheduler.
    [Fact]
    public void SharedGraph_DisposingTheViewModelsPreloadController_DisposesTheProductionPreloadScheduler()
    {
        using var provider = SharedTestHost.Build();
        var viewModel = provider.GetRequiredService<PhotoReview.App.ViewModels.MainViewModel>();
        var controller = Assert.IsType<PreloadControllerAdapter>(viewModel.PreloadController);
        var scheduler = GetScheduler(controller);

        (viewModel.PreloadController as IDisposable)?.Dispose();

        var disposedField = typeof(PreloadScheduler).GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True((bool)disposedField!.GetValue(scheduler)!);
        Assert.True(scheduler.PreloadAroundAsync(0).IsCompletedSuccessfully);
    }

    private static PreloadScheduler GetScheduler(PreloadControllerAdapter controller)
    {
        var factoryField = typeof(PreloadControllerAdapter).GetField("_getScheduler", BindingFlags.Instance | BindingFlags.NonPublic);
        return ((Func<PreloadScheduler>)factoryField!.GetValue(controller)!)();
    }
}
