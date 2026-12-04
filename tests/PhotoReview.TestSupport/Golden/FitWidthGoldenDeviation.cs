namespace PhotoReview.TestSupport.Golden;

/// <summary>
/// FITWIDTH-SCROLLBAR-PREDICT: the ONE checkpoint of the frozen G-INPUT golden (<c>input-scripts.v1.json</c>) that records a
/// bug. Script <see cref="ScriptName"/>, after step <see cref="AfterStep"/>: a 12000 x 1000 image follows one that showed the
/// vertical scrollbar, and the recorded Fit width is 1270 DIP in a 1280 viewport with no scrollbar. Both G-INPUT replays
/// expect the full width there instead; the golden file stays byte-for-byte unchanged. Both replays also require that the
/// exception was used exactly once, and it throws if the checkpoint no longer records the bug: remove it then.
/// </summary>
public static class FitWidthGoldenDeviation
{
    public const string ScriptName = "initial-view-FitWidth-on-next-images";

    public const int AfterStep = 2;

    public static bool Covers(string scriptName, GoldenCheckpoint recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return scriptName == ScriptName && recorded.AfterStep == AfterStep;
    }

    /// <summary>The checkpoint to compare the replay with: <paramref name="recorded"/> itself unless it is the covered one.</summary>
    public static GoldenCheckpoint Apply(string scriptName, GoldenCheckpoint recorded)
    {
        if (!Covers(scriptName, recorded)) return recorded;
        if (Math.Abs(recorded.ExtentWidth - 1270) > 0.001 || Math.Abs(recorded.ViewportWidth - 1280) > 0.001)
            throw new InvalidOperationException(
                $"{ScriptName} step {AfterStep} no longer records the 1270-in-1280 bug ({recorded}): delete FitWidthGoldenDeviation.");
        return recorded with { Zoom = 1280.0 / 12000, ExtentWidth = 1280, ExtentHeight = 1280.0 / 12 };
    }
}
