using System.Diagnostics;
using PhotoReview.App.Input;
using PhotoReview.Core.Abstractions;
using PhotoReview.Shell.Win32.Hosting;

namespace PhotoReview.Shell.Tests.Hosting;

/// <summary>
/// WP-14 (C-05): trạng thái armed, tối đa một tick mỗi khung, dừng khi không subscriber - với đồng hồ giả (không thời gian
/// thật). Handle của timer là thật nhưng không ai chờ trên nó ở đây.
/// </summary>
[Trait("Category", "HotPath")]
public sealed class FrameClockTests
{
    private static readonly long Period = Stopwatch.Frequency / 60;

    [Fact]
    public void TimerClock_WithoutSubscriberOrRequest_IsNotArmedAndNeverTicks()
    {
        var time = new FakeTime(10_000);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);

        Assert.False(clock.IsArmed);
        Assert.Null(clock.ScheduledFrame);
        Assert.False(clock.OnSignaled());
        Assert.False(clock.OnDeadline());
        Assert.Equal(0, clock.TickCount);
        Assert.Equal(long.MaxValue, clock.TicksUntilDeadline);
    }

    [Fact]
    public void TimerClock_Subscribed_TicksAtMostOncePerFrame()
    {
        var time = new FakeTime(10_000);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);
        var ticks = new List<FrameTick>();
        clock.Frame += (_, e) => ticks.Add(e.Tick);

        Assert.True(clock.IsArmed);
        Assert.Equal(10_000, clock.ScheduledFrame); // khung đầu: ngay

        Assert.True(clock.OnSignaled());
        Assert.Equal(10_000 + Period, clock.ScheduledFrame);
        Assert.False(clock.OnSignaled());           // cùng khung: không tick lần hai
        time.Now += Period / 2;
        Assert.False(clock.OnSignaled());           // nửa khung: chưa
        time.Now = 10_000 + Period;
        Assert.True(clock.OnSignaled());
        Assert.False(clock.OnDeadline());           // timer không có hạn chót riêng

        Assert.Equal([10_000, 10_000 + Period], ticks.Select(t => t.Timestamp));
        Assert.Equal(2, clock.TickCount);
    }

    [Fact]
    public void TimerClock_SignalWithinEarlyTolerance_TicksWithTheScheduledFrameTime()
    {
        var time = new FakeTime(0);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period * 1_000_000);
        var ticks = new List<long>();
        clock.Frame += (_, e) => ticks.Add(e.Tick.Timestamp);
        Assert.True(clock.OnSignaled());
        var due = clock.ScheduledFrame!.Value;

        time.Now = due - TimerFrameClock.EarlyTolerance - 1;
        Assert.False(clock.OnSignaled());
        Assert.Equal(due, clock.ScheduledFrame);    // vẫn hẹn đúng khung đó
        time.Now = due - TimerFrameClock.EarlyTolerance;
        Assert.True(clock.OnSignaled());

        Assert.Equal([0, due], ticks);
    }

    [Fact]
    public void TimerClock_LateSignal_SkipsMissedFramesInsteadOfBursting()
    {
        var time = new FakeTime(0);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);
        var ticks = new List<long>();
        clock.Frame += (_, e) => ticks.Add(e.Tick.Timestamp);
        Assert.True(clock.OnSignaled());

        time.Now = (3 * Period) + (Period / 2);     // UI bận 3,5 khung
        Assert.True(clock.OnSignaled());
        Assert.False(clock.OnSignaled());

        Assert.Equal(time.Now, ticks[^1]);          // neo lại vào hiện tại
        Assert.Equal(time.Now + Period, clock.ScheduledFrame);
    }

    [Fact]
    public void TimerClock_Unsubscribed_DisarmsAndIgnoresAStaleSignal()
    {
        var time = new FakeTime(5);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);
        var count = 0;
        EventHandler<FrameTickEventArgs> handler = (_, _) => count++;
        clock.Frame += handler;
        Assert.True(clock.OnSignaled());

        clock.Frame -= handler;
        time.Now += Period;

        Assert.False(clock.IsArmed);
        Assert.Null(clock.ScheduledFrame);
        Assert.False(clock.OnSignaled());
        Assert.Equal(1, count);
    }

    [Fact]
    public void RequestFrame_WithoutSubscriber_TicksOnceThenDisarms()
    {
        var time = new FakeTime(1_000);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);

        clock.RequestFrame();
        clock.RequestFrame();                       // gộp
        Assert.True(clock.IsArmed);
        Assert.True(clock.OnSignaled());

        Assert.False(clock.IsArmed);
        time.Now += Period;
        Assert.False(clock.OnSignaled());
        Assert.Equal(1, clock.TickCount);
    }

    [Fact]
    public void RequestFrame_FromInsideAHandler_KeepsTheClockArmedForOneMoreFrame()
    {
        var time = new FakeTime(1_000);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);
        var count = 0;
        EventHandler<FrameTickEventArgs>? handler = null;
        handler = (_, _) =>
        {
            count++;
            clock.Frame -= handler;
            if (count == 1)
            {
                clock.RequestFrame();
            }
        };
        clock.Frame += handler;

        Assert.True(clock.OnSignaled());
        Assert.True(clock.IsArmed);
        time.Now += Period;
        Assert.True(clock.OnSignaled());
        Assert.False(clock.IsArmed);
        Assert.Equal(1, count);                     // khung thứ hai không còn subscriber
        Assert.Equal(2, clock.TickCount);
    }

    [Fact]
    public void Frame_ReportsRenderingTimeSinceTheClockStartedAndTheDisplayTiming()
    {
        var time = new FakeTime(1_000);
        var timing = new DisplayTiming(LastVBlank: 900, RefreshPeriod: Period);
        using var clock = new TimerFrameClock(new FixedDisplayClock(timing), 0, time.Read, fixedPeriod: null);
        var ticks = new List<FrameTick>();
        clock.Frame += (_, e) => ticks.Add(e.Tick);

        Assert.True(clock.OnSignaled());
        Assert.Null(ticks[0].Timing);               // an isolated first frame does not ask the display clock (perf R1)
        time.Now = clock.ScheduledFrame!.Value;
        Assert.True(clock.OnSignaled());

        Assert.Equal(2, ticks.Count);
        Assert.Equal(timing, ticks[1].Timing);      // from the second consecutive frame on, the timing is the one Schedule fetched
        Assert.Equal((ticks[1].Timestamp - 1_000) * 1000.0 / Stopwatch.Frequency, ticks[1].RenderingTimeMs, 9);
    }

    [Fact]
    public void TimerClock_IsolatedFrame_NeverAsksTheDisplayClock_AndABurstAsksOncePerFrame()
    {
        var refresh = Stopwatch.Frequency / 100;
        var time = new FakeTime(50_000_000);
        var display = new CountingDisplayClock(new DisplayTiming(LastVBlank: 50_000_000 - (refresh / 3), RefreshPeriod: refresh));
        using var clock = new TimerFrameClock(display, 0, time.Read, fixedPeriod: null);

        for (var i = 0; i < 5; i++)
        {
            clock.RequestFrame();
            Assert.True(clock.OnSignaled());       // one lone frame each, separated by idle gaps
            time.Now += refresh * 5;
        }

        Assert.Equal(0, display.Calls);

        EventHandler<FrameTickEventArgs> handler = (_, _) => { };
        clock.Frame += handler;
        Assert.Equal(0, display.Calls);            // arming for an isolated first frame asks nothing
        Assert.True(clock.OnSignaled());           // the first frame is drawn; scheduling the SECOND one asks once
        Assert.Equal(1, display.Calls);
        time.Now = clock.ScheduledFrame!.Value;
        Assert.True(clock.OnSignaled());           // one GetTiming per frame (Schedule), not two (Schedule + FrameTick)
        Assert.Equal(2, display.Calls);
        clock.Frame -= handler;
    }

    [Fact]
    public void TimerClock_WithDisplayTimingAndNoFixedPeriod_AnchorsFramesToTheVBlankGrid()
    {
        var refresh = Stopwatch.Frequency / 100;    // 100 Hz
        var time = new FakeTime(50_000_000);
        var timing = new DisplayTiming(LastVBlank: 50_000_000 - (refresh / 3), RefreshPeriod: refresh);
        using var clock = new TimerFrameClock(new FixedDisplayClock(timing), 0, time.Read, fixedPeriod: null);
        clock.Frame += (_, _) => { };

        // Khung đầu sau khi rỗi: ngay (không chờ lưới); từ khung thứ hai (hoạt ảnh liên tục) neo điểm lưới vblank.
        Assert.Equal(time.Now, clock.ScheduledFrame!.Value);

        Assert.True(clock.OnSignaled());
        Assert.Equal(refresh, clock.Period);        // the period is learned once a frame follows the first one
        var second = clock.ScheduledFrame!.Value;
        Assert.Equal(timing.LastVBlank + refresh, second); // điểm lưới đầu >= (khung trước + nửa chu kỳ)

        time.Now = second;
        Assert.True(clock.OnSignaled());
        Assert.Equal(second + refresh, clock.ScheduledFrame);
    }

    [Fact]
    public void TimerClock_WithDisplayTiming_FrameAfterAnIdleGapIsImmediateAgain_ButABurstStaysOnTheGrid()
    {
        var refresh = Stopwatch.Frequency / 100;
        var time = new FakeTime(50_000_000);
        var timing = new DisplayTiming(LastVBlank: 50_000_000 - (refresh / 3), RefreshPeriod: refresh);
        using var clock = new TimerFrameClock(new FixedDisplayClock(timing), 0, time.Read, fixedPeriod: null);
        EventHandler<FrameTickEventArgs> handler = (_, _) => { };
        clock.Frame += handler;
        Assert.True(clock.OnSignaled());
        clock.Frame -= handler;

        // Yêu cầu kế trong cùng chu kỳ (chưa rỗi): vẫn chờ điểm lưới, không vẽ dồn.
        time.Now += refresh / 10;
        clock.Frame += handler;
        Assert.True(clock.ScheduledFrame!.Value > time.Now);
        clock.Frame -= handler;

        // Rỗi >= một chu kỳ kể từ khung cuối: vẽ ngay tại thời điểm yêu cầu.
        time.Now += refresh * 3;
        clock.Frame += handler;
        Assert.Equal(time.Now, clock.ScheduledFrame);
    }

    [Fact]
    public void FrameClock_UsedOffItsUiThread_Throws()
    {
        using var clock = new TimerFrameClock(null, 0, new FakeTime(1_000).Read, Period);
        Exception? error = null;
        Exception? request = null;

        // Thread riêng (không phải thread pool): bảo đảm khác thread đã tạo đồng hồ.
        var other = new Thread(() =>
        {
            error = Record.Exception(() => clock.Frame += (_, _) => { });
            request = Record.Exception(clock.RequestFrame);
        });
        other.Start();
        Assert.True(other.Join(TimeSpan.FromSeconds(30)));

        Assert.IsType<InvalidOperationException>(error);
        Assert.IsType<InvalidOperationException>(request);
        Assert.False(clock.IsArmed);
    }

    [Fact]
    public void FrameClock_Disposed_DisarmsAndDropsSubscribers()
    {
        var time = new FakeTime(1_000);
        var clock = new TimerFrameClock(null, 0, time.Read, Period);
        clock.Frame += (_, _) => { };

        clock.Dispose();
        clock.Dispose();

        Assert.False(clock.IsArmed);
        Assert.False(clock.OnSignaled());
    }

    [Fact]
    public void FrameHandlerThrows_PropagatesAndTheClockStaysConsistent()
    {
        var time = new FakeTime(1_000);
        using var clock = new TimerFrameClock(null, 0, time.Read, Period);
        clock.Frame += (_, _) => throw new InvalidDataException("render failed");

        Assert.Throws<InvalidDataException>(() => clock.OnSignaled());

        Assert.True(clock.IsArmed);
        Assert.Equal(1_000 + Period, clock.ScheduledFrame); // khung kế vẫn được hẹn
    }

    [Fact]
    public void SwapChainClock_ZeroHandle_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => new SwapChainFrameClock(0));
    }

    [Fact]
    public void SwapChainClock_Signal_TicksAndAnEarlyRepeatSignalIsDeferredToTheNextPeriod()
    {
        var time = new FakeTime(100_000);
        using var clock = new SwapChainFrameClock(new nint(1), null, 0, time.Read, Period);
        var ticks = new List<long>();
        clock.Frame += (_, e) => ticks.Add(e.Tick.Timestamp);

        Assert.Equal(100_000 + (2 * Period), clock.DeadlineTimestamp); // dự phòng khi không ai Present
        Assert.True(clock.OnSignaled());
        time.Now += Period / 4;
        Assert.False(clock.OnSignaled());           // báo dồn trong cùng khung
        Assert.Equal(100_000 + Period, clock.DeadlineTimestamp);
        time.Now = 100_000 + Period - 1;
        Assert.False(clock.OnDeadline());
        time.Now = 100_000 + Period;
        Assert.True(clock.OnDeadline());

        Assert.Equal([100_000, 100_000 + Period], ticks);
    }

    [Fact]
    public void SwapChainClock_NoPresentAfterATick_FallsBackToTheTwoPeriodDeadline()
    {
        var time = new FakeTime(0);
        using var clock = new SwapChainFrameClock(new nint(1), null, 0, time.Read, Period);
        clock.Frame += (_, _) => { };
        time.Now = 10;
        Assert.True(clock.OnSignaled());

        Assert.Equal(10 + (2 * Period), clock.DeadlineTimestamp);
        time.Now = 10 + (2 * Period) - 1;
        Assert.False(clock.OnDeadline());
        time.Now = 10 + (2 * Period);
        Assert.True(clock.OnDeadline());
        Assert.Equal(2, clock.TickCount);
    }

    [Fact]
    public void SwapChainClock_NotArmed_HasNoDeadlineAndIgnoresSignals()
    {
        var time = new FakeTime(0);
        using var clock = new SwapChainFrameClock(new nint(1), null, 0, time.Read, Period);

        Assert.Equal(long.MaxValue, clock.DeadlineTimestamp);
        Assert.False(clock.OnSignaled());
        time.Now = long.MaxValue / 2;
        Assert.False(clock.OnDeadline());
    }

    [Fact]
    public void SwapChainClock_WithDisplayTiming_ReportsTheNextVBlankAsFrameTime()
    {
        var time = new FakeTime(10_050);
        var timing = new DisplayTiming(LastVBlank: 10_000, RefreshPeriod: 100);
        using var clock = new SwapChainFrameClock(new nint(1), new FixedDisplayClock(timing), 0, time.Read, fixedPeriod: null);
        long? frame = null;
        clock.Frame += (_, e) => frame = e.Tick.Timestamp;

        Assert.True(clock.OnSignaled());

        Assert.Equal(10_100, frame);
    }

    internal sealed class FakeTime(long start)
    {
        public long Now { get; set; } = start;

        public long Read() => Now;
    }

    private sealed class CountingDisplayClock(DisplayTiming timing) : IDisplayClock
    {
        public int Calls { get; private set; }

        public DisplayTiming? GetTiming(IntPtr window)
        {
            Calls++;
            return timing;
        }
    }

    private sealed class FixedDisplayClock(DisplayTiming timing) : IDisplayClock
    {
        public DisplayTiming? GetTiming(IntPtr window) => timing;
    }
}
