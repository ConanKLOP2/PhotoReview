using System.IO;
using PhotoReview.App.Windowing;

namespace PhotoReview.App.Tests.Windowing;

/// <summary>
/// The window placement file is best effort: a damaged or missing file yields no placement, and a save that cannot be done fails
/// without leaving partial files behind (the host logs the failure).
/// </summary>
public sealed class JsonWindowPlacementStoreFailureTests
{
    private static readonly WindowPlacementData Sample = new(44, 0, 1, 0, 0, 0, 0, 100, 100, 600, 450);

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    public void Read_ADamagedPlacementFile_ReturnsNullWithoutThrowingOrRewritingIt(string content)
    {
        using var root = new TempRoot("placement-bad");
        var damaged = root.Combine("damaged.json");
        File.WriteAllText(damaged, content);

        Assert.Null(new JsonWindowPlacementStore().Read(damaged));
        Assert.Equal(content, File.ReadAllText(damaged));
    }

    [Fact]
    public void Read_AMissingPlacementFile_ReturnsNull()
    {
        using var root = new TempRoot("placement-missing");

        Assert.Null(new JsonWindowPlacementStore().Read(root.Combine("never-written.json")));
    }

    [Fact]
    public void Save_WhenTheFolderCannotBeCreated_ThrowsAndWritesNothing()
    {
        using var root = new TempRoot("placement-unwritable");
        var blocker = root.File("not-a-folder.txt", 1);
        var path = Path.Combine(blocker, "sub", "placement.json"); // a directory cannot be created below a file

        var error = Record.Exception(() => new JsonWindowPlacementStore().Save(path, Sample));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "no exception");
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.Combine(blocker, "sub")));
        Assert.Equal([blocker], Directory.GetFileSystemEntries(root.Path));
    }

    [Fact]
    public void Save_WhenThePlacementFileIsAFolder_KeepsTheFolderAndLeavesNoTempFile()
    {
        using var root = new TempRoot("placement-dir");
        var path = root.Dir("placement.json"); // the target name is taken by a directory, so the final move fails

        var error = Record.Exception(() => new JsonWindowPlacementStore().Save(path, Sample));

        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "no exception");
        Assert.True(Directory.Exists(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(root.Path)); // the *.tmp from the failed write is cleaned up
    }
}
