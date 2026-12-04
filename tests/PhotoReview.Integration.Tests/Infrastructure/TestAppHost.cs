using System.IO;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App;
using PhotoReview.App.Composition;
using PhotoReview.App.Coordinators;
using PhotoReview.App.Services;
using PhotoReview.App.ViewModels;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Decoding.Wic;

namespace PhotoReview.Integration.Tests.Infrastructure;

/// <summary>
/// Builds the shared production graph (<see cref="SharedServiceRegistration.AddPhotoReviewShared"/> with the same
/// <see cref="SharedServiceOptions"/> the Win32 shell uses) plus test host services, and drives the real
/// <see cref="MainViewModel"/> without any window. Test seams (<see cref="IExplorerOrderProvider"/>,
/// <see cref="IRecycleBin"/>, <see cref="IPresentationObserver"/>, <see cref="IMoveOverride"/>,
/// <see cref="IPreloadController"/>) are layered on top.
/// </summary>
/// <remarks>
/// Must be called on the STA thread (<see cref="StaTestHost.RunAsync(System.Func{Task})"/>): the UI scheduler and the
/// catalog bind to that thread.
/// </remarks>
internal static class TestAppHost
{
    /// <summary>Builds the graph and starts loading <paramref name="initialPath"/> if given, as the shell's startup does.</summary>
    internal static TestApp Create(string? initialPath, TestHostHooks? hooks = null)
    {
        var dispatcher = StaTestHost.Dispatcher;
        var services = new ServiceCollection();
        services.AddSingleton<IUiScheduler>(new TestUiDispatcher(dispatcher));
        services.AddSingleton<IFolderPicker>(new NoFolderPicker());
        services.AddSingleton<IClipboardService>(new NoClipboard());
        services.AddSingleton<IPresentationSinkFactory>(sp => new TestSinkFactory(dispatcher, sp.GetRequiredService<ReviewMetrics>()));
        services.AddPhotoReviewShared(new SharedServiceOptions(PixelBufferImageCodec.Instance, null,
            _ => new WicDirectDecoder(PixelBufferImageCodec.Instance)));

        // Factory registration: the container disposes what it created, never an instance handed to AddSingleton(instance).
        if (hooks?.Explorer is { } explorerOrder)
            services.AddSingleton<IExplorerOrderProvider>(_ => explorerOrder);
        // Never the real WindowsRecycleBin: a test that deletes must pass its own bin (TestHostHooks.RecycleBin).
        services.AddSingleton(hooks?.RecycleBin ?? ThrowingRecycleBin.Instance);
        // Never a real dialog. Without TestHostHooks.Dialogs every dialog is unexpected and fails the body through the log guard.
        services.AddSingleton<IDialogService>((hooks?.Dialogs ?? new RecordingDialogs { Strict = true }).Service);
        if (hooks?.OnPresented is { } onPresented)
            services.AddSingleton<IPresentationObserver>(new DelegatePresentationObserver(onPresented));
        if (hooks?.MoveOverride is { } moveOverride)
            services.AddSingleton<IMoveOverride>(new DelegateMoveOverride(moveOverride));
        if (hooks?.DisablePreload == true)
            services.AddSingleton<IPreloadController>(new NoOpPreloadController());
        hooks?.Configure?.Invoke(services);

        var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<SettingsStore>();
        if (hooks?.InitialSettings is { } initialSettings)
        {
            // Before the view model and its preview service exist: several settings are captured once at construction.
            var settings = store.Current;
            initialSettings(settings);
            store.Save(settings);
        }
        if (hooks?.SortMode is { } sortMode)
        {
            // Before the load starts: FolderLoadCoordinator reads the sort mode once per load. Through
            // SettingsStore.Save (into the test's redirected temp data root), as the Settings dialog does.
            var settings = store.Current;
            settings.ImageSortMode = sortMode;
            store.Save(settings);
        }

        var viewModel = MainViewModelCompositionRoot.Create(provider);
        var app = new TestApp(provider, viewModel, store);
        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            viewModel.Presenter.DeferNextPreloadKick = true; // P-1: the launch image's frame first, then preloading
            viewModel.OpenPathAsync(initialPath).FireAndLog("Open initial path failed");
        }
        return app;
    }

    private sealed class TestUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
    {
        public bool CheckAccess() => dispatcher.CheckAccess();

        public void Post(Action action) => Post(action, UiPriority.Normal);

        public void Post(Action action, UiPriority priority) => _ = dispatcher.BeginInvoke(action, Map(priority));

        public Task InvokeAsync(Action action) => InvokeAsync(action, UiPriority.Normal);

        public Task InvokeAsync(Action action, UiPriority priority) => dispatcher.InvokeAsync(action, Map(priority)).Task;

        public ValueTask YieldAsync(CancellationToken cancellationToken = default) => YieldAsync(UiPriority.Background, cancellationToken);

        public async ValueTask YieldAsync(UiPriority priority, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Dispatcher.Yield(Map(priority));
        }

        private static DispatcherPriority Map(UiPriority priority) => priority switch
        {
            UiPriority.Send => DispatcherPriority.Send,
            UiPriority.Render => DispatcherPriority.Render,
            UiPriority.Background => DispatcherPriority.Background,
            _ => DispatcherPriority.Normal,
        };
    }

    private sealed class TestSinkFactory(Dispatcher dispatcher, ReviewMetrics metrics) : IPresentationSinkFactory
    {
        public IPresentationSink Create(MainViewModelSinkCallbacks callbacks) => new TestSink(dispatcher, metrics, callbacks);
    }

    /// <summary>Headless sink: forwards to the view model and counts (ADR 0005) any update that arrives off the UI thread.</summary>
    private sealed class TestSink(Dispatcher dispatcher, ReviewMetrics metrics, MainViewModelSinkCallbacks callbacks) : IPresentationSink
    {
        public void SetCurrentImage(object? image, bool isFileChange = false) => OnUi(() => callbacks.SetCurrentImage(image, isFileChange));
        public void SetStatusText(string status) => OnUi(() => callbacks.SetStatusText(status));
        public void ApplyInitialViewMode() => OnUi(callbacks.ApplyInitialViewMode);
        public void OnPresented(string path) => OnUi(() => callbacks.OnPresented(path));
        public void TracePresented(long token, string kind, long assignedTimestamp) { }

        private void OnUi(Action action)
        {
            if (dispatcher.CheckAccess())
            {
                action();
                return;
            }
            metrics.RecordCrossThreadPresent();
            dispatcher.Invoke(action);
        }
    }

    private sealed class NoFolderPicker : IFolderPicker
    {
        public string? PickFolder(string title, string? initialFolder) => null;
    }

    private sealed class NoClipboard : IClipboardService
    {
        public bool TrySetText(string text) => true;
    }
}

