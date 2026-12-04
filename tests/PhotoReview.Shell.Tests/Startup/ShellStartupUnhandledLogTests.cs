using PhotoReview.App;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Shell.Win32.Startup;

namespace PhotoReview.Shell.Tests.Startup;

/// <summary>
/// <c>ShellStartup.LogUnhandledForced</c> (crash reports of the loop / AppDomain / task handlers): written even while logging is
/// off, tolerant of any "exception object", and never throwing itself.
/// </summary>
[Collection("GlobalState")]
public sealed class ShellStartupUnhandledLogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pr-unhandled-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FileLog _previous = AppLog.Instance;
    private readonly FileLog _log;

    public ShellStartupUnhandledLogTests()
    {
        Directory.CreateDirectory(_root);
        _log = new FileLog(Path.Combine(_root, "app.log"));
        AppLog.Instance = _log;
    }

    public void Dispose()
    {
        AppLog.Instance = _previous;
        _log.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Written()
    {
        using var stream = new FileStream(_log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void LogUnhandledForced_Exception_IsWrittenWhileLoggingIsOff_AndTheLogStaysOff()
    {
        ShellStartup.LogUnhandledForced("AppDomain exception", new ArgumentException("the real cause"));

        var text = Written();
        Assert.Contains("AppDomain exception", text, StringComparison.Ordinal);
        Assert.Contains("System.ArgumentException: the real cause", text, StringComparison.Ordinal);
        Assert.False(AppLog.Enabled);
    }

    [Theory]
    [InlineData("a thrown string", "a thrown string")]
    [InlineData(null, "unknown exception object")]
    public void LogUnhandledForced_NonExceptionObject_IsWrittenAsItsText(object? thrown, string expected)
    {
        ShellStartup.LogUnhandledForced("AppDomain exception", thrown);

        var text = Written();
        Assert.Contains("AppDomain exception", text, StringComparison.Ordinal);
        Assert.Contains(expected, text, StringComparison.Ordinal);
    }

    [Fact]
    public void LogUnhandledForced_ObjectWhoseToStringThrows_DoesNotThrow_AndTheLogStaysOff()
    {
        var hostile = new HostileToString();

        var error = Record.Exception(() => ShellStartup.LogUnhandledForced("AppDomain exception", hostile));

        Assert.Null(error);
        Assert.Equal(1, hostile.Calls);
        Assert.False(AppLog.Enabled);
    }

    private sealed class HostileToString
    {
        public int Calls { get; private set; }

        public override string ToString()
        {
            Calls++;
            throw new InvalidOperationException("ToString failed");
        }
    }
}
