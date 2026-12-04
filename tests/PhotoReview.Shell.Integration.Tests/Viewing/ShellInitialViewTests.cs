using System.Text.Json;
using PhotoReview.App.Input;
using PhotoReview.Core;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Core.Settings;
using PhotoReview.Shell.Integration.Tests.Input;
using PhotoReview.Shell.Integration.Tests.Startup;

namespace PhotoReview.Shell.Integration.Tests.Viewing;

/// <summary>
/// FITWIDTH-SCROLLBAR-PREDICT: the configured initial view through the real shell (ShellStartup, shared composition root,
/// <c>ImagePresenter</c> -> <c>Win32PresentationSink</c>): Fit width/Fit height get their scroll placement and scrollbar
/// correction on every image change, as the WPF app did; the other modes and keep-zoom are unchanged. Expectations are
/// computed from the client area the shell really got.
/// </summary>
[Collection("ShellStartup")]
[Trait("Category", "UI")]
[Trait("Category", "Integration")]
public sealed class ShellInitialViewTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);
    private const double Bar = 10; // overlay thickness of the shell's scrollbars (Auto policy takes it from the viewport)

    private static bool WaitUntil(Func<bool> condition) => SpinWait.SpinUntil(condition, Bound);

    private static ShellRun StartWith(string label, AppSettings settings, params (int Width, int Height)[] sizes)
    {
        var root = ShellRun.NewRoot(label);
        var files = sizes.Select((size, i) =>
            TestPng.WriteTo(Path.Combine(root, "photos", $"p{i}.png"), size.Width, size.Height)).ToArray();
        var paths = new AppPaths(root, Path.Combine(root, "data"), isolateConfig: true);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ConfigFile)!);
        File.WriteAllText(paths.ConfigFile, JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings));
        var run = ShellRun.Start(root, [files[0]]);
        Assert.True(run.WaitForMain(), "no main window: " + run.Diagnostics);
        WaitForImage(run, 0);
        return run;
    }

    /// <summary>Image <paramref name="index"/> is presented and drawn, and the UI queue (render-level passes included) has drained.</summary>
    private static void WaitForImage(ShellRun run, int index)
    {
        var main = run.Main!;
        Assert.True(WaitUntil(() => run.OnUi(() =>
                main.ViewModel.Presenter.CurrentPresentedPath?.EndsWith($"p{index}.png", StringComparison.OrdinalIgnoreCase) == true
                && main.ViewModel.CurrentImage is not null && main.FirstImagePresented && main.ViewModel.Catalog.Count > index)),
            $"image {index} was not presented: " + run.Diagnostics);
        Drain(run);
    }

    private static void Drain(ShellRun run)
    {
        var main = run.Main!;
        // Background priority runs after every queued render-level layout pass and zoom continuation.
        Assert.True(WaitUntil(() =>
        {
            main.Dispatcher.InvokeAsync(static () => { }, UiPriority.Background).GetAwaiter().GetResult();
            return run.OnUi(() => !main.Viewport.IsLayoutPosted);
        }), "the UI queue did not drain: " + run.Diagnostics);
    }

    private static void Navigate(ShellRun run, int toIndex, Func<Task> navigate)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Main!.Dispatcher.Post(async () =>
        {
            try
            {
                await navigate();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        Assert.True(done.Task.Wait(Bound), "navigation did not complete: " + run.Diagnostics);
        WaitForImage(run, toIndex);
    }

    private static void Next(ShellRun run, int toIndex) => Navigate(run, toIndex, () => run.Main!.ViewModel.NextAsync());

    private sealed record View(double ClientWidth, double ClientHeight, double ViewportWidth, double ViewportHeight, double ImageWidth,
        double ImageHeight, double Horizontal, double Vertical, bool HorizontalBar, bool VerticalBar, double Zoom, bool IsFit);

    private static View Read(ShellRun run) => run.OnUi(() =>
    {
        var main = run.Main!;
        var layout = main.Viewport.Layout;
        var client = main.Window.ClientSizeDip;
        return new View(client.Width, client.Height, layout.ViewportWidth, layout.ViewportHeight, main.Viewport.ImageActualWidth,
            main.Viewport.ImageActualHeight, main.Viewport.HorizontalOffset, main.Viewport.VerticalOffset, layout.HorizontalBarVisible,
            layout.VerticalBarVisible, main.ViewModel.Viewer.Zoom, main.ViewModel.Viewer.IsFit);
    });

    private static void Stop(ShellRun run)
    {
        run.RequestClose();
        Assert.True(run.WaitForExit(Bound), "the shell did not exit after WM_CLOSE: " + run.Diagnostics);
        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
    }

    /// <summary>A tall image in Fit width: fills the width beside the vertical bar, with image point (0.5, 1/3) centred.</summary>
    private static void AssertTallFitWidth(View view)
    {
        Assert.True(view.VerticalBar, view.ToString());
        Assert.False(view.HorizontalBar, view.ToString());
        Assert.Equal(view.ClientWidth - Bar, view.ImageWidth, 3);
        var expected = Math.Clamp((view.ImageHeight / 3) - (view.ViewportHeight / 2), 0, view.ImageHeight - view.ViewportHeight);
        Assert.True(expected > 0, "the fixture must be tall enough to scroll: " + view);
        AssertAnchoredAt(expected, view.Vertical, view);
    }

    /// <summary>
    /// The correction pass aims at the viewport centre it saw before re-fitting: when the first pass also showed the other bar,
    /// that centre sits half a bar before the final one (unchanged behaviour of the shared controller).
    /// </summary>
    private static void AssertAnchoredAt(double expected, double actual, View view) =>
        Assert.True(actual >= expected - 0.001 && actual <= expected + (Bar / 2) + 0.001, $"offset {actual}, expected about {expected}: {view}");

    private static AppSettings FitWidthSettings() => new()
    {
        InitialViewMode = InitialViewMode.FitWidth,
        FitWidthAnchor = FitWidthAnchor.TopThird,
    };

    [Fact]
    public void FitWidth_OnStartupAndNavigation_CorrectsForTheScrollbarAndPlacesTheAnchor()
    {
        using var run = StartWith("iv-fitwidth", FitWidthSettings(), (600, 2400), (2400, 600), (600, 2400));
        AssertTallFitWidth(Read(run)); // the launch image

        Next(run, 1); // wide after tall: the whole width, no bar left over from the previous image
        var wide = Read(run);
        Assert.False(wide.VerticalBar || wide.HorizontalBar, wide.ToString());
        Assert.Equal(wide.ClientWidth, wide.ImageWidth, 3);

        Next(run, 2);
        AssertTallFitWidth(Read(run));
        Stop(run);
    }

    [Fact]
    public void FitWidth_RapidNavigation_EndsWithTheViewOfTheFinalImage()
    {
        using var run = StartWith("iv-rapid", FitWidthSettings(), (2400, 600), (600, 2400), (2400, 600), (600, 2400));
        Navigate(run, 3, () =>
        {
            var vm = run.Main!.ViewModel;
            return Task.WhenAll(vm.NextAsync(), vm.NextAsync(), vm.NextAsync());
        });
        AssertTallFitWidth(Read(run));
        Stop(run);
    }

    [Fact]
    public void InitialView_FollowedByANewerZoomBeforeTheRenderPass_DoesNotComeBack()
    {
        using var run = StartWith("iv-superseded", FitWidthSettings(), (3000, 4000)); // overflows at 100 %, so a stale correction would act
        var main = run.Main!;
        run.OnUi(() =>
        {
            main.ViewModel.Presenter.Sink.ApplyInitialViewMode(); // as the presenter does
            _ = main.Input.ExecuteAsync(new ReviewCommand(ReviewCommandType.ZoomActualSize)); // newer, before the render pass
        });
        Drain(run);
        Assert.Equal(1.0, Read(run).Zoom, 6);
        Stop(run);
    }

    [Fact]
    public void FitHeight_OnNavigation_CorrectsForTheScrollbarAndCentres()
    {
        var settings = new AppSettings { InitialViewMode = InitialViewMode.FitHeight };
        using var run = StartWith("iv-fitheight", settings, (600, 2400), (4000, 400), (600, 2400));
        Next(run, 1);
        var wide = Read(run);
        Assert.True(wide.HorizontalBar, wide.ToString());
        Assert.False(wide.VerticalBar, wide.ToString());
        Assert.Equal(wide.ClientHeight - Bar, wide.ImageHeight, 3);
        AssertAnchoredAt((wide.ImageWidth - wide.ViewportWidth) / 2, wide.Horizontal, wide);

        Next(run, 2); // the previous image's horizontal bar must not shorten this one
        var tall = Read(run);
        Assert.False(tall.VerticalBar || tall.HorizontalBar, tall.ToString());
        Assert.Equal(tall.ClientHeight, tall.ImageHeight, 3);
        Stop(run);
    }

    [Fact]
    public void Fit_AfterAZoomedImage_FitsTheWholeClientAgain()
    {
        using var run = StartWith("iv-fit", new AppSettings { InitialViewMode = InitialViewMode.Fit }, (3000, 2000), (3000, 2000));
        var main = run.Main!;
        run.OnUi(() => main.ViewModel.Viewer.ZoomToActualSize());
        Drain(run);
        Assert.True(Read(run).VerticalBar);

        Next(run, 1);
        var view = Read(run);
        Assert.True(view.IsFit, view.ToString());
        Assert.False(view.VerticalBar || view.HorizontalBar, view.ToString());
        Assert.Equal(Math.Min(view.ClientWidth, view.ClientHeight * 1.5), view.ImageWidth, 3);
        Stop(run);
    }

    [Theory]
    [InlineData(InitialViewMode.Percent100, 1.0)]
    [InlineData(InitialViewMode.Percent200, 2.0)]
    [InlineData(InitialViewMode.ClickZoomLevel, 1.5)]
    public void FixedZoomModes_ZoomWithoutMovingTheScroll(InitialViewMode mode, double zoom)
    {
        var settings = new AppSettings { InitialViewMode = mode, ClickZoomPercent = 150 };
        using var run = StartWith("iv-fixed", settings, (3000, 2000), (3000, 2000));
        Next(run, 1);
        var view = Read(run);
        Assert.Equal(zoom, view.Zoom, 6);
        Assert.Equal(0, view.Horizontal, 6);
        Assert.Equal(0, view.Vertical, 6);
        Stop(run);
    }

    [Fact]
    public void KeepZoomAcrossImages_LeavesZoomAndScrollAlone()
    {
        var settings = FitWidthSettings();
        settings.KeepZoomAcrossImages = true;
        using var run = StartWith("iv-keep", settings, (3000, 2000), (3000, 2000));
        var main = run.Main!;
        run.OnUi(() => main.ViewModel.Viewer.ZoomToActualSize());
        Drain(run);
        run.OnUi(() => main.Viewport.ScrollTo(40, 60));
        Drain(run);

        Next(run, 1);
        var view = Read(run);
        Assert.Equal(1.0, view.Zoom, 6);
        Assert.Equal(40, view.Horizontal, 6);
        Assert.Equal(60, view.Vertical, 6);
        Stop(run);
    }
}
