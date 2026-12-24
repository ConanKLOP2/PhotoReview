namespace PhotoReview.Shell.Win32.Overlay;

/// <summary>
/// Decides which <c>WM_MOUSEMOVE</c> messages must be relayed to the native tooltip control (<c>TTM_RELAYEVENT</c> is a
/// synchronous cross-window <c>SendMessage</c>). The control only cares about a move when the pointer is over a tool, or when
/// it has just left one (to hide the tip and reset its timers); a pointer wandering over the photo, far from every tool, needs
/// no relay at all (perf R5). Rectangles are in client pixels, right/bottom exclusive, as registered with the control. UI thread.
/// </summary>
internal sealed class TooltipRelayGate
{
    private readonly List<(int Left, int Top, int Right, int Bottom)> _tools = [];
    private bool _inside;

    /// <summary>Number of registered tool rectangles.</summary>
    internal int Count => _tools.Count;

    /// <summary>Replaces the rectangles. The control restarts from a clean state, so the next move is relayed once to settle it.</summary>
    internal void Set(IEnumerable<(int Left, int Top, int Right, int Bottom)> tools)
    {
        _tools.Clear();
        _tools.AddRange(tools);
        _inside = _tools.Count > 0;
    }

    /// <summary>True when a mouse move at (<paramref name="x"/>, <paramref name="y"/>) must be relayed.</summary>
    internal bool ShouldRelayMove(int x, int y)
    {
        var inside = false;
        foreach (var (left, top, right, bottom) in _tools)
        {
            if (x >= left && x < right && y >= top && y < bottom)
            {
                inside = true;
                break;
            }
        }

        if (!inside && !_inside)
        {
            return false;
        }

        _inside = inside; // the first move after leaving is still relayed, so the tip hides
        return true;
    }
}