/// <summary>One graph and its view model. <see cref="Dispose"/> mirrors the shell window's close path. STA thread only.</summary>
internal sealed class TestApp(ServiceProvider services, MainViewModel viewModel, SettingsStore settingsStore) : IDisposable
{
    private bool _disposed;

    public ServiceProvider Services { get; } = services;
    public MainViewModel ViewModel { get; } = viewModel;
    public SettingsStore SettingsStore { get; } = settingsStore;
    public AppSettings Settings => SettingsStore.Current;
    public IReadOnlyList<string> Files => ViewModel.Catalog.Paths;

    /// <summary>Changes the settings through <see cref="Core.Settings.SettingsStore.Save"/>, as the Settings dialog does.</summary>
    public void SaveSettings(Action<AppSettings> change)
    {
        var settings = SettingsStore.Current;
        change(settings);
        SettingsStore.Save(settings);
    }

    public string Diagnose(IEnumerable<string> presented)
        => $"presented=[{string.Join(", ", presented.Select(Path.GetFileName))}] folder='{ViewModel.FolderText}' status='{ViewModel.StatusText}'";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            ViewModel.CloseSession();
        }
        finally
        {
            // The preload workers must stop even when closing the session threw.
            (ViewModel.PreloadController as IDisposable)?.Dispose();
            Services.Dispose();
        }
    }

    /// <summary>Disposes <paramref name="app"/> on the STA thread; for the <c>finally</c> of a test.</summary>
    public static async Task CloseAsync(TestApp? app)
    {
        if (app is null) return;
        await StaTestHost.RunAsync(() =>
        {
            app.Dispose();
            return Task.CompletedTask;
        });
    }
}

/// <summary>Plain data describing which seams a given test overrides; consumed only by <see cref="TestAppHost.Create"/>.</summary>
internal sealed class TestHostHooks
{
    /// <summary>Alternate Explorer order provider (INV-7, INV-9).</summary>
    public IExplorerOrderProvider? Explorer { get; init; }

    /// <summary>Alternate recycle-bin implementation.</summary>
    public IRecycleBin? RecycleBin { get; init; }

    /// <summary>
    /// D-02: records (and answers) the dialogs the app would show. Unset: every dialog is unexpected and fails the body.
    /// </summary>
    public RecordingDialogs? Dialogs { get; init; }

    /// <summary>Raised once an image has finished presenting.</summary>
    public Action<string>? OnPresented { get; init; }

    /// <summary>Overrides the physical file-move step; (source, destination).</summary>
    public Func<string, string, Task>? MoveOverride { get; init; }

    /// <summary>
    /// Tests run the real production preload graph by default. Set true only for a test that asserts exact read/decode
    /// counts and is destabilised by background preload racing those counts; explain why at the call site.
    /// </summary>
    public bool DisablePreload { get; init; }

    /// <summary>
    /// Sort mode applied before the initial load. Unset keeps the store's default
    /// (<see cref="ImageSortMode.Default"/>), a mode that never queries Explorer (<see cref="SortModePolicy"/>),
    /// so a test of the Explorer order (INV-7/INV-9) must pick a mode that uses it, e.g. <see cref="ImageSortMode.Name"/>.
    /// </summary>
    public ImageSortMode? SortMode { get; init; }

