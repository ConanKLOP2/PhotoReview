using System.IO;
using PhotoReview.Core.Model;
using PhotoReview.Integration.Tests.Infrastructure;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// The control for INV-5 on the shared graph: a Move with no folder switch registers undo, and Undo restores it. The
/// folder-switch variants live in <c>PhotoReview.App.Tests</c> (<c>MainViewModelFileActionTests</c>,
/// <c>FileActionControllerLateCompletionTests</c>).
/// </summary>
[Trait("Category", "UI")]
[Collection("GlobalState")]
[Trait("Category", "Slow")]
// Integration too: CI's Integration+Slow step runs these (the main filter excludes Slow; they rotted unrun before).
[Trait("Category", "Integration")]
public sealed class MainViewModelBehaviorFolderSwitchTests
{
    private static readonly TimeSpan PresentTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DrainWindow = TimeSpan.FromMilliseconds(400);

    [Fact(DisplayName = "Control: Move without folder switch registers undo and updates catalog upon undo")]
    public async Task MoveWithoutFolderSwitchRegistersUndoAndUpdatesCatalog()
    {
        using var root = new TempRoot("t14c-ctrl");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var destination = root.Dir("sorted");
        var first = Path.Combine(folder, "a1.png");
        var second = Path.Combine(folder, "a2.png");
        TestPng.Write(folder, "a1.png", "a2.png");

        var presented = new List<string>();
        var moveCompleted = 0;
        TestApp? app = null;

        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                var hooks = new TestHostHooks
                {
                    OnPresented = presented.Add,
                    MoveOverride = async (source, target) =>
                    {
                        await Task.Run(() => File.Move(source, target));
                        Volatile.Write(ref moveCompleted, 1);
                    },
                };
                app = TestAppHost.Create(folder, hooks);
                var vm = app.ViewModel;

                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count > 0, PresentTimeout), app.Diagnose(presented));
                Assert.Equal(first, presented[0], ignoreCase: true);

                app.SaveSettings(s => s.Actions =
                [
                    new ReviewAction { Name = "T14c", Shortcut = "F3", Operation = FileOperationType.Move, Destination = destination, Confirm = false },
                ]);
                await vm.RunActionAsync(0);
                Assert.True(
                    await StaTestHost.WaitForAsync(() => Volatile.Read(ref moveCompleted) == 1 && !vm.IsFileActionInProgress, SettleTimeout),
                    "The move action did not complete.");
                await StaTestHost.DrainAsync(DrainWindow);

                Assert.Single(vm.UndoService.MoveHistory);
                Assert.NotNull(vm.UndoService.LastUndoAction);
                Assert.DoesNotContain(first, app.Files, StringComparer.OrdinalIgnoreCase);
                Assert.Contains(second, app.Files, StringComparer.OrdinalIgnoreCase);

                var movedTarget = Path.Combine(destination, "a1.png");
                Assert.True(File.Exists(movedTarget), "The file was not moved to the destination.");
                Assert.False(File.Exists(first), "The source file still exists in the source folder.");

                await vm.UndoAsync();
                Assert.True(await StaTestHost.WaitForAsync(() => !vm.IsFileActionInProgress, SettleTimeout),
                    "The undo action never released its in-flight guard.");
                await StaTestHost.DrainAsync(DrainWindow);

                Assert.True(File.Exists(first), "The undone file was not restored to the source folder.");
                Assert.False(File.Exists(movedTarget), "The destination file still exists after undo.");
                Assert.Contains(first, app.Files, StringComparer.OrdinalIgnoreCase);
                Assert.Empty(vm.UndoService.MoveHistory);
                Assert.Null(vm.UndoService.LastUndoAction);

                // AR04 / ADR 0005: open folder -> present -> move -> present next -> undo -> present, all through the
                // production graph; no sink update may arrive off the UI thread.
                Assert.Equal(0, vm.Metrics.Snapshot().CrossThreadPresentCount);
            });
        }
        finally
        {
            await TestApp.CloseAsync(app);
        }
    }
}
