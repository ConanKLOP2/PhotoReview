using System.Diagnostics;
using System.IO;
using System.Text;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// The LibRaw project runs tools/fetch-libraw.ps1 on every build whose pins do not all match (matching pins are checked in-process). Behavioural: the real EnsureLibRawBinary target of the real
/// project (a copy in a fake repository layout) is executed by MSBuild against a stub fetch script and a fake native folder, and the
/// tests observe whether the stub ran. A failed fetch (offline, source package missing from the checkout) must only warn: the DLL may
/// still be usable, and LibRawAvailability / verify-release.ps1 fail closed on a missing or wrong one.
/// </summary>
[Trait("Category", "Integration")] // runs msbuild and a PowerShell stub (spawns processes): Integration per the TEST-OS architecture rule
public sealed class LibRawBuildTargetTests : IDisposable
{
    private readonly TempRoot _root = new("libraw-target");
    public void Dispose() => _root.Dispose();

    private static string ProjectPath() =>
        Path.Combine(PowerShellRunner.RepoRoot(), "src", "PhotoReview.Imaging.LibRaw", "PhotoReview.Imaging.LibRaw.csproj");

    /// <summary>Runs the target; returns the MSBuild exit code, its output and whether the stub fetch script was invoked.</summary>
    private (int ExitCode, string Output, bool StubRan) RunTarget(string name, bool dllExists, string? fetchOnEveryBuild, int stubExitCode = 0, string? pins = null)
    {
        // The target computes its paths from $(MSBuildThisFileDirectory) inside the target (they cannot be overridden from the command
        // line), so the REAL, unmodified project file is copied into a fake repository layout whose tools\ and native\ hold the stubs.
        var dir = _root.Dir(name);
        var projectDir = _root.Dir(Path.Combine(name, "src", "PhotoReview.Imaging.LibRaw"));
        var project = Path.Combine(projectDir, "PhotoReview.Imaging.LibRaw.csproj");
        File.Copy(ProjectPath(), project);
        var marker = Path.Combine(dir, "stub-ran.txt");
        var toolsDir = _root.Dir(Path.Combine(name, "tools"));
        File.WriteAllText(Path.Combine(toolsDir, "fetch-libraw.ps1"),
            $"[IO.File]::WriteAllText('{marker.Replace("'", "''", StringComparison.Ordinal)}', 'ran')\r\nexit {stubExitCode}\r\n", new UTF8Encoding(false));
        var nativeDir = _root.Dir(Path.Combine(name, "native", "x64"));
        if (dllExists) File.WriteAllBytes(Path.Combine(nativeDir, "libraw.dll"), [1, 2, 3]);
        if (pins is not null)
        {
            // A complete, consistent set of pinned files; "mismatch" corrupts the DLL pin only.
            var licenseDir = _root.Dir(Path.Combine(name, "native", "libraw"));
            byte[] package = [9, 8, 7, 6];
            File.WriteAllBytes(Path.Combine(licenseDir, "LibRaw-0.22.2-Win64.zip"), package);
            foreach (var file in new[] { "LICENSE.LGPL", "LICENSE.CDDL", "NOTICE.txt" })
                File.WriteAllText(Path.Combine(licenseDir, file), "x");
            var dllPin = pins == "mismatch" ? new string('0', 64) : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([1, 2, 3]));
            File.WriteAllText(Path.Combine(dir, "native", "libraw.sha256"), dllPin + "\n");
            File.WriteAllText(Path.Combine(dir, "native", "libraw.package.sha256"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(package)) + "\n");
        }

        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "msbuild", project, "-nologo", "-nodeReuse:false", "-v:minimal", "-t:EnsureLibRawBinary" })
            psi.ArgumentList.Add(arg);
        if (fetchOnEveryBuild is not null) psi.ArgumentList.Add("-p:LibRawFetchOnEveryBuild=" + fetchOnEveryBuild);
        PowerShellRunner.ForWindowsPowerShell(psi);
        using var process = Process.Start(psi)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(3)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("dotnet msbuild did not finish within 3 minutes");
        }

        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result, File.Exists(marker));
    }

    [Fact(DisplayName = "EnsureLibRawBinary: with the DLL present and the opt-out set, the fetch script is not invoked")]
    public void EnsureLibRawBinary_DllPresentAndOptOut_DoesNotRunTheFetchScript()
    {
        var (code, output, ran) = RunTarget("present-optout", dllExists: true, fetchOnEveryBuild: "false");

        Assert.True(code == 0, output);
        Assert.False(ran, output);
    }

    [Fact(DisplayName = "EnsureLibRawBinary: with the DLL missing the fetch script is invoked even when the opt-out is set")]
    public void EnsureLibRawBinary_DllMissing_RunsTheFetchScript()
    {
        var (code, output, ran) = RunTarget("missing", dllExists: false, fetchOnEveryBuild: "false");

        Assert.True(code == 0, output);
        Assert.True(ran, output);
    }

    [Fact(DisplayName = "EnsureLibRawBinary: by default the fetch script runs even though the DLL exists, so a stale DLL is caught")]
    public void EnsureLibRawBinary_DefaultRunsEvenWhenTheDllExists()
    {
        var (code, output, ran) = RunTarget("present-default", dllExists: true, fetchOnEveryBuild: null);

        Assert.True(code == 0, output);
        Assert.True(ran, output);
    }

    [Fact(DisplayName = "EnsureLibRawBinary: when the DLL and the source package match their pins the fetch script (a PowerShell start) is skipped")]
    public void EnsureLibRawBinary_AllPinsMatch_DoesNotRunTheFetchScript()
    {
        var (code, output, ran) = RunTarget("pins-match", dllExists: true, fetchOnEveryBuild: null, pins: "match");

        Assert.True(code == 0, output);
        Assert.False(ran, output);
    }

    [Fact(DisplayName = "EnsureLibRawBinary: a DLL that no longer matches its pin still runs the fetch script")]
    public void EnsureLibRawBinary_DllPinMismatch_RunsTheFetchScript()
    {
        var (code, output, ran) = RunTarget("pins-mismatch", dllExists: true, fetchOnEveryBuild: null, pins: "mismatch");

        Assert.True(code == 0, output);
        Assert.True(ran, output);
    }

    [Fact(DisplayName = "EnsureLibRawBinary: a failing fetch script is a warning, not a build error")]
    public void EnsureLibRawBinary_FailingFetch_WarnsButDoesNotFailTheBuild()
    {
        var (code, output, ran) = RunTarget("failing", dllExists: false, fetchOnEveryBuild: null, stubExitCode: 1);

        Assert.True(ran, output);
        Assert.True(code == 0, output);
        Assert.Contains("warning", output, StringComparison.OrdinalIgnoreCase);
    }
}
