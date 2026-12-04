using System.IO;
using PhotoReview.Core.Model;
using PhotoReview.Integration.Tests.Fakes;
using PhotoReview.Integration.Tests.Infrastructure;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// T14d -- INV-7 and INV-9 locked on the real <see cref="PhotoReview.App.ViewModels.MainViewModel"/> of the shared graph.
/// <list type="bullet">
/// <item>INV-7: an Explorer snapshot that lands after the user has already navigated must not reorder the catalog.</item>
/// <item>INV-9a: opening a <b>file</b> presents it at once, while navigation waits for the snapshot so it still follows the
/// Explorer order.</item>
/// <item>INV-9b: opening a <b>folder</b> presents a natural-order fallback first, then applies the Explorer order and
/// presents the first image of that order.</item>
/// </list>
/// Runs in the "GlobalState" collection because the graph reads the process-wide PHOTOREVIEW_DATA_ROOT;
/// <see cref="DataRootFixture"/> owns that variable and its cleanup.
/// </summary>
[Trait("Category", "UI")]
[Collection("GlobalState")]
[Trait("Category", "Slow")]
// Integration too: CI's Integration+Slow step runs these (the main filter excludes Slow; they rotted unrun before).
[Trait("Category", "Integration")]
public sealed class MainViewModelExplorerOrderTests
{
    /// <summary>Upper bound for a wait that is expected to succeed quickly.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A sort mode that follows the Explorer view order. The store default (<see cref="ImageSortMode.Default"/>) never
    /// queries Explorer, which would turn every test here into one where the fake is never called.
    /// </summary>
    private const ImageSortMode ExplorerSortMode = ImageSortMode.Name;

    private static readonly string[] Names = ["a.png", "b.png", "c.png", "d.png"];

    /// <summary>INV-9: the first frame precedes the snapshot, the next one follows it.</summary>
    private static readonly bool[] BeforeSnapshotThenAfter = [false, true];

    /// <summary>The suffix FolderText shows (Vietnamese catalog, pinned for this assembly) once Explorer order is applied.</summary>
    private const string ExplorerApplied = "· Explorer";

