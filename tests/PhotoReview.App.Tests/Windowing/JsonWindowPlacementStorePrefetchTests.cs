using System.IO;
using PhotoReview.App.Windowing;

namespace PhotoReview.App.Tests.Windowing;

/// <summary>
/// P-1 startup: <see cref="JsonWindowPlacementStore.Prefetch"/> reads the placement file on the thread pool and the startup path
/// takes that result exactly once, for the same path only, falling back to a fresh read. The prefetched value is told apart from a
/// fresh read by rewriting the file after the prefetch finished.
/// </summary>
public sealed class JsonWindowPlacementStorePrefetchTests
{
    private const int ShowNormal = 1;
    private const int ShowMaximized = 3;

    private readonly JsonWindowPlacementStore _store = new();

    private string WritePlacement(TempRoot root, string fileName, int showCommand)
    {
        var path = root.Combine(fileName);
        _store.Save(path, new WindowPlacementData(44, 0, showCommand, 0, 0, 0, 0, 100, 100, 600, 450));
        return path;
    }

    /// <summary>What the startup path does (ShellStartup.ReadPlacement): the prefetched value, else a fresh read.</summary>
    private int? ShowCommandAtStartup(string path) =>
        (_store.TakePrefetched(path) ?? JsonWindowPlacementStore.ReadRaw(path))?.ShowCommand;

    [Fact(DisplayName = "A prefetched placement is used by the next startup read, once; the one after reads the file again")]
    public async Task Startup_AfterPrefetch_UsesPrefetchedPlacementExactlyOnce()
    {
        using var root = new TempRoot("placement-prefetch");
        var path = WritePlacement(root, "placement.json", ShowMaximized);
        var prefetched = await _store.Prefetch(path);
        Assert.Equal(ShowMaximized, prefetched!.ShowCommand);
        WritePlacement(root, "placement.json", ShowNormal); // the file no longer says what was prefetched

        Assert.Equal(ShowMaximized, ShowCommandAtStartup(path)); // prefetched value, not the Normal on disk
        Assert.Equal(ShowNormal, ShowCommandAtStartup(path)); // read from the file after the prefetch was used up
    }

    [Fact(DisplayName = "A prefetch of another path is not used for a different file, and stays available for its own path")]
    public async Task Startup_PrefetchOfAnotherPath_IsIgnoredButKept()
    {
        using var root = new TempRoot("placement-prefetch");
        var prefetchedPath = WritePlacement(root, "prefetched.json", ShowMaximized);
        var otherPath = WritePlacement(root, "other.json", ShowNormal);
        await _store.Prefetch(prefetchedPath);
        WritePlacement(root, "prefetched.json", ShowNormal);

        Assert.Equal(ShowNormal, ShowCommandAtStartup(otherPath)); // must read other.json, not take the foreign prefetch
        Assert.Equal(ShowMaximized, ShowCommandAtStartup(prefetchedPath)); // the prefetch is still there for its own path
    }

    [Fact(DisplayName = "The prefetch is matched to the path ignoring case, like the file system")]
    public async Task Startup_PrefetchedPathDifferingOnlyByCase_IsUsed()
    {
        using var root = new TempRoot("placement-prefetch");
        var path = WritePlacement(root, "placement.json", ShowMaximized);
        await _store.Prefetch(path);
        WritePlacement(root, "placement.json", ShowNormal);

        Assert.Equal(ShowMaximized, ShowCommandAtStartup(path.ToUpperInvariant()));
    }

    [Fact(DisplayName = "A prefetch of a missing file leaves the startup read to find nothing")]
    public async Task Startup_PrefetchOfMissingFile_FindsNothing()
    {
        using var root = new TempRoot("placement-prefetch");
        var path = Path.Combine(root.Path, "never-written.json");

        Assert.Null(await _store.Prefetch(path));
        Assert.Null(ShowCommandAtStartup(path));
    }
}
