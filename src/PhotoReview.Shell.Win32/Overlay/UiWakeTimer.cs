namespace PhotoReview.Shell.Win32.Overlay;

/// <summary>
/// Production <see cref="IWakeTimer"/>: one <see cref="System.Threading.Timer"/> created once and re-armed with
/// <see cref="Timer.Change(long, long)"/> (no allocation per arm, no per-frame wake-ups of the frame clock), whose expiry is
/// posted to the UI thread through <c>post</c>. A post that was already queued when <see cref="Cancel"/>/<see cref="Arm"/> ran
/// is harmless: <see cref="FrameDelayTimer"/> re-checks its own deadline on the UI thread.
/// </summary>
internal sealed class UiWakeTimer : IWakeTimer
{
    private readonly Timer _timer;
    private volatile bool _disposed;

    public UiWakeTimer(Action onUi, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(onUi);
        ArgumentNullException.ThrowIfNull(post);
        _timer = new Timer(
            _ =>
            {
                if (!_disposed)
                {
                    post(onUi);
                }
            },
            null,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    public void Arm(TimeSpan delay)
    {
        if (_disposed)
        {
            return;
        }

        var ms = Math.Clamp((long)Math.Ceiling(delay.TotalMilliseconds), 1, uint.MaxValue - 2L);
        _timer.Change(ms, Timeout.Infinite);
    }

    public void Cancel()
    {
        if (!_disposed)
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