    [Fact(DisplayName = "A late Explorer snapshot is ignored once the user has navigated")]
    public async Task LateExplorerSnapshotIsIgnoredAfterNavigation()
    {
        using var root = new TempRoot("inv7");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var natural = CreateImages(folder);
        var fake = new FakeExplorerOrderProvider(Reverse(natural), TimeSpan.FromMilliseconds(500));
        var presented = new List<string>();
        TestApp? app = null;
        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                var opened = Open(folder, fake, presented);
                app = opened;
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 1, Settle), opened.Diagnose(presented));

                // Next while the snapshot is still in flight bumps the clock's Interaction generation, which is what
                // INV-7 keys off.
                Assert.False(fake.HasReturned, "The snapshot arrived before the test could navigate.");
                var next = opened.ViewModel.NextAsync();
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 2, Settle), opened.Diagnose(presented));

                fake.Release();
                Assert.True(await StaTestHost.WaitForAsync(() => fake.HasReturned, Settle), "The fake snapshot never completed.");
                await next;
                await SettledAsync(opened, presented);
                Assert.False(opened.ViewModel.IsExplorerOrderApplied,
                    "The late snapshot reordered a catalog the user had already interacted with. " + opened.Diagnose(presented));

                // The catalog order is untouched: after b.png the next image is still c.png. Under the reversed order
                // (d, c, b, a) it would have been a.png.
                await opened.ViewModel.NextAsync();
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 3, Settle), opened.Diagnose(presented));
            });
        }
        finally
        {
            fake.Release();
            await TestApp.CloseAsync(app);
        }

        Assert.Equal(new[] { natural[0], natural[1], natural[2] }, presented, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, fake.CallCount);
    }

    [Fact(DisplayName = "Opening a file presents it before the Explorer snapshot; Next waits for and follows the Explorer order")]
    public async Task OpeningAFilePresentsItImmediatelyAndNavigationFollowsExplorerOrder()
    {
        using var root = new TempRoot("inv9a");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var natural = CreateImages(folder);
        var reversed = Reverse(natural);
        var requested = natural[2];
        var fake = new FakeExplorerOrderProvider(reversed);
        var presented = new List<string>();
        var snapshotHadReturned = new List<bool>();
        TestApp? app = null;
        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                var opened = TestAppHost.Create(requested, new TestHostHooks
                {
                    Explorer = fake,
                    SortMode = ExplorerSortMode,
                    OnPresented = path => { snapshotHadReturned.Add(fake.HasReturned); presented.Add(path); },
                });
                app = opened;

                // The gate is still shut, so reaching a presentation at all proves the opened file does not wait for the snapshot.
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 1, Settle), opened.Diagnose(presented));
                Assert.False(fake.HasReturned);
                Assert.False(opened.ViewModel.IsExplorerOrderApplied);

                // Next before the order is known must not step through the fallback order (and, via INV-7, throw the
                // Explorer order away): it waits for the snapshot.
                var next = opened.ViewModel.NextAsync();
                Assert.Single(presented);

                fake.Release();
                Assert.True(await StaTestHost.WaitForAsync(() => opened.ViewModel.IsExplorerOrderApplied, Settle), opened.Diagnose(presented));
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 2, Settle), opened.Diagnose(presented));
                await next;
                await SettledAsync(opened, presented);
                Assert.False(presented.Count > 2, "Applying the Explorer order re-presented the opened file. " + opened.Diagnose(presented));
            });
        }
        finally
        {
            fake.Release();
            await TestApp.CloseAsync(app);
        }

        // reversed = (d, c, b, a): after the opened c comes b. The fallback order (c, a, b, d) would have gone to a.
        Assert.Equal(new[] { requested, reversed[2] }, presented, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(BeforeSnapshotThenAfter, snapshotHadReturned);
        Assert.Equal(1, fake.CallCount);
    }

    [Fact(DisplayName = "Opening a folder presents a fallback first, then the Explorer-ordered first image")]
    public async Task OpeningAFolderPresentsFallbackThenExplorerOrder()
    {
        using var root = new TempRoot("inv9b");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var natural = CreateImages(folder);
        var reversed = Reverse(natural);
        var fake = new FakeExplorerOrderProvider(reversed);
        var presented = new List<string>();
        var snapshotHadReturned = new List<bool>();
        TestApp? app = null;
        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                var opened = TestAppHost.Create(folder, new TestHostHooks
                {
                    Explorer = fake,
                    SortMode = ExplorerSortMode,
                    OnPresented = path => { snapshotHadReturned.Add(fake.HasReturned); presented.Add(path); },
                });
                app = opened;

                // The gate is still shut: one presentation proves the natural-order fallback does not wait for the snapshot.
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 1, Settle), opened.Diagnose(presented));
                Assert.False(fake.HasReturned);
                Assert.False(opened.ViewModel.IsExplorerOrderApplied);

                fake.Release();
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 2, Settle), opened.Diagnose(presented));
                Assert.True(await StaTestHost.WaitForAsync(() => opened.ViewModel.IsExplorerOrderApplied, Settle), opened.Diagnose(presented));
                Assert.True(
                    await StaTestHost.WaitForAsync(
                        () => opened.ViewModel.FolderText.EndsWith($"  ({Names.Length} ảnh) {ExplorerApplied}", StringComparison.Ordinal), Settle),
                    opened.Diagnose(presented));
                await SettledAsync(opened, presented);
                Assert.False(presented.Count > 2, "Applying the Explorer order presented more than one extra frame. " + opened.Diagnose(presented));
            });
        }
        finally
        {
            fake.Release();
            await TestApp.CloseAsync(app);
        }

        // Fallback = first image of the natural sort; then the first image of the Explorer order.
        Assert.Equal(new[] { natural[0], reversed[0] }, presented, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(BeforeSnapshotThenAfter, snapshotHadReturned);
        Assert.Equal(1, fake.CallCount);
    }

    [Fact(DisplayName = "Closing the app disposes its Explorer-order provider exactly once")]
    public async Task ClosingTheAppDisposesTheExplorerOrderProvider()
    {
        using var root = new TempRoot("explorer-dispose");
        using var dataRoot = new DataRootFixture();
        var folder = root.Dir("images");
        var fake = new FakeExplorerOrderProvider(CreateImages(folder), TimeSpan.Zero);
        var presented = new List<string>();
        TestApp? app = null;
        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                app = Open(folder, fake, presented);
                Assert.True(await StaTestHost.WaitForAsync(() => presented.Count >= 1, Settle), app.Diagnose(presented));
                Assert.Equal(0, fake.DisposeCount);
            });
        }
        finally
        {
            fake.Release();
            await TestApp.CloseAsync(app);
        }

        Assert.Equal(1, fake.DisposeCount);
    }

    private static TestApp Open(string folder, FakeExplorerOrderProvider fake, List<string> presented)
        => TestAppHost.Create(folder, new TestHostHooks { Explorer = fake, SortMode = ExplorerSortMode, OnPresented = presented.Add });

    /// <summary>
    /// Waits until the folder load has finished, i.e. the Explorer order has been applied, ignored or given up on.
    /// Negative asserts are made once after this signal, never after a wall-clock window.
    /// </summary>
    private static async Task SettledAsync(TestApp app, List<string> presented)
        => Assert.True(await StaTestHost.WaitForAsync(() => app.ViewModel.FolderLoadTask.IsCompleted, Settle),
            "The folder load never settled. " + app.Diagnose(presented));

    private static string[] Reverse(string[] paths) => [.. paths.Reverse()];

    private static string[] CreateImages(string folder)
    {
        TestPng.Write(folder, Names);
        return [.. Names.Select(n => Path.Combine(folder, n))];
    }
}
