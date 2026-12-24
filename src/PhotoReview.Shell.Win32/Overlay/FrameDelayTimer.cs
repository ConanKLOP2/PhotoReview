using System.Diagnostics;
using PhotoReview.App.Input;

namespace PhotoReview.Shell.Win32.Overlay;

/// <summary>
/// Hẹn giờ một lần cho <see cref="FrameDelayTimer"/>: <see cref="Arm"/> đặt (hoặc đặt lại) một lần gọi lại sau
/// <paramref name="delay"/>, <see cref="Cancel"/> huỷ. Lần gọi lại có thể đến từ thread bất kỳ trong implement thô, nhưng
/// implement phải đưa nó về UI thread trước khi gọi callback đã đưa cho nó.
/// </summary>
internal interface IWakeTimer : IDisposable
{
    void Arm(TimeSpan delay);

    void Cancel();
}

/// <summary>
/// WP-23: hẹn giờ một lần (thay <c>DispatcherTimer</c> của auto-hide trong <c>MainWindow</c>). Hạn chót tính bằng Stopwatch
/// ticks tại lúc <see cref="Start"/>. Có <c>wakeTimerFactory</c> (production): chỉ một lần thức dậy đúng hạn chót, đồng hồ
/// khung KHÔNG bị đánh thức mỗi chu kỳ làm tươi suốt thời gian chờ (perf R4). Không có (test, dự phòng): đăng ký nghe đồng hồ
/// khung khi đang đếm và chạm hạn ở khung đầu tiên có <c>Timestamp</c> &gt;= hạn chót (độ phân giải = một khung). Gọi
/// <see cref="Start"/> khi đang chạy chỉ đặt lại hạn chót (không đăng ký/huỷ lại, không cấp phát). Test tiêm <c>timestamp</c>
/// và <c>ticksPerSecond</c>. UI thread.
/// </summary>
internal sealed class FrameDelayTimer : IDisposable
{
    private readonly IWakeTimer? _wake;
    private readonly IFrameClock _clock;
    private readonly Action _elapsed;
    private readonly Func<long> _timestamp;
    private readonly long _ticksPerSecond;
    private long _deadline;
    private bool _running;
    private bool _subscribed;
    private bool _disposed;

    public FrameDelayTimer(
        IFrameClock clock,
        Action elapsed,
        Func<long>? timestamp = null,
        long? ticksPerSecond = null,
        Func<Action, IWakeTimer>? wakeTimerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(elapsed);
        if (ticksPerSecond is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ticksPerSecond));
        }

        _clock = clock;
        _elapsed = elapsed;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
        _ticksPerSecond = ticksPerSecond ?? Stopwatch.Frequency;
        _wake = wakeTimerFactory?.Invoke(OnWake);
    }

    public bool IsRunning => _running;

    /// <summary>Đếm lại từ bây giờ (đang chạy thì đặt lại hạn chót).</summary>
    public void Start(TimeSpan delay)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long ticks = (long)Math.Ceiling(Math.Max(0, delay.TotalSeconds) * _ticksPerSecond);
        _deadline = _timestamp() + ticks;
        _running = true;
        if (_wake is not null)
        {
            _wake.Arm(TimeSpan.FromSeconds((double)ticks / _ticksPerSecond));
            return;
        }

        if (!_subscribed)
        {
            _subscribed = true;
            _clock.Frame += OnFrame;
        }

        _clock.RequestFrame();
    }

    public void Stop()
    {
        if (_running)
        {
            _running = false;
            _wake?.Cancel();
        }

        if (_subscribed)
        {
            _subscribed = false;
            _clock.Frame -= OnFrame;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _wake?.Dispose();
    }

    private void OnWake()
    {
        if (!_running || _disposed)
        {
            return; // huỷ/đã hết giờ: lần thức dậy đã đăng lên UI từ trước
        }

        var remaining = _deadline - _timestamp();
        if (remaining > 0)
        {
            // Thức sớm (làm tròn ms của timer) hoặc lần thức cũ sau khi đặt lại hạn chót: hẹn lại đúng phần còn lại.
            _wake!.Arm(TimeSpan.FromSeconds((double)remaining / _ticksPerSecond));
            return;
        }

        _running = false;
        _elapsed();
    }

    private void OnFrame(object? sender, FrameTickEventArgs e)
    {
        if (!_running || e.Tick.Timestamp < _deadline)
        {
            return;
        }

        Stop();
        _elapsed();
    }
}
