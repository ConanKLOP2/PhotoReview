using System.Text.RegularExpressions;

namespace PhotoReview.Architecture.Tests;

/// <summary>
/// AR03c: startup and coordinator code must go through <c>IDialogService</c>; nothing under src/ calls <c>MessageBox.Show</c>
/// (the shell's dialogs are native Win32 task dialogs).
/// </summary>
public sealed class DialogBoundaryTests
{
    [Fact(DisplayName = "Rule 9: MessageBox.Show( is not called anywhere in src/")]
    [Trait("Category", "Architecture")]
    public void MessageBoxShow_IsNeverCalledInSrc()
    {
        var violations = RepoScan.FindLineViolations(
            line => line.Contains("MessageBox.Show(", StringComparison.Ordinal),
            null,
            "src");

        Assert.True(
            violations.Count == 0,
            $"MessageBox.Show( called in src/; route through IDialogService instead:\n{string.Join("\n", violations)}");
    }

    private static readonly Regex NewWindow = new(@"\bnew\s+[A-Z]\w*Window\s*\(", RegexOptions.CultureInvariant);

    /// <summary>Window constructions allowed in src/, as (file, construction) pairs.</summary>
    private static readonly (string File, string Construction)[] AllowedConstructions =
    [
        // feat/preload-window-setting: PreloadWindow is a value type (forward/backward preload lookahead), not a window --
        // the "*Window" name just collides with this rule's naming heuristic.
        ("src/PhotoReview.Imaging/PreloadWindow.cs", "new PreloadWindow("),
        // WP-20: the Win32 shell's composition root (ShellStartup) is the one place its main window (ShellWindow) and
        // ShellMainWindow are constructed. Everything else asks IDialogService.
        ("src/PhotoReview.Shell.Win32/Startup/ShellStartup.cs", "new ShellWindow("),
        ("src/PhotoReview.Shell.Win32/Startup/ShellStartup.cs", "new ShellMainWindow("),
    ];

    [Fact(DisplayName = "Rule AR19: app windows are constructed only by the shell composition (explicit allowlist)")]
    [Trait("Category", "Architecture")]
    public void WindowConstruction_OnlyIn_ShellComposition()
    {
        var violations = RepoScan.FindLineViolations(line => NewWindow.IsMatch(line), null, "src");
        violations.RemoveAll(violation => AllowedConstructions.Any(allowed =>
            violation.StartsWith(allowed.File + ":", StringComparison.Ordinal)
            && violation.Contains(allowed.Construction, StringComparison.Ordinal)));

        Assert.True(
            violations.Count == 0,
            $"A window is constructed outside the dialog boundary; add an IDialogService method instead:\n{string.Join("\n", violations)}");
    }
}
