using System.Diagnostics;
using System.IO;
using System.Text;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// Directory.Build.targets computes the version from git once per project. A solution build has 13+ projects that all get the same
/// answer, so the answer is cached (keyed by the refs it depends on) and a warm project spawns one git process instead of four.
/// Behavioural: the real targets file is imported by a tiny project and run by MSBuild against a stub git.cmd that logs every call
/// and answers from environment variables; the tests count the calls and read the computed version.
/// </summary>
[Trait("Category", "Integration")] // runs msbuild and a stub git (spawns processes): Integration per the TEST-OS architecture rule
public sealed class GitVersionCacheTests : IDisposable
{
    private readonly TempRoot _root = new("git-version-cache");
    public void Dispose() => _root.Dispose();

    private const string HeadA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string HeadB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private string Prepare(string name)
    {
        var dir = _root.Dir(name);
        File.Copy(Path.Combine(PowerShellRunner.RepoRoot(), "Directory.Build.targets"), Path.Combine(dir, "Directory.Build.targets"));
        File.WriteAllText(Path.Combine(dir, "probe.proj"),
            "<Project>\n  <Import Project=\"Directory.Build.targets\" />\n" +
            "  <Target Name=\"Show\" DependsOnTargets=\"PhotoReviewComputeVersion\">\n" +
            "    <Message Importance=\"high\" Text=\"VERSION=$(InformationalVersion)|$(FileVersion)\" />\n  </Target>\n</Project>\n");
        var stubDir = _root.Dir(Path.Combine(name, "stub"));
        File.WriteAllText(Path.Combine(stubDir, "git.cmd"),
            "@echo off\r\necho %*>>\"%STUB_LOG%\"\r\n" +
            "if \"%1\"==\"show-ref\" ( echo %STUB_HEAD%& echo %STUB_HEAD%& echo %STUB_HEAD%& echo cccccccccccccccccccccccccccccccccccccccc& if defined STUB_NOISE echo fatal: ambiguous argument 'master': unknown revision& exit /b 0 )\r\n" +
            "if \"%1\"==\"merge-base\" ( echo %STUB_HEAD%& exit /b 0 )\r\n" +
            "if \"%2\"==\"--count\" ( if \"%3\"==\"--first-parent\" ( echo 12& exit /b 0 ) else ( echo 3& exit /b 0 ) )\r\n" +
            "exit /b 1\r\n", new UTF8Encoding(false));
        return dir;
    }

    private static (int GitCalls, string Version) Run(string dir, string head, bool noise = false)
    {
        var log = Path.Combine(dir, "git-calls.log");
        File.Delete(log);
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "msbuild", Path.Combine(dir, "probe.proj"), "-nologo", "-nodeReuse:false", "-v:minimal", "-t:Show" })
            psi.ArgumentList.Add(arg);
        psi.Environment["PATH"] = Path.Combine(dir, "stub") + Path.PathSeparator + psi.Environment["PATH"];
        psi.Environment["STUB_LOG"] = log;
        psi.Environment["STUB_HEAD"] = head;
        if (noise) psi.Environment["STUB_NOISE"] = "1";
        using var process = Process.Start(psi)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(3)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("dotnet msbuild did not finish within 3 minutes");
        }

        process.WaitForExit();
        var output = stdout.Result + stderr.Result;
        Assert.True(process.ExitCode == 0, output);
        var line = output.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("VERSION=", StringComparison.Ordinal));
        var calls = File.Exists(log) ? File.ReadAllLines(log).Count(l => l.Length > 0) : 0;
        return (calls, line);
    }

    [Fact(DisplayName = "Version targets: a warm project spawns one git process (the ref probe), not four, and gets the identical version")]
    public void ComputeVersion_SecondProjectWithTheSameRefs_ReusesTheCachedNumbers()
    {
        var dir = Prepare("warm");

        var cold = Run(dir, HeadA);
        var warm = Run(dir, HeadA);

        Assert.Equal(4, cold.GitCalls); // rev-parse refs, merge-base, rev-list first-parent, rev-list ahead
        Assert.Equal(1, warm.GitCalls);
        Assert.Equal(cold.Version, warm.Version);
        Assert.Equal("VERSION=2.0.13-dev.3+aaaaaaaa|2.0.13.3", warm.Version);
    }

    [Fact(DisplayName = "Version targets: a changed ref (new commit, fetched master, moved tag) invalidates the cache and is recomputed")]
    public void ComputeVersion_ChangedRefs_Recomputes()
    {
        var dir = Prepare("changed");

        Run(dir, HeadA);
        var after = Run(dir, HeadB);

        Assert.Equal(4, after.GitCalls);
        Assert.Contains("+bbbbbbbb", after.Version, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Version targets: git error text with apostrophes in the ref probe output does not break the build (falls back to nogit)")]
    public void ComputeVersion_RefProbeOutputWithQuotes_FallsBackWithoutBreakingMsBuild()
    {
        var dir = Prepare("noise");

        var result = Run(dir, HeadA, noise: true);

        Assert.Equal("VERSION=2.0.0-nogit|2.0.0.0", result.Version);
    }
}
