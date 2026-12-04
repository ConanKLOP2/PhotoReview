using System.Runtime.InteropServices;
using PhotoReview.Shell.Interop;
using PhotoReview.Shell.Tests.Hosting;
using PhotoReview.Shell.Win32.Hosting;
using PhotoReview.TestSupport;

namespace PhotoReview.Shell.Integration.Tests.Startup;

/// <summary>A real shell UI thread (Win32 dispatcher + <see cref="MessageLoop"/>) with a real owner <see cref="ShellWindow"/>.</summary>
internal sealed class DialogWiringHarness : IAsyncDisposable
{
    private const uint GwOwner = 4;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;

    // A hang bound, not a speed budget: the first window of a cold process on a busy 2-vCPU runner can be very slow.
    private static readonly TimeSpan WindowHangBound = TimeSpan.FromSeconds(120);

    private TimerFrameClock? _clock;

    private DialogWiringHarness(UiThread ui) => Ui = ui;

    public UiThread Ui { get; }

    public ShellWindow Owner { get; private set; } = null!;

    public nint OwnerHwnd { get; private set; }

    private uint UiThreadId { get; set; }

    public static async Task<DialogWiringHarness> StartAsync()
    {
        var harness = new DialogWiringHarness(await UiThread.StartAsync());
        harness.Owner = await harness.Ui.InvokeAsync(() =>
        {
            harness._clock = new TimerFrameClock();
            harness.Ui.Loop.AddFrameClock(harness._clock);
            var window = new ShellWindow(new ShellWindowOptions(Title: "dialog wiring owner"), harness._clock);
            window.Show(activate: false);
            return window;
        });
        harness.OwnerHwnd = harness.Owner.Hwnd;
        harness.UiThreadId = await harness.Ui.InvokeAsync(() => GetCurrentThreadId());
        return harness;
    }

    /// <summary>Visible top-level windows of the UI thread that are owned by the shell window.</summary>
    public List<nint> OwnedVisibleWindows()
    {
        var found = new List<nint>();
        EnumThreadWindows(UiThreadId, (hwnd, _) =>
        {
            if (hwnd != OwnerHwnd && IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == OwnerHwnd)
            {
                found.Add(hwnd);
            }

            return true;
        }, 0);
        return found;
    }

    public async Task<nint> WaitForOwnedWindowAsync(string what)
    {
        nint hwnd = 0;
        await Wait.UntilAsync(() => (hwnd = OwnedVisibleWindows().FirstOrDefault()) != 0, what, WindowHangBound);
        return hwnd;
    }

    public async Task WaitForNoOwnedWindowAsync(string what)
        => await Wait.UntilAsync(() => OwnedVisibleWindows().Count == 0, what, WindowHangBound);

    public bool IsOwnerEnabled() => IsWindowEnabled(OwnerHwnd);

    public static void Close(nint hwnd) => Assert.True(User32.PostMessage(hwnd, User32.WmClose, 0, 0));

    public static void PostKey(nint hwnd, int virtualKey)
    {
        Assert.True(User32.PostMessage(hwnd, WmKeyDown, virtualKey, 0x00000001));
        Assert.True(User32.PostMessage(hwnd, WmKeyUp, virtualKey, unchecked((nint)0xC0000001)));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Ui.InvokeAsync(() =>
            {
                Owner.Dispose();
                _clock?.Dispose();
            });
        }
        finally
        {
            await Ui.DisposeAsync();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);
}
