using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.IO;

namespace PhotoReview.Core.Tests.IO;

/// <summary>
/// The by-name folder listing (S3): same entries, paths and stats as the FileInfo listing, but an excluded entry
/// allocates no FileInfo and no path string.
/// </summary>
public sealed class PhysicalFileSystemByNameListingTests : IDisposable
{
    private readonly TempRoot _root = new("by-name-listing");

    public void Dispose() => _root.Dispose();

    private static bool IsImageName(ReadOnlySpan<char> name) => ImageFileTypes.IsSupported(name, rawEnabled: true, webpHeicEnabled: false);

    [Fact]
    public void ByName_ReturnsTheSamePathsAndStatsAsTheFileInfoListing()
    {
        foreach (var name in new[] { "b.JPG", "a.jpg", "c.txt", "d.cr3", "e.xmp", "f.png" }) _root.File(name, 1, 2, 3, 4);
        _root.Dir("sub.jpg"); // a directory with an image-like name is never listed
        File.SetAttributes(_root.File("hidden.jpg", 9), FileAttributes.Hidden);
        var fs = new PhysicalFileSystem();

        var byName = fs.EnumerateFilesWithStatByName(_root.Path, IsImageName, _ => { }).OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
        var viaPath = fs.EnumerateFilesWithStat(_root.Path, p => IsImageName(Path.GetFileName(p.AsSpan())), _ => { }).OrderBy(e => e.Path, StringComparer.Ordinal).ToList();

        Assert.Equal(5, byName.Count);
        Assert.Equal(viaPath.Select(e => e.Path), byName.Select(e => e.Path));
        Assert.Equal(viaPath.Select(e => e.Stat), byName.Select(e => e.Stat));
        Assert.Contains(byName, e => e.Path.EndsWith("hidden.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public void ByName_FilterReceivesBareNamesOnly_AndIsCalledOncePerFile()
    {
        foreach (var name in new[] { "a.jpg", "b.txt", "c.png" }) _root.File(name, 1);
        _root.Dir("folder");
        var seen = new List<string>();
        var fs = new PhysicalFileSystem();

        _ = fs.EnumerateFilesWithStatByName(_root.Path, name => { seen.Add(name.ToString()); return true; }, _ => { }).ToList();

        Assert.Equal(["a.jpg", "b.txt", "c.png"], seen.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void ByName_MissingDirectory_Throws()
    {
        var fs = new PhysicalFileSystem();

        Assert.ThrowsAny<IOException>(() => fs.EnumerateFilesWithStatByName(_root.Combine("nope"), _ => true, _ => { }).ToList());
    }

    [Fact]
    public void ByName_ManySidecars_AllocatesFarLessThanTheFileInfoListing()
    {
        for (var i = 0; i < 600; i++)
        {
            File.WriteAllBytes(_root.Combine($"IMG_{i:D5}.jpg"), [1]);
            File.WriteAllBytes(_root.Combine($"IMG_{i:D5}.dop"), [1]);
            File.WriteAllBytes(_root.Combine($"IMG_{i:D5}.pp3"), [1]);
            File.WriteAllBytes(_root.Combine($"IMG_{i:D5}.mov"), [1]);
        }

        var fs = new PhysicalFileSystem();
        long Measure(Func<int> run)
        {
            run(); // warm up
            var before = GC.GetAllocatedBytesForCurrentThread();
            var count = run();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(600, count);
            return allocated;
        }

        var viaPath = Measure(() => fs.EnumerateFilesWithStat(_root.Path, p => IsImageName(Path.GetFileName(p.AsSpan())), _ => { }).Count());
        var byName = Measure(() => fs.EnumerateFilesWithStatByName(_root.Path, IsImageName, _ => { }).Count());

        Assert.True(byName < viaPath / 2, $"by-name {byName} B vs path {viaPath} B");
    }
}
