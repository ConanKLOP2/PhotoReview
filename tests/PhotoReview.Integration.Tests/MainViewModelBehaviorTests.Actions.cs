using System.IO;
using PhotoReview.Core.Model;
using PhotoReview.Integration.Tests.Infrastructure;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// T14b: locks INV-3 and INV-4 on the real <see cref="PhotoReview.App.ViewModels.MainViewModel"/> built by the shared
/// production graph (<see cref="TestAppHost"/>) and driven on <see cref="StaTestHost"/>.
/// </summary>
[Trait("Category", "UI")]
[Collection("GlobalState")]
[Trait("Category", "Slow")]
// Integration too: CI's Integration+Slow step runs these (the main filter excludes Slow; they rotted unrun before).
[Trait("Category", "Integration")]
public sealed class MainViewModelBehaviorActionTests
{
    private static readonly TimeSpan PresentTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A stray present would need dispatcher time, so every "nothing else happened" assertion is made only after pumping
    /// for this long.
    /// </summary>
    private static readonly TimeSpan DrainWindow = TimeSpan.FromMilliseconds(400);

    [Fact]
    public async Task ActionPresentsTheNextImageBeforeTheFileMoveCompletes()
    {
        using var root = new TempRoot("t14b-inv3");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var destination = root.Dir("sorted");
        var first = Path.Combine(folder, "a.png");
        var second = Path.Combine(folder, "b.png");
        var third = Path.Combine(folder, "c.png");
        TestPng.Write(folder, "a.png", "b.png", "c.png");

        var presented = new List<string>();
        var movePendingAtPresent = new List<bool>();
        var moveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moveInvocations = 0;
        var moveCompleted = 0;
        string[] catalogWhenMoveStarted = [];
        TestApp? app = null;

        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                var hooks = new TestHostHooks
                {
                    OnPresented = path =>
                    {
                        presented.Add(path);
                        movePendingAtPresent.Add(Volatile.Read(ref moveCompleted) == 0);
                    },
                    MoveOverride = async (source, target) =>
                    {
                        Interlocked.Increment(ref moveInvocations);
                        catalogWhenMoveStarted = [.. app!.Files];
                        await moveGate.Task;
                        // Mirrors production's Task.Run(() => File.Move(...)) so the success path (post-move size check,
                        // journal Committed, undo registration) really runs instead of the failure branch.
                        await Task.Run(() => File.Move(source, target));
                        Volatile.Write(ref moveCompleted, 1);
                    },
                };
                app = TestAppHost.Create(folder, hooks);

                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count > 0, PresentTimeout), app.Diagnose(presented));
                Assert.Equal(first, presented[0], ignoreCase: true);

                InstallTestAction(app, destination);
                var action = app.ViewModel.RunActionAsync(0);

                // The action runs synchronously all the way to the awaited file move, so the filesystem step is already
                // parked on the gate by the time the call returns.
                Assert.Equal(1, Volatile.Read(ref moveInvocations));
                Assert.Equal(0, Volatile.Read(ref moveCompleted));

                // INV-3, first half: the advance happened before the filesystem step, exactly once -- the source was
                // already out of the catalog when MoveOverride was entered.
                Assert.Equal(2, catalogWhenMoveStarted.Length);
                Assert.DoesNotContain(first, catalogWhenMoveStarted, StringComparer.OrdinalIgnoreCase);
                Assert.Contains(second, catalogWhenMoveStarted, StringComparer.OrdinalIgnoreCase);
                Assert.Contains(third, catalogWhenMoveStarted, StringComparer.OrdinalIgnoreCase);

                // INV-3, second half: the next image is presented while the move is still in flight (the gate is closed).
                Assert.True(
                    await StaTestHost.WaitForAsync(() => presented.Count > 1, SettleTimeout),
                    "The next image was not presented while the file move was still in flight (INV-3).");
                Assert.Equal(second, presented[1], ignoreCase: true);
                Assert.True(movePendingAtPresent[1], "The next image was presented after the move completed (INV-3).");
                Assert.Equal(0, Volatile.Read(ref moveCompleted));

                moveGate.SetResult();
                await action;
                Assert.True(
                    await StaTestHost.WaitForAsync(() => !app.ViewModel.IsFileActionInProgress, SettleTimeout),
                    "The file action never released its in-flight guard.");
                await StaTestHost.DrainAsync(DrainWindow);

                // INV-3, third half: nothing is presented again after the action finished.
                Assert.Equal(1, Volatile.Read(ref moveInvocations));
                Assert.Equal(1, Volatile.Read(ref moveCompleted));
                Assert.Equal([first, second], presented.ToArray(), StringComparer.OrdinalIgnoreCase);

                Assert.True(File.Exists(Path.Combine(destination, "a.png")), "The move did not reach the destination.");
                Assert.False(File.Exists(first), "The source file is still in the source folder.");
            });
        }
        finally
        {
            // Never leave a parked continuation behind: a failed assertion above skips SetResult, and the STA thread is
            // shared with every other test in this collection.
            moveGate.TrySetResult();
            await TestApp.CloseAsync(app);
        }
    }

    /// <summary>
    /// INV-4 with Q-T1's queue semantics: a second action requested while the first is still running is queued, not
    /// dropped, and it only starts once the first one has finished -- two file actions never run at the same time.
    /// </summary>
    [Fact]
    public async Task ASecondActionIsQueuedAndRunsOnlyAfterTheFirstCompletes()
    {
        using var root = new TempRoot("t14b-inv4");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var destination = root.Dir("sorted");
        var first = Path.Combine(folder, "a.png");
        var second = Path.Combine(folder, "b.png");
        var third = Path.Combine(folder, "c.png");
        TestPng.Write(folder, "a.png", "b.png", "c.png");

        var presented = new List<string>();
        var moveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moveInvocations = 0;
        var movesInFlight = 0;
        var maxMovesInFlight = 0;
        var movedSources = new List<string>();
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
                        Interlocked.Increment(ref moveInvocations);
                        var inFlight = Interlocked.Increment(ref movesInFlight);
                        lock (movedSources)
                        {
                            movedSources.Add(source);
                            maxMovesInFlight = Math.Max(maxMovesInFlight, inFlight);
                        }
                        try
                        {
                            await moveGate.Task;
                            await Task.Run(() => File.Move(source, target));
                        }
                        finally
                        {
                            Interlocked.Decrement(ref movesInFlight);
                        }
                    },
                };
                app = TestAppHost.Create(folder, hooks);

                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count > 0, PresentTimeout), app.Diagnose(presented));
                Assert.Equal(first, presented[0], ignoreCase: true);

                InstallTestAction(app, destination);

                // Two requests back to back, the way a user double-taps the key. The first parks in MoveOverride; the
                // second must wait behind it (INV-4), not start alongside it.
                var firstAction = app.ViewModel.RunActionAsync(0);
                var secondAction = app.ViewModel.RunActionAsync(0);

                Assert.Equal(1, Volatile.Read(ref moveInvocations));
                await StaTestHost.DrainAsync(DrainWindow);
                Assert.Equal(1, Volatile.Read(ref moveInvocations));
                Assert.True(app.ViewModel.IsFileActionInProgress);

                // Opening the gate lets the first move finish; only then may the queued second one run (the gate is
                // already open, so it completes too). The guard is released once both did.
                moveGate.SetResult();
                Assert.True(
                    await StaTestHost.WaitForAsync(
                        () => Volatile.Read(ref moveInvocations) == 2 && !app.ViewModel.IsFileActionInProgress,
                        SettleTimeout),
                    $"The queued second action did not run after the first one (Q-T1). Moves={Volatile.Read(ref moveInvocations)}");
                await Task.WhenAll(firstAction, secondAction);
                await StaTestHost.DrainAsync(DrainWindow);

                // Exactly once each, one at a time, in order: a then the image that replaced it, b.
                Assert.Equal(2, Volatile.Read(ref moveInvocations));
                Assert.Equal(1, maxMovesInFlight);
                Assert.Equal([first, second], movedSources.ToArray(), StringComparer.OrdinalIgnoreCase);
                Assert.True(File.Exists(Path.Combine(destination, "a.png")), "The first move did not reach the destination.");
                Assert.True(File.Exists(Path.Combine(destination, "b.png")), "The queued second move did not reach the destination.");
                Assert.True(File.Exists(third), "An action ran more often than it was requested: c.png left the source folder.");
            });
        }
        finally
        {
            moveGate.TrySetResult();
            await TestApp.CloseAsync(app);
        }
    }

    /// <summary>A single, deterministic Move action whose destination is inside this test's temp tree.</summary>
    private static void InstallTestAction(TestApp app, string destinationFolder) =>
        app.SaveSettings(s => s.Actions =
        [
            new ReviewAction { Name = "T14b", Shortcut = "F3", Operation = FileOperationType.Move, Destination = destinationFolder, Confirm = false },
        ]);
}
