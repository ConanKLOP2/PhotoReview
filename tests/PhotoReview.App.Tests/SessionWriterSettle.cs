using System.Reflection;
using PhotoReview.Core.Session;

namespace PhotoReview.App.Tests;

/// <summary>
/// Waits until everything given to a <see cref="SessionWriter"/> is on disk. <c>FlushAsync</c> alone is not enough on a loaded
/// machine: it is bounded (about 2 s) and then leaves the save running on its worker, or requeues the state when the writer is
/// busy; <c>WhenIdleAsync</c> only covers the debounce timer. A test that read the session file then saw the previous state.
/// </summary>
internal static class SessionWriterSettle
{
    private static readonly FieldInfo WriteLock =
        typeof(SessionWriter).GetField("_writeLock", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("SessionWriter._writeLock was renamed.");

    public static async Task SettleAsync(this SessionWriter writer)
    {
        var writeLock = (SemaphoreSlim)WriteLock.GetValue(writer)!;
        for (var pass = 0; pass < 2; pass++) // the second pass writes a state the first one had to requeue
        {
            await writer.FlushAsync();
            await writer.WhenIdleAsync();
            if (!await writeLock.WaitAsync(TimeSpan.FromSeconds(60))) throw new TimeoutException("The session save did not finish.");
            writeLock.Release();
        }
    }
}
