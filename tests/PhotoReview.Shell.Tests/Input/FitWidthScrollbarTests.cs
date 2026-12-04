using PhotoReview.App.Input;
using PhotoReview.Core.Model;
using PhotoReview.Core.Settings;
using PhotoReview.Shell.Win32.Hosting;

namespace PhotoReview.Shell.Tests.Input;

/// <summary>
/// FITWIDTH-SCROLLBAR-PREDICT: Fit width through the real <c>ShellInput</c> + <c>ViewportController</c> on a 1000 x 600 client
/// with 10 DIP scrollbars. The fitted width follows from the full client size and the image aspect ratio only, whatever the
/// previous layout showed: no scrollbar needed -> full width; clearly taller -> width beside the vertical bar; in between
/// (full width would overflow, width beside the bar would not) -> the widest width that needs no bar.
/// </summary>
public sealed class FitWidthScrollbarTests
{
    private const int TallWidth = 1000;
    private const int TallHeight = 3000;

    private static InputRig Rig(int width, int height, double dpi = 1.0, Action<AppSettings>? configure = null) =>
        new(1000, 600, width, height, s =>
        {
            s.InitialViewMode = InitialViewMode.FitWidth;
            configure?.Invoke(s);
        }, dpi);

    private static void FitWidth(InputRig rig) => rig.Pump(rig.Input.Pointer.FitWidthAsync(rig.Settings.FitWidthAnchor));

    private static void InitialView(InputRig rig) => rig.Pump(rig.Input.ApplyInitialViewAsync());

    private static List<double> RecordZooms(InputRig rig)
    {
        var zooms = new List<double>();
        rig.Viewer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(rig.Viewer.Zoom)) zooms.Add(rig.Viewer.Zoom);
        };
        return zooms;
    }

    private static void AssertLayout(InputRig rig, double imageWidth, double dpi, int sourceWidth, bool verticalBar)
    {
        var layout = rig.Viewport.Layout;
        Assert.Equal(imageWidth, rig.Viewport.ImageActualWidth, 6);
        Assert.Equal(imageWidth * dpi / sourceWidth, rig.Viewer.Zoom, 9);
        Assert.Equal(verticalBar, layout.VerticalBarVisible);
        Assert.False(layout.HorizontalBarVisible);
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.0, false)]
    [InlineData(1.5, true)]
    [InlineData(2.0, false)]
    public void LandscapeAfterTall_FillsTheFullClientWidth(double dpi, bool byInitialView)
    {
        using var rig = Rig(TallWidth, TallHeight, dpi);
        InitialView(rig);
        AssertLayout(rig, 990, dpi, TallWidth, verticalBar: true);

        rig.LoadImage(3000, 1000);
        var zooms = RecordZooms(rig);
        if (byInitialView) InitialView(rig);
        else FitWidth(rig);

        AssertLayout(rig, 1000, dpi, 3000, verticalBar: false);
        Assert.Equal(1000 * dpi / 3000, Assert.Single(zooms), 9); // right at once: no 990 wide frame first
    }

    [Theory]
    [InlineData(1.0, true, true)]
    [InlineData(1.0, true, false)]
    [InlineData(1.0, false, true)]
    [InlineData(1.0, false, false)]
    [InlineData(1.25, true, false)]
    [InlineData(2.0, false, true)]
    public void NearThreshold_UsesTheWidestWidthThatNeedsNoBar_AndStaysThere(double dpi, bool afterTall, bool byInitialView)
    {
        // 1000 wide would be 601.7 high (> 600); 990 wide would be 595.7 high (no bar). Convention: 600 high, 997.2 wide.
        var expected = 600.0 * 3000 / 1805;
        using var rig = Rig(afterTall ? TallWidth : 3000, afterTall ? TallHeight : 1805, dpi);
        if (afterTall)
        {
            InitialView(rig);
            rig.LoadImage(3000, 1805);
        }

        if (byInitialView) InitialView(rig);
        else FitWidth(rig);
        AssertLayout(rig, expected, dpi, 3000, verticalBar: false);

        var zooms = RecordZooms(rig);
        FitWidth(rig);
        FitWidth(rig);

        AssertLayout(rig, expected, dpi, 3000, verticalBar: false);
        Assert.Empty(zooms); // pressing the key again never passes through the 1000 or 990 wide fit
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void Tall_FromTheLayoutOfASmallerWindow_FillsTheWidthBesideTheBar(double dpi)
    {
        using var rig = Rig(TallWidth, TallHeight, dpi);
        rig.Window.ClientSizeDip = new SizeD(800, 600);
        rig.Viewport.UpdateLayout();
        FitWidth(rig);
        AssertLayout(rig, 790, dpi, TallWidth, verticalBar: true);

        rig.Window.ClientSizeDip = new SizeD(1000, 600); // the layout of the 800 wide window is still current
        FitWidth(rig);

        AssertLayout(rig, 990, dpi, TallWidth, verticalBar: true);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void Tall_FromFitAndAgain_FillsTheWidthBesideTheBar(double dpi)
    {
        using var rig = Rig(TallWidth, TallHeight, dpi);
        rig.Fit();
        FitWidth(rig);
        AssertLayout(rig, 990, dpi, TallWidth, verticalBar: true);
        FitWidth(rig);
        AssertLayout(rig, 990, dpi, TallWidth, verticalBar: true);
    }

    [Theory]
    [InlineData(3010, 1812)] // still near the threshold
    [InlineData(2990, 1798)]
    public void NearThreshold_ASameImageSizeSwap_StillShowsNoBar(int width, int height)
    {
        using var rig = Rig(3000, 1805);
        FitWidth(rig);

        rig.Viewer.SwapSourceSize(width, height);
        rig.Drain();

        AssertLayout(rig, 600.0 * width / height, 1.0, width, verticalBar: false);
    }

    [Fact]
    public void SizeSwapAfterAResize_RefitsAgainstTheNewClient()
    {
        using var rig = Rig(TallWidth, TallHeight);
        FitWidth(rig);
        rig.Window.Resize(800, 600);
        rig.Drain();

        rig.Viewer.SwapSourceSize(TallWidth + 20, TallHeight + 60);
        rig.Drain();

        AssertLayout(rig, 790, 1.0, TallWidth + 20, verticalBar: true);
    }

    [Fact]
    public void KeepZoomAcrossImages_InitialFitWidthChangesNothing()
    {
        using var rig = Rig(3000, 1000, configure: s => s.KeepZoomAcrossImages = true);
        InitialView(rig);
        Assert.True(rig.Viewer.IsFit);
    }

    [Fact]
    public void AnImageShownInFitWhileTheRenderPassIsPending_IsNotRefittedToWidth()
    {
        using var rig = Rig(TallWidth, TallHeight);
        var pending = rig.Input.Pointer.FitWidthAsync(rig.Settings.FitWidthAnchor);
        rig.Viewer.SetSourceSize(3000, 1000, newImage: true);
        rig.Viewer.ResetFit(1000, 600);

        rig.Pump(pending);

        Assert.True(rig.Viewer.IsFit);
    }
}
