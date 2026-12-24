using System.IO;

namespace PhotoReview.Imaging.Tests.Caching;

/// <summary>IMG-DISK-PRUNE-SCAN: a cache sitting at its quota must not rescan the directory on every write.</summary>
[Trait("Category", "HotPath")]
public sealed class DiskCacheStoreLowWaterTests : IDisposable
{
    private readonly TempRoot _root = new("DiskCacheLowWater");

    public void Dispose() => _root.Dispose();

    [Fact(DisplayName = "Writes into a cache at its quota cause a handful of full scans, not one per write")]
    public async Task WritesAtQuota_DoNotScanPerWrite()
    {
        var dir = _root.Dir("full");
        const int size = 100;
        for (var i = 0; i < 100; i++)
        {
            var p = Path.Combine(dir, $"seed{i:D3}.pv4");
            File.WriteAllBytes(p, new byte[size]);
            File.SetLastAccessTimeUtc(p, DateTime.UtcNow.AddHours(-1).AddSeconds(i));
        }
        var store = new DiskCacheStore(dir, "*.pv4", maxBytes: 100 * size);
        store.SchedulePrune();
        Assert.True(await store.WaitForPruneAsync(TimeSpan.FromSeconds(10)));
        var scansBefore = store.FullScanCount;

        for (var i = 0; i < 50; i++)
        {
            var p = Path.Combine(dir, $"new{i:D3}.pv4");
            File.WriteAllBytes(p, new byte[size]);
            store.NoteWritten(p);
            store.SchedulePrune();
            Assert.True(await store.WaitForPruneAsync(TimeSpan.FromSeconds(10)));
        }

        var scans = store.FullScanCount - scansBefore;
        Assert.True(scans <= 5, $"{scans} full scans for 50 writes at the quota");
        Assert.True(Directory.EnumerateFiles(dir, "*.pv4").Sum(f => new FileInfo(f).Length) <= 100 * size);
    }

    [Fact(DisplayName = "An over-quota prune deletes down to the low-water mark, a within-quota one deletes nothing")]
    public void Prune_GoesBelowQuota_OnlyWhenOver()
    {
        var dir = _root.Dir("lw");
        for (var i = 0; i < 10; i++)
        {
            var p = Path.Combine(dir, $"{i}.pv4");
            File.WriteAllBytes(p, new byte[100]);
            File.SetLastAccessTimeUtc(p, DateTime.UtcNow.AddHours(-i));
        }
        Assert.Equal(1000, DiskCacheStore.PruneDirectory(dir, "*.pv4", 1000, null, DiskCacheStore.PruneLowWaterBytes(1000)));
        Assert.Equal(800, DiskCacheStore.PruneDirectory(dir, "*.pv4", 950, null, DiskCacheStore.PruneLowWaterBytes(950)));
        Assert.Equal(8, Directory.GetFiles(dir).Length);
    }
}
