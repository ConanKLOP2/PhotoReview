using System.IO;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Windowing;
using PhotoReview.Core;
using PhotoReview.Core.Abstractions;
using PhotoReview.Integration.Tests.Infrastructure;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// Regression: the window placement file of a test graph must resolve under the test data root, never under the user's
/// %LOCALAPPDATA%\PhotoReview. The real file is never read or written here: the assertions compare resolved paths and
/// inspect only the temp root. The shell's close path itself is covered by PhotoReview.Shell.Integration.Tests.
/// </summary>
[Trait("Category", "UI")]
[Collection("GlobalState")]
public sealed class WindowPlacementIsolationTests
{
    [Fact]
    public async Task PlacementSavedThroughTheProductionGraphPaths_LandsUnderTheTestDataRoot()
    {
        using var dataRoot = new DataRootFixture();
        var realFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoReview", "window-placement.json");
        var expected = AppPaths.FromEnvironment().WindowPlacementFile;

        Assert.NotEqual(realFile, expected, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith(dataRoot.Path, expected, StringComparison.OrdinalIgnoreCase);

        string? graphFile = null;
        await StaTestHost.RunAsync(() =>
        {
            // The shell saves its placement to IAppPaths.WindowPlacementFile of this graph.
            using var app = TestAppHost.Create(null);
            graphFile = app.Services.GetRequiredService<IAppPaths>().WindowPlacementFile;
            new JsonWindowPlacementStore().Save(graphFile, new WindowPlacementData(44, 0, 1, -1, -1, -1, -1, 120, 90, 920, 590));
            return Task.CompletedTask;
        });

        Assert.Equal(expected, graphFile, ignoreCase: true);
        Assert.True(File.Exists(expected), "Saving did not write window-placement.json under the test data root.");
    }

    [Fact]
    public void ProcessBootstrap_RedirectsAppPathsIntoATempRoot_EvenWithoutTheFixture()
    {
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoReview");
        var paths = AppPaths.FromEnvironment();
        foreach (var p in new[] { paths.ConfigFile, paths.WindowPlacementFile, paths.PreviewCacheDir, paths.ThumbnailCacheDir, paths.LogFile, paths.JournalFile, paths.SessionsDir })
            Assert.False(p.StartsWith(real, StringComparison.OrdinalIgnoreCase), $"{p} points into the real user data dir.");
    }
}
