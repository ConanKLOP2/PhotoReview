using PhotoReview.App.Input;
using PhotoReview.Core.Model;
using PhotoReview.Core.Settings;
using PhotoReview.Shell.Win32.Hosting;

namespace PhotoReview.Shell.Tests.Input;

/// <summary>
/// FITHEIGHT-SCROLLBAR-PREDICT: Fit height through the real <c>ShellInput</c> + <c>ViewportController</c> on a 1000 x 600 client
/// with 10 DIP scrollbars. The fitted height follows from the full client size and the image aspect ratio only, whatever the
/// previous layout showed: no horizontal bar needed -> full height; clearly wider -> height beside the horizontal bar; in
/// between (full height would overflow sideways, height beside the bar would not) -> the widest image that needs no bar.
/// </summary>
public sealed class FitHeightScrollbarTests
{
    private const int WideWidth = 3000;
    private const int WideHeight = 1000;

    // 1000 x 600 client: full height 600 would be 1005.6 wide (> 1000); 590 high would be 988.8 wide (no bar).
    private const int NearWidth = 3000;
    private const int NearHeight = 1790;

    private static InputRig Rig(int width, int height, double dpi = 1.0) =>
        new(1000, 600, width, height, s => s.InitialViewMode = InitialViewMode.FitHeight, dpi);

    private static void FitHeight(InputRig rig) => rig.Pump(rig.Input.Pointer.FitHeightAsync());

    private static void InitialView(InputRig rig) => rig.Pump(rig.Input.ApplyInitialViewAsync());

    private static void AssertLayout(InputRig rig, double imageHeight, double dpi, int sourceHeight, bool horizontalBar)
    {
        var layout = rig.Viewport.Layout;
        Assert.Equal(imageHeight, rig.Viewport.ImageActualHeight, 6);
        Assert.Equal(imageHeight * dpi / sourceHeight, rig.Viewer.Zoom, 9);
        Assert.Equal(horizontalBar, layout.HorizontalBarVisible);
        Assert.False(layout.VerticalBarVisible);
    }

    private static List<double> RecordZooms(InputRig rig)
    {
        var zooms = new List<double>();
        rig.Viewer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(rig.Viewer.Zoom)) zooms.Add(rig.Viewer.Zoom);
        };
        return zooms;
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.0, false)]
    [InlineData(1.5, true)]
    [InlineData(2.0, false)]
    public void NearThreshold_AfterAWideImageWithABar_UsesTheWidestImageThatNeedsNoBar(double dpi, bool byInitialView)
    {
        var expected = 1000.0 * NearHeight / NearWidth;
        using var rig = Rig(WideWidth, WideHeight, dpi);
        InitialView(rig);
        AssertLayout(rig, 590, dpi, WideHeight, horizontalBar: true);

        rig.LoadImage(NearWidth, NearHeight);
        if (byInitialView) InitialView(rig);
        else FitHeight(rig);

        AssertLayout(rig, expected, dpi, NearHeight, horizontalBar: false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NearThreshold_FromFit_StaysPutWhenPressedAgain(bool byInitialView)
    {
        var expected = 1000.0 * NearHeight / NearWidth;
        using var rig = Rig(NearWidth, NearHeight);
        if (byInitialView) InitialView(rig);
        else FitHeight(rig);
        AssertLayout(rig, expected, 1.0, NearHeight, horizontalBar: false);

        var zooms = RecordZooms(rig);
        FitHeight(rig);
        FitHeight(rig);

        AssertLayout(rig, expected, 1.0, NearHeight, horizontalBar: false);
        Assert.Empty(zooms); // never passes through the 600 or 590 high fit
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.0, false)]
    [InlineData(2.0, false)]
    public void ClearlyWider_FillsTheHeightBesideTheBar(double dpi, bool byInitialView)
    {
        using var rig = Rig(WideWidth, WideHeight, dpi);
        if (byInitialView) InitialView(rig);
        else FitHeight(rig);
        AssertLayout(rig, 590, dpi, WideHeight, horizontalBar: true);
        FitHeight(rig);
        AssertLayout(rig, 590, dpi, WideHeight, horizontalBar: true);
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.0, false)]
    [InlineData(1.5, false)]
    public void NarrowerImage_AfterAWideImageWithABar_FillsTheFullClientHeight(double dpi, bool byInitialView)
    {
        using var rig = Rig(WideWidth, WideHeight, dpi);
        InitialView(rig);

        rig.LoadImage(1000, 1000);
        var zooms = RecordZooms(rig);
        if (byInitialView) InitialView(rig);
        else FitHeight(rig);

        AssertLayout(rig, 600, dpi, 1000, horizontalBar: false);
        Assert.Equal(600 * dpi / 1000, Assert.Single(zooms), 9); // right at once: no 590 high frame first
    }

    [Fact]
    public void NearThreshold_ASameImageSizeSwap_StillShowsNoBar()
    {
        using var rig = Rig(NearWidth, NearHeight);
        FitHeight(rig);

        rig.Viewer.SwapSourceSize(3010, 1796);
        rig.Drain();

        Assert.False(rig.Viewport.Layout.HorizontalBarVisible);
        Assert.Equal(1000.0 * 1796 / 3010, rig.Viewport.ImageActualHeight, 6);
    }
}
