namespace PhotoReview.App.Viewport;

/// <summary>The decided on-screen image height (DIP) and whether the image then needs the horizontal scrollbar.</summary>
internal readonly record struct FitHeightPlan(double Height, bool HorizontalBar);

/// <summary>
/// FITHEIGHT-SCROLLBAR-PREDICT: the mirror of <see cref="FitWidthRule"/>. Decides up front whether Fit height ends with a
/// horizontal scrollbar, from the full client size and the image aspect ratio a = width / height. With client W x H and
/// scrollbar thickness t (the image is h * a wide when h high):
/// <list type="number">
/// <item>H * a &lt;= W: height H, no bar.</item>
/// <item>(H - t) * a &gt; W: height H - t, above the horizontal bar.</item>
/// <item>Near threshold (H high would overflow sideways, but H - t high would need no bar, so neither is consistent): width
/// W, i.e. height W / a, the tallest image that needs no bar. It fills the width exactly and leaves less than t DIP free
/// below.</item>
/// </list>
/// The result is a pure function of its inputs, so applying it repeatedly cannot oscillate. A vertical bar never follows
/// from the planned height (it is at most H); only a zoom clamped to <c>ViewerState.MinZoom</c> can overflow, and then the
/// zoom does not depend on this plan. Sizes are DIP and a is a pixel ratio, so the monitor scale does not enter.
/// </summary>
internal static class FitHeightRule
{
    // Keeps the near-threshold width a hair under the client width, so rounding in height -> zoom -> width never
    // produces a width that reads as overflowing (and brings the bar back).
    private const double NearThresholdShrink = 1 - 1e-12;

    /// <summary>Null when the image size or the client area is unknown or degenerate.</summary>
    public static FitHeightPlan? Plan(in FitWidthBox box, int sourceWidth, int sourceHeight)
    {
        var width = box.ClientWidth;
        var height = box.ClientHeight;
        var aboveBar = height - ViewportLayoutMath.SanitizeLength(box.ScrollBarThickness);
        if (sourceWidth <= 0 || sourceHeight <= 0 || !double.IsFinite(width) || !double.IsFinite(height) || width <= 1 || aboveBar <= 1)
            return null;

        var aspect = (double)sourceWidth / sourceHeight;
        if (!ViewportLayoutMath.GreaterThan(height * aspect, width)) return new FitHeightPlan(height, HorizontalBar: false);
        if (ViewportLayoutMath.GreaterThan(aboveBar * aspect, width)) return new FitHeightPlan(aboveBar, HorizontalBar: true);
        return new FitHeightPlan(width / aspect * NearThresholdShrink, HorizontalBar: false);
    }
}
