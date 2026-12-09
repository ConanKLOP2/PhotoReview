using PhotoReview.App.Input;
using PhotoReview.Shell.Win32.Viewing;

namespace PhotoReview.Shell.Win32.Input;

/// <summary>What <see cref="CompareKeyboardNavigator.Handle"/> decided for one key press.</summary>
/// <param name="Handled">The key was consumed (the window must not route it further).</param>
/// <param name="Select">The pane the host must select (Enter/Space on the focused pane); null when nothing is selected.</param>
/// <param name="FocusChanged">The focused pane changed (the host repaints the focus mark).</param>
internal readonly record struct CompareKeyResult(bool Handled, CompareSide? Select, bool FocusChanged)
{
    internal static CompareKeyResult Ignored => default;
}

/// <summary>
/// Keyboard focus of the two compare panes (the WPF app made both <c>Border</c>s tab stops: Tab/Shift+Tab move between them and
/// Enter/Space select the focused one; the Win32 shell had click only). Pure state, no window: Tab/Shift+Tab walk the
/// available panes and wrap around; Enter/Space select the focused pane. With compare hidden or no pane available it does
/// nothing and drops the focus; with one pane available Tab keeps the focus on that pane. Enter/Space are only taken when a
/// pane has focus, so the user's Skip / Move shortcuts keep working until the user tabs into a pane (the same rule as a
/// focused button in WPF).
/// </summary>
internal sealed class CompareKeyboardNavigator
{
    /// <summary>The pane that has keyboard focus, or null when none has.</summary>
    public CompareSide? Focused { get; private set; }

    /// <summary>
    /// True when a plain Enter/Space would select a pane (no modifier, compare visible, a pane focused and still available);
    /// Ctrl/Shift+Enter or Space stay the user's shortcuts (WPF acted on plain Enter/Space only).
    /// </summary>
    public bool OwnsActivationKeys(KeyModifiers modifiers, bool isVisible, bool hasLeft, bool hasRight) =>
        modifiers == KeyModifiers.None && Focused is { } side && isVisible && IsAvailable(side, hasLeft, hasRight);

    /// <summary>Drops a focus that no longer fits the visible panes; true when the focus mark changed (the host repaints).</summary>
    public bool Revalidate(bool isVisible, bool hasLeft, bool hasRight)
    {
        if (!isVisible || (!hasLeft && !hasRight))
        {
            return Reset();
        }

        if (Focused is { } focused && !IsAvailable(focused, hasLeft, hasRight))
        {
            Focused = null;
            return true;
        }

        return false;
    }

    /// <summary>Drops the focus (compare closed, folder changed); true when it was set.</summary>
    public bool Reset()
    {
        var had = Focused is not null;
        Focused = null;
        return had;
    }

    /// <summary>
    /// Tab / Shift+Tab (no other modifier) move the focus; plain Enter/Space select the focused pane. Every other key is ignored.
    /// </summary>
    public CompareKeyResult Handle(KeyId key, KeyModifiers modifiers, bool isVisible, bool hasLeft, bool hasRight)
    {
        if (!isVisible || (!hasLeft && !hasRight))
        {
            return new CompareKeyResult(false, null, Reset());
        }

        var dropped = Revalidate(isVisible, hasLeft, hasRight); // the focused pane may have lost its image

        switch (key)
        {
            case KeyId.Tab when modifiers is KeyModifiers.None or KeyModifiers.Shift:
                var backwards = modifiers == KeyModifiers.Shift;
                var next = Next(backwards, hasLeft, hasRight);
                var changed = next != Focused;
                Focused = next;
                return new CompareKeyResult(true, null, changed);
            case KeyId.Enter or KeyId.Space when modifiers == KeyModifiers.None && Focused is { } side:
                return new CompareKeyResult(true, side, false);
            default:
                return new CompareKeyResult(false, null, dropped);
        }
    }

    private CompareSide Next(bool backwards, bool hasLeft, bool hasRight)
    {
        if (!hasLeft)
        {
            return CompareSide.Right;
        }

        if (!hasRight)
        {
            return CompareSide.Left;
        }

        return Focused switch
        {
            null => backwards ? CompareSide.Right : CompareSide.Left,
            CompareSide.Left => CompareSide.Right,
            _ => CompareSide.Left,
        };
    }

    private static bool IsAvailable(CompareSide side, bool hasLeft, bool hasRight) => side == CompareSide.Left ? hasLeft : hasRight;
}
