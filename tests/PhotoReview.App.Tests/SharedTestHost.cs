using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Composition;
using PhotoReview.App.Coordinators;
using PhotoReview.App.Services;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Decoding.Wic;

namespace PhotoReview.App.Tests;

/// <summary>
/// The shared production graph (<see cref="SharedServiceRegistration.AddPhotoReviewShared"/>) composed with inert host services and
/// the same <see cref="SharedServiceOptions"/> the Win32 shell uses.
/// </summary>
internal static class SharedTestHost
{
    public static ServiceCollection CreateServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUiScheduler>(new InlineUi());
        services.AddSingleton<IDialogService>(new SilentDialogs());
        services.AddSingleton<IFolderPicker>(new NoFolderPicker());
        services.AddSingleton<IClipboardService>(new NoClipboard());
        services.AddSingleton<IPresentationSinkFactory>(new NullSinkFactory());
        services.AddPhotoReviewShared(new SharedServiceOptions(PixelBufferImageCodec.Instance, null,
            _ => new WicDirectDecoder(PixelBufferImageCodec.Instance)));
        return services;
    }

    /// <summary>Builds the graph; <paramref name="overrides"/> run last, so a later registration wins.</summary>
    public static ServiceProvider Build(Action<IServiceCollection>? overrides = null)
    {
        var services = CreateServices();
        overrides?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class InlineUi : IUiScheduler
    {
        public void Post(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public ValueTask YieldAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class SilentDialogs : IDialogService
    {
        public bool ShowConfirmation(string title, string message) => false;
        public void ShowMessage(string title, string message) { }
        public void ShowError(string title, string message) { }
        public string? PickFolder(string? initialFolder = null) => null;
        public bool ShowBatchReview(IReadOnlyList<string> paths) => false;
        public void ShowRecovery() { }
        public void ShowDiagnostics() { }
        public bool ShowSettings() => false;
        public void ShowBenchmark(string? folder = null) { }
        public void ShowSkippedFiles(IReadOnlyList<SkippedEntry> entries) { }
    }

    private sealed class NoFolderPicker : IFolderPicker
    {
        public string? PickFolder(string title, string? initialFolder) => null;
    }

    private sealed class NoClipboard : IClipboardService
    {
        public bool TrySetText(string text) => true;
    }

    private sealed class NullSinkFactory : IPresentationSinkFactory
    {
        public IPresentationSink Create(MainViewModelSinkCallbacks callbacks) => new NullSink();
    }

    private sealed class NullSink : IPresentationSink
    {
        public void SetCurrentImage(object? image, bool isFileChange = false) { }
        public void SetStatusText(string status) { }
        public void ApplyInitialViewMode() { }
        public void OnPresented(string path) { }
        public void TracePresented(long token, string kind, long assignedTimestamp) { }
    }
}
