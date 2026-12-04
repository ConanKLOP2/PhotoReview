using System.IO;
using PhotoReview.App.Windowing;

namespace PhotoReview.App.Tests.Windowing;

/// <summary>Show-command rules of a saved window placement and the atomic write of the placement file.</summary>
public sealed class WindowPlacementRulesTests
{
    [Theory(DisplayName = "Only normal and maximized show commands survive a placement restore")]
    [InlineData(0, 1)]   // SW_HIDE from a damaged file
    [InlineData(1, 1)]
    [InlineData(2, 1)]   // minimized
    [InlineData(3, 3)]
    [InlineData(7, 1)]   // minimize-no-activate
    [InlineData(-5, 1)]
    public void NormalizeShowCommand_AcceptsOnlyNormalAndMaximized(int input, int expected)
        => Assert.Equal(expected, WindowPlacementRules.NormalizeShowCommand(input));

    [Theory(DisplayName = "The startup window reopens only maximized or normal")]
    [InlineData(3, WindowShowState.Maximized)]
    [InlineData(1, WindowShowState.Normal)]
    [InlineData(2 /* SW_SHOWMINIMIZED */, WindowShowState.Normal)]
    [InlineData(0 /* SW_HIDE */, WindowShowState.Normal)]
    public void PlanStateBeforeShow_ReopensOnlyMaximizedOrNormal(int saved, WindowShowState expected) =>
        Assert.Equal(expected, WindowPlacementRules.PlanStateBeforeShow(saved));

    [Theory(DisplayName = "R7-10: closing in fullscreen saves the pre-fullscreen state, not the fullscreen Maximized")]
    [InlineData(WindowShowState.Normal, 1)]
    [InlineData(WindowShowState.Maximized, 3)]
    public void ResolveShowCommand_InFullscreen_UsesStateBeforeFullscreen(WindowShowState before, int expected)
        => Assert.Equal(expected, WindowPlacementRules.ResolveShowCommand(3, before));

    [Theory(DisplayName = "R7-10: outside fullscreen the window's own show command is kept (normalized)")]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(2, 1)]
    public void ResolveShowCommand_NotFullscreen_NormalizesCurrent(int current, int expected)
        => Assert.Equal(expected, WindowPlacementRules.ResolveShowCommand(current, null));

    [Fact(DisplayName = "Placement save does not depend on a shared fixed .tmp name (another window may hold it)")]
    public void WriteAtomically_SharedLegacyTempLocked_StillWrites()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pr-placement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "placement.json");
            // Simulates a second window mid-write on the old shared temp name.
            using var other = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None);

            JsonWindowPlacementStore.WriteAtomically(path, "{\"ok\":1}");

            Assert.Equal("{\"ok\":1}", File.ReadAllText(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact(DisplayName = "RV-A15: a failed temp write leaves no temp file behind")]
    public void WriteAtomically_TempWriteFailsMidway_LeavesNoTempFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pr-placement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "placement.json");

            Assert.Throws<IOException>(() => JsonWindowPlacementStore.WriteAtomically(path, "{}", (temp, _) =>
            {
                File.WriteAllText(temp, "partial");   // a real partial file, then the disk fails
                throw new IOException("disk full");
            }));

            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
