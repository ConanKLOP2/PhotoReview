using System.IO;
using PhotoReview.Core.Diagnostics;

namespace PhotoReview.App.Tests;

/// <summary>
/// Branch coverage of the forced-log helpers of <see cref="AppLog"/> (<c>WriteForced</c>, <c>ErrorForced</c>) and of the flush done
/// by <see cref="AppLog.Shutdown"/>. Each test owns a private <see cref="FileLog"/> under a temp data root and restores the
/// process-wide state it touches.
/// </summary>
[Collection("GlobalState")]
[Trait("Category", "HotPath")]
public sealed class AppLogForcedWriteTests : IDisposable
{
    private readonly DataRootFixture _data = new();
    private readonly FileLog _log;

    public AppLogForcedWriteTests()
    {
        _log = new FileLog(PhotoReview.Core.AppPaths.FromEnvironment());
        AppLog.Instance = _log;
        AppLog.Enabled = false;
    }

    public void Dispose()
    {
        AppLog.Enabled = false;
        AppLog.Instance = null!;
        _log.Dispose();
        _data.Dispose();
    }

    private static string ReadLog() => File.ReadAllText(AppLog.FilePath);

    [Fact]
    public void WriteForced_WriteThrows_RethrowsAndStillRestoresTheEnabledFlag()
    {
        Assert.False(AppLog.Enabled);

        Assert.Throws<InvalidOperationException>(() => AppLog.WriteForced(() => throw new InvalidOperationException("write-failed")));

        Assert.False(AppLog.Enabled); // the finally block ran
        // The lock was released too: a second forced write is not blocked and works.
        AppLog.WriteForced(() => AppLog.Info("after-failed-write-marker"));
        Assert.Contains("after-failed-write-marker", ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteForced_LoggingAlreadyEnabled_StaysEnabledAfterwards()
    {
        AppLog.Enabled = true;

        AppLog.WriteForced(() => AppLog.Info("already-enabled-marker"));

        Assert.True(AppLog.Enabled);
        Assert.Contains("already-enabled-marker", ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void WriteForced_LoggingOff_IsOnWhileWritingAndFlushedBeforeReturning()
    {
        var enabledDuringWrite = false;

        AppLog.WriteForced(() =>
        {
            enabledDuringWrite = AppLog.Enabled;
            AppLog.Info("flushed-marker");
        });

        Assert.True(enabledDuringWrite);
        Assert.False(AppLog.Enabled);
        // No explicit flush here: WriteForced itself must have flushed.
        Assert.Contains("flushed-marker", ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorForced_RecordsMessageAndExceptionWhileLoggingIsOff()
    {
        AppLog.ErrorForced("startup-error-marker", new InvalidOperationException("startup-detail"));

        var text = ReadLog();
        Assert.Contains("startup-error-marker", text, StringComparison.Ordinal);
        Assert.Contains("startup-detail", text, StringComparison.Ordinal);
        Assert.False(AppLog.Enabled);
    }

    [Fact]
    public void Shutdown_SwitchesLoggingOff_AfterFlushingWhatWasQueued()
    {
        AppLog.Enabled = true;
        AppLog.Info("queued-before-shutdown-marker");

        AppLog.Shutdown();

        Assert.False(AppLog.Enabled);
        Assert.Contains("queued-before-shutdown-marker", ReadLog(), StringComparison.Ordinal);
    }
}
