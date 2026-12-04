namespace PhotoReview.App.Viewport;

/// <summary>
/// What Fit width is decided from: the FULL client area of the image view (scrollbars not subtracted) and the space a
/// scrollbar takes from it (0 when scrollbars overlay the content or are hidden). Nothing here depends on the previous layout.
/// </summary>
internal readonly record struct FitWidthBox(double ClientWidth, double ClientHeight, double ScrollBarThickness);

/// <summary>The decided on-screen image width (DIP) and whether the image then needs the vertical scrollbar.</summary>
internal readonly record struct FitWidthPlan(double Width, bool VerticalBar);

/// <summary>
/// FITWIDTH-SCROLLBAR-PREDICT: decides up front whether Fit width ends with a vertical scrollbar, from the client size and the
/// image aspect ratio a = width / height. With client W x H and scrollbar thickness t:
/// <list type="number">
/// <item>W / a &lt;= H: width W, no bar.</item>
/// <item>(W - t) / a &gt; H: width W - t, beside the vertical bar.</item>
/// <item>Near threshold (W wide would overflow, but W - t wide would need no bar, so neither is consistent): width H x a, the
/// widest image that needs no bar. The image fills the height exactly and leaves less than t DIP free at the sides.</item>
/// </list>
/// The result is a pure function of its inputs, so applying it repeatedly cannot oscillate. A horizontal bar never follows from
/// the planned width (it is at most W); only a zoom clamped to <c>ViewerState.MinZoom</c> can overflow sideways, and then
/// the zoom does not depend on this plan. Sizes are DIP and a is a pixel ratio, so the monitor scale does not enter.
/// </summary>
internal static class FitWidthRule
{
    // Keeps the near-threshold height a hair under the client height, so rounding in width -> zoom -> height never
    // produces a height that reads as overflowing (and brings the bar back).
    private const double NearThresholdShrink = 1 - 1e-12;

    /// <summary>Null when the image size or the client area is unknown or degenerate.</summary>
    public static FitWidthPlan? Plan(in FitWidthBox box, int sourceWidth, int sourceHeight)
    {
        var width = box.ClientWidth;
        var height = box.ClientHeight;
        var besideBar = width - ViewportLayoutMath.SanitizeLength(box.ScrollBarThickness);
        if (sourceWidth <= 0 || sourceHeight <= 0 || !double.IsFinite(width) || !double.IsFinite(height) || height <= 1 || besideBar <= 1)
            return null;

        var aspect = (double)sourceWidth / sourceHeight;
        if (!ViewportLayoutMath.GreaterThan(width / aspect, height)) return new FitWidthPlan(width, VerticalBar: false);
        if (ViewportLayoutMath.GreaterThan(besideBar / aspect, height)) return new FitWidthPlan(besideBar, VerticalBar: true);
        return new FitWidthPlan(height * aspect * NearThresholdShrink, VerticalBar: false);
    }
}