    /// <summary>Settings saved before the view model (and the preview service it creates) is built.</summary>
    public Action<AppSettings>? InitialSettings { get; init; }

    /// <summary>Extra registrations applied last (a later registration wins).</summary>
    public Action<IServiceCollection>? Configure { get; init; }
}

internal sealed class DelegatePresentationObserver(Action<string> onPresented) : IPresentationObserver
{
    public void OnPresented(string path) => onPresented(path);
}

internal sealed class DelegateMoveOverride(Func<string, string, Task> moveAsync) : IMoveOverride
{
    public Task MoveAsync(string source, string destination) => moveAsync(source, destination);
}

/// <summary>
/// Default <see cref="IRecycleBin"/> of <see cref="TestAppHost.Create"/>: fails loudly instead of letting a test
/// send files to (or restore from) the user's real Recycle Bin.
/// </summary>
internal sealed class ThrowingRecycleBin : IRecycleBin
{
    public static readonly IRecycleBin Instance = new ThrowingRecycleBin();

    public void SendToRecycleBin(string path) =>
        throw new InvalidOperationException($"Test used the Recycle Bin without passing TestHostHooks.RecycleBin: {path}");

    public bool TryRestore(string originalPath, long expectedSize, DateTime expectedLastWriteUtc) =>
        throw new InvalidOperationException($"Test used the Recycle Bin without passing TestHostHooks.RecycleBin: {originalPath}");
}

/// <summary>Used only when a test opts out of preload via <see cref="TestHostHooks.DisablePreload"/>.</summary>
internal sealed class NoOpPreloadController : IPreloadController
{
    public Task PreloadAroundAsync(int center) => Task.CompletedTask;
    public bool TryConsumePreloadedKey(ImageCacheKey key) => false;
    public void Cancel() { }
    public void RemovePreloadedKeysForPath(string normalizedPath) { }
    public void ClearPreloadedKeys() { }
}

/// <summary>
/// D-02: what <see cref="TestHostHooks.Dialogs"/> records. Confirmations are answered by <see cref="ConfirmationAnswer"/>
/// (default: No, the safe answer, so a delete the test did not mean to confirm never happens).
/// </summary>
internal sealed class RecordingDialogs
{
    private readonly object _gate = new();
    private readonly List<(string Title, string Message)> _confirmations = [];
    private readonly List<(string Title, string Message)> _errors = [];

    public RecordingDialogs() => Service = new DialogService(this);

    /// <summary>Every dialog is also logged as an application error, which <see cref="StaTestHost"/> turns into a failure.</summary>
    public bool Strict { get; init; }

    /// <summary>The answer returned by <c>ShowConfirmation</c>.</summary>
    public Func<string, string, bool> ConfirmationAnswer { get; set; } = (_, _) => false;

    /// <summary>Invoked (on the calling thread) the moment a confirmation is asked, before it is answered.</summary>
    public Action<string, string>? OnConfirmation { get; set; }

    public IReadOnlyList<(string Title, string Message)> Confirmations { get { lock (_gate) return [.. _confirmations]; } }

    public IReadOnlyList<(string Title, string Message)> Errors { get { lock (_gate) return [.. _errors]; } }

    internal IDialogService Service { get; }

    private void Unexpected(string kind, string detail)
    {
        if (Strict) AppLog.Error($"Unexpected dialog in a test: {kind} {detail}");
    }

    private sealed class DialogService(RecordingDialogs owner) : IDialogService
    {
        public bool ShowConfirmation(string title, string message)
        {
            lock (owner._gate) owner._confirmations.Add((title, message));
            owner.Unexpected("confirmation", $"{title}: {message}");
            owner.OnConfirmation?.Invoke(title, message);
            return owner.ConfirmationAnswer(title, message);
        }

        public void ShowMessage(string title, string message) => owner.Unexpected("message", $"{title}: {message}");

        public void ShowError(string title, string message)
        {
            lock (owner._gate) owner._errors.Add((title, message));
            owner.Unexpected("error", $"{title}: {message}");
        }

        public string? PickFolder(string? initialFolder = null) => null;

        public bool ShowBatchReview(IReadOnlyList<string> paths)
        {
            owner.Unexpected("batch review", string.Join(", ", paths));
            return false;
        }

        public void ShowRecovery() => owner.Unexpected("recovery", "");
        public void ShowDiagnostics() => owner.Unexpected("diagnostics", "");

        public bool ShowSettings()
        {
            owner.Unexpected("settings", "");
            return false;
        }

        public void ShowBenchmark(string? folder = null) => owner.Unexpected("benchmark", folder ?? "");
        public void ShowSkippedFiles(IReadOnlyList<SkippedEntry> entries) => owner.Unexpected("skipped files", "");
    }
}
