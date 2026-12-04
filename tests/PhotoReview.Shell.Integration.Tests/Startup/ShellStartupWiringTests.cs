using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Coordinators;
using PhotoReview.App.Services;
using PhotoReview.Core;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.FileActions;
using PhotoReview.Core.Localization;
using PhotoReview.Core.Model;
using PhotoReview.Core.Settings;
using PhotoReview.Imaging;
using PhotoReview.Platform.Windows;
using PhotoReview.Shell.Interop;
using PhotoReview.Shell.Win32;
using PhotoReview.Shell.Win32.Dialogs;
using PhotoReview.Shell.Win32.Hosting;
using PhotoReview.Shell.Win32.Startup;

namespace PhotoReview.Shell.Integration.Tests.Startup;

/// <summary>
/// WP-37: startup behaviour that used to be pinned only through the removed WPF <c>App</c> class, now asserted on the real
/// <see cref="ShellStartup"/> (same harness and rules as <see cref="ShellStartupTests"/>).
/// </summary>
[Collection("ShellStartup")]
[Trait("Category", "UI")]
[Trait("Category", "Integration")]
public sealed class ShellStartupWiringTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    private const uint FaultMessage = 0x8000 + 0x2F1; // WM_APP range, unused by the shell

    private static bool WaitUntil(Func<bool> condition) => SpinWait.SpinUntil(condition, Bound);

    private static string Jpeg(string root) => TestJpeg.WriteTo(Path.Combine(root, "photos", "a.jpg"));

    private static AppPaths PathsOf(string root) => new(root, Path.Combine(root, "data"), isolateConfig: true);

    private static void WriteConfigText(string root, string json)
    {
        var paths = PathsOf(root);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ConfigFile)!);
        File.WriteAllText(paths.ConfigFile, json);
    }

    private static void WriteConfig(string root, AppSettings settings) =>
        WriteConfigText(root, JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings));

    /// <summary>The run's private log (ShellRun): empty when nothing was written.</summary>
    private static string ReadLog(string root)
    {
        var path = Path.Combine(root, "test-log", "app.log");
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Func<ShellStartupOptions, ShellStartupOptions> WithDialogs(IDialogService dialogs) => options => options with
    {
        ServiceOverrides = services =>
        {
            options.ServiceOverrides?.Invoke(services);
            services.AddSingleton(dialogs);
        },
    };

    private static void StopAndAssertClean(ShellRun run)
    {
        run.RequestClose();
        Assert.True(run.WaitForExit(Bound), "the shell did not exit after WM_CLOSE: " + run.Diagnostics);
        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
    }

    /// <summary>The window is up and the synchronous rest of the startup turn has run (a UI round trip queues behind it).</summary>
    private static void WaitForStartupTurn(ShellRun run)
    {
        Assert.True(run.WaitForMain(), "no main window: " + run.Diagnostics);
        run.OnUi(() => { });
    }

    private static JournalEntry Failed(string id) => new(id, FileOperationType.Move, JournalState.Failed, @"C:\a.jpg", @"C:\b.jpg", 10,
        DateTime.UtcNow, DateTime.UtcNow, Error: "boom");

    // Journal recovery ------------------------------------------------------------------------

    [Fact]
    public void FailedJournalEntries_PromptDeclined_DoesNotOpenRecovery()
    {
        var root = ShellRun.NewRoot("declined");
        var dialogs = new RecordingDialogs { Confirm = false };
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => WithDialogs(dialogs)(options) with
        {
            JournalRecovery = _ => Task.FromResult<IReadOnlyList<JournalEntry>>([Failed("op-1"), Failed("op-2")]),
        });

        WaitForStartupTurn(run);
        StopAndAssertClean(run);

        var prompt = Assert.Single(dialogs.Confirmations);
        Assert.Equal((Tr.DialogStartupRecoveryFailedTitle, Tr.DialogStartupRecoveryFailedMessage(2)), prompt);
        Assert.Equal(0, dialogs.RecoveryShown);
    }

    [Fact]
    public void NoFailedJournalEntries_AsksNothing()
    {
        var root = ShellRun.NewRoot("nofailed");
        var dialogs = new RecordingDialogs { Confirm = true };
        var reconciled = false;
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => WithDialogs(dialogs)(options) with
        {
            JournalRecovery = _ =>
            {
                reconciled = true;
                return Task.FromResult<IReadOnlyList<JournalEntry>>([]);
            },
        });

        WaitForStartupTurn(run);
        StopAndAssertClean(run);

        Assert.True(reconciled);
        Assert.Empty(dialogs.Confirmations);
        Assert.Equal(0, dialogs.RecoveryShown);
    }

    [Fact]
    public void JournalReconcileThatThrows_IsLogged_AndStartupContinues()
    {
        var root = ShellRun.NewRoot("reconcilethrows");
        WriteConfig(root, new AppSettings { LoggingEnabled = true });
        var dialogs = new RecordingDialogs { Confirm = true };
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => WithDialogs(dialogs)(options) with
        {
            JournalRecovery = _ => Task.FromException<IReadOnlyList<JournalEntry>>(new InvalidOperationException("injected journal failure")),
        });

        WaitForStartupTurn(run);
        Assert.True(WaitUntil(() => run.Main!.FirstImagePresented), "startup did not continue: " + run.Diagnostics);
        StopAndAssertClean(run);

        var log = ReadLog(root);
        Assert.Contains("Startup journal recovery failed", log, StringComparison.Ordinal);
        Assert.Contains("injected journal failure", log, StringComparison.Ordinal);
        Assert.Empty(dialogs.Confirmations);
        Assert.Empty(dialogs.Errors);
    }

    // Second instance without an answer -------------------------------------------------------

    [Theory]
    [InlineData(InstanceMode.SingleWindow)]
    [InlineData(InstanceMode.PerFolder)]
    public void SecondInstance_WhenTheOwnerNeverAnswers_TellsTheUserOnceAndExitsZero(InstanceMode mode)
    {
        var root = ShellRun.NewRoot("noanswer");
        var jpeg = Jpeg(root);
        WriteConfig(root, new AppSettings { InstanceMode = mode });
        var prefix = "PRShellTest" + Guid.NewGuid().ToString("N")[..10];
        // An orphaned owner: the mutex name exists, but no pipe server will ever answer.
        using var orphan = new Mutex(initiallyOwned: false, InstanceKeys.For(mode, Path.GetDirectoryName(jpeg), prefix).MutexName);
        var dialogs = new RecordingDialogs();
        using var run = ShellRun.Start(root, [jpeg], prefix, WithDialogs(dialogs));

        Assert.True(run.WaitForExit(Bound), "the second instance did not exit: " + run.Diagnostics);

        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
        Assert.Null(run.Main);
        Assert.DoesNotContain("instanceLock", run.MarkNames);
        Assert.DoesNotContain("earlyDecodeStarted", run.MarkNames);
        var expected = mode == InstanceMode.PerFolder ? Tr.FolderAlreadyOpenInOtherInstance : Tr.AppAlreadyRunningNoResponse;
        Assert.Equal((Tr.AppTitle, expected), Assert.Single(dialogs.Messages));
    }

    // Startup failure -------------------------------------------------------------------------

    [Fact]
    public void StartupFailure_WhenTheErrorDialogItselfThrows_StillExitsWithTheFailureCode()
    {
        var root = ShellRun.NewRoot("failthrows");
        var dialogs = new RecordingDialogs { ThrowOnError = true };
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => WithDialogs(dialogs)(options) with
        {
            OnMainWindowReady = _ => throw new InvalidOperationException("injected startup failure"),
        });

        Assert.True(run.WaitForExit(Bound), "the shell did not exit: " + run.Diagnostics);

        Assert.Null(run.Error);
        Assert.Equal(ShellStartup.ExitStartupFailed, run.ExitCode);
        Assert.Single(dialogs.Errors);
        // Forced into the log although logging is off.
        Assert.Contains("Startup failed", ReadLog(root), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartupFailure_BeforeTheServicesExist_ReportsThroughTheFallbackDialog(bool dialogThrows)
    {
        var root = ShellRun.NewRoot("noservices");
        var taskDialogs = new RecordingTaskDialogs { Throw = dialogThrows };
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => options with
        {
            ServiceOverrides = _ => throw new InvalidOperationException("injected composition failure"),
            FallbackTaskDialogs = taskDialogs,
        });

        Assert.True(run.WaitForExit(Bound), "the shell did not exit: " + run.Diagnostics);

        Assert.Null(run.Error);
        Assert.Equal(ShellStartup.ExitStartupFailed, run.ExitCode);
        Assert.Null(run.Main);
        Assert.Equal(((nint)0, Tr.AppTitle, Tr.AppStartupFailed("injected composition failure"), TaskDialogKind.Error),
            Assert.Single(taskDialogs.Calls));
        Assert.Contains("injected composition failure", ReadLog(root), StringComparison.Ordinal);
    }

    // UI loop faults ---------------------------------------------------------------------------

    [Fact]
    public void RepeatedUiLoopFaults_AreLoggedAndSurvived_UntilTheFiftiethEndsTheShell()
    {
        const int Limit = 50;
        var root = ShellRun.NewRoot("loopfaults");
        var faults = new ThrowingHandler(FaultMessage);
        using var run = ShellRun.Start(root, [Jpeg(root)]);
        WaitForStartupTurn(run);
        Assert.True(WaitUntil(() => run.Main!.FirstImagePresented), run.Diagnostics);
        var main = run.Main!;
        run.OnUi(() => main.Window.AddMessageHandler(faults));
        var hwnd = main.Hwnd;

        for (var i = 0; i < Limit - 1; i++)
        {
            Assert.True(User32.PostMessage(hwnd, FaultMessage, 0, 0));
        }

        Assert.True(WaitUntil(() => faults.Thrown == Limit - 1), $"faults delivered: {faults.Thrown}; {run.Diagnostics}");
        // The loop still serves work after 49 faults (bounded: a dead loop must fail here, not hang).
        var roundTrip = main.Dispatcher.InvokeAsync(static () => { });
        Assert.True(WaitUntil(() => roundTrip.IsCompletedSuccessfully), run.Diagnostics);
        Assert.False(run.HasExited);

        Assert.True(User32.PostMessage(hwnd, FaultMessage, 0, 0));
        Assert.True(run.WaitForExit(Bound), "the 50th fault must end the shell: " + run.Diagnostics);

        Assert.Null(run.Error);
        Assert.Equal(ShellStartup.ExitStartupFailed, run.ExitCode);
        // Logging is off: every fault is forced into the log.
        Assert.Equal(Limit, ReadLog(root).Split("UI loop exception").Length - 1);
    }

    // Wiring -----------------------------------------------------------------------------------

    [Fact]
    public void RepairedSettings_AreReportedExactlyOnce()
    {
        var root = ShellRun.NewRoot("repaired");
        // ToggleKeepZoom's default "K" collides with the action: the load turns the shortcut off and reports it.
        WriteConfigText(root, """{"ConfigVersion":3,"Actions":[{"Name":"Mine","Shortcut":"K"}]}""");
        var dialogs = new RecordingDialogs();
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: WithDialogs(dialogs));

        WaitForStartupTurn(run);
        StopAndAssertClean(run);

        var expected = SettingsLoadRepairText.Build(["Shortcuts." + nameof(ShortcutMappings.ToggleKeepZoom)]);
        Assert.Equal((Tr.AppTitle, expected), Assert.Single(dialogs.Messages));
    }

    [Fact]
    public void CleanSettings_ShowNoRepairNotice()
    {
        var root = ShellRun.NewRoot("clean");
        WriteConfig(root, new AppSettings());
        var dialogs = new RecordingDialogs();
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: WithDialogs(dialogs));

        WaitForStartupTurn(run);
        StopAndAssertClean(run);

        Assert.Empty(dialogs.Messages);
    }

    [Fact]
    public void MainViewModel_GetsTheHeldInstanceScopeAsFolderOwnership()
    {
        var root = ShellRun.NewRoot("ownership");
        var jpeg = Jpeg(root);
        using var run = ShellRun.Start(root, [jpeg]);
        WaitForStartupTurn(run);
        Assert.True(WaitUntil(() => run.Main!.FirstImagePresented), run.Diagnostics);

        var (isScope, holds) = run.OnUi(() => run.Main!.ViewModel.FolderOwnership is InstanceScope scope
            ? (true, scope.Holds(Path.GetDirectoryName(jpeg)))
            : (false, false));

        Assert.True(isScope, "the view model has no instance ownership: folder switches would skip the single-instance check");
        Assert.True(holds);
        StopAndAssertClean(run);
    }

    [Fact]
    public void ChangingTheLoggingSetting_TogglesTheLogAtOnce()
    {
        var root = ShellRun.NewRoot("logtoggle");
        SettingsStore? store = null;
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => options with
        {
            JournalRecovery = services =>
            {
                store = services.GetRequiredService<SettingsStore>();
                return Task.FromResult<IReadOnlyList<JournalEntry>>([]);
            },
        });
        WaitForStartupTurn(run);

        // AppLog is the run's private log here; ShellRun restores the process-wide instance when the run ends.
        var states = run.OnUi(() =>
        {
            var before = PhotoReview.App.AppLog.Enabled;
            var settings = store!.Current;
            settings.LoggingEnabled = true;
            store.Save(settings);
            var on = PhotoReview.App.AppLog.Enabled;
            settings.LoggingEnabled = false;
            store.Save(settings);
            return (before, on, PhotoReview.App.AppLog.Enabled);
        });

        Assert.Equal((false, true, false), states);
        StopAndAssertClean(run);
    }

    // Main window ------------------------------------------------------------------------------

    [Fact]
    public unsafe void MainWindow_FeedsTheViewportSizeAndDecodeBoxFromItsClientArea()
    {
        var root = ShellRun.NewRoot("viewportsource");
        ViewportSizeSource? source = null;
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => options with
        {
            JournalRecovery = services =>
            {
                source = services.GetRequiredService<ViewportSizeSource>();
                return Task.FromResult<IReadOnlyList<JournalEntry>>([]);
            },
        });
        WaitForStartupTurn(run);
        Assert.True(WaitUntil(() => run.Main!.FirstImagePresented), run.Diagnostics);
        var main = run.Main!;

        var observed = run.OnUi(() =>
        {
            var boxBefore = source!.TargetDecodeBox;
            // A portrait window, unlike the landscape default, so the decode box must change.
            Assert.True(User32.SetWindowPos(main.Hwnd, 0, 0, 0, 420, 640,
                WindowMessages.SwpNoMove | WindowMessages.SwpNoZOrder | WindowMessages.SwpNoActivate));
            Rect client = default;
            Assert.True(User32.GetClientRect(main.Hwnd, &client));
            var dpi = main.Window.DpiScale;
            return (BoxBefore: boxBefore, Box: source.TargetDecodeBox, Size: source.Get(),
                Width: (client.Right - client.Left) / dpi, Height: (client.Bottom - client.Top) / dpi, Dpi: dpi);
        });

        Assert.Equal(observed.Width, observed.Size.Width, 3);
        Assert.Equal(observed.Height, observed.Size.Height, 3);
        Assert.Equal(AdaptivePreviewPolicy.CalculateTargetDecodeBox(observed.Width, observed.Height, observed.Dpi,
            ShellMainWindow.PreviewQualityMultiplier), observed.Box);
        Assert.NotEqual(observed.BoxBefore, observed.Box);
        StopAndAssertClean(run);
    }

    [Fact]
    public void ClosingTheMainWindow_DisposesThePreloadController()
    {
        var root = ShellRun.NewRoot("preloaddispose");
        var preload = new RecordingPreloadController();
        // Registered as an instance: the container never disposes it, so only the window can.
        using var run = ShellRun.Start(root, [Jpeg(root)], configure: options => options with
        {
            ServiceOverrides = services =>
            {
                options.ServiceOverrides?.Invoke(services);
                services.AddSingleton<IPreloadController>(preload);
            },
        });
        WaitForStartupTurn(run);
        Assert.True(WaitUntil(() => run.Main!.FirstImagePresented), run.Diagnostics);
        Assert.Same(preload, run.Main!.ViewModel.PreloadController);
        Assert.Equal(0, preload.Disposals);

        StopAndAssertClean(run);

        Assert.Equal(1, preload.Disposals);
    }

    private sealed class ThrowingHandler(uint message) : IWindowMessageHandler
    {
        private int _thrown;

        public int Thrown => Volatile.Read(ref _thrown);

        public bool TryHandle(in WindowMessage windowMessage, out nint result)
        {
            result = 0;
            if (windowMessage.Msg != message)
            {
                return false;
            }

            Interlocked.Increment(ref _thrown);
            throw new InvalidOperationException("injected UI loop fault");
        }
    }

    private sealed class RecordingPreloadController : IPreloadController, IDisposable
    {
        private int _disposals;

        public int Disposals => Volatile.Read(ref _disposals);

        public Task PreloadAroundAsync(int center) => Task.CompletedTask;

        public bool TryConsumePreloadedKey(ImageCacheKey key) => false;

        public void Cancel()
        {
        }

        public void RemovePreloadedKeysForPath(string normalizedPath)
        {
        }

        public void ClearPreloadedKeys()
        {
        }

        public void Dispose() => Interlocked.Increment(ref _disposals);
    }

    private sealed class RecordingTaskDialogs : ITaskDialogPort
    {
        public bool Throw { get; init; }

        public List<(nint Owner, string Title, string Message, TaskDialogKind Kind)> Calls { get; } = [];

        public int Show(nint owner, string title, string message, TaskDialogKind kind)
        {
            Calls.Add((owner, title, message, kind));
            return Throw ? throw new InvalidOperationException("the fallback dialog failed") : WindowMessages.IdOk;
        }
    }

    /// <summary>Read after the run exited (or after a UI round trip): the shell calls it on its UI thread only.</summary>
    private sealed class RecordingDialogs : IDialogService
    {
        public bool Confirm { get; init; }

        public bool ThrowOnError { get; init; }

        public List<(string Title, string Message)> Confirmations { get; } = [];

        public List<(string Title, string Message)> Messages { get; } = [];

        public List<(string Title, string Message)> Errors { get; } = [];

        public int RecoveryShown { get; private set; }

        public bool ShowConfirmation(string title, string message)
        {
            Confirmations.Add((title, message));
            return Confirm;
        }

        public void ShowMessage(string title, string message) => Messages.Add((title, message));

        public void ShowError(string title, string message)
        {
            Errors.Add((title, message));
            if (ThrowOnError)
            {
                throw new InvalidOperationException("the error dialog failed");
            }
        }

        public string? PickFolder(string? initialFolder = null) => null;

        public bool ShowBatchReview(IReadOnlyList<string> paths) => false;

        public void ShowRecovery() => RecoveryShown++;

        public void ShowDiagnostics()
        {
        }

        public bool ShowSettings() => false;

        public void ShowBenchmark(string? folder = null)
        {
        }

        public void ShowSkippedFiles(IReadOnlyList<SkippedEntry> entries)
        {
        }
    }
}
