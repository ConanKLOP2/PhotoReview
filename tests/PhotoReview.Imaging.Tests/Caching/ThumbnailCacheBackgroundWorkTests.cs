using System.IO;

namespace PhotoReview.Imaging.Tests.Caching;

/// <summary>BG-03 (skip the embedded-thumbnail read of a superseded navigation) and BG-08 (no disk probe for a branch nothing writes).</summary>
[Trait("Category", "HotPath")]
public sealed class ThumbnailCacheBackgroundWorkTests : IDisposable
{
    private readonly PhotoReview.TestSupport.TempRoot _root = new("ThumbBgWork");

    public void Dispose() => _root.Dispose();

    private string Source(string name)
    {
        var path = _root.Combine(name);
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        return path;
    }

    [Fact(DisplayName = "BG-03: a load whose navigation was superseded before its start delay elapsed reads nothing and caches nothing")]
    public async Task SupersededBeforeStart_ReadsNothing()
    {
        var reads = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _root.Dir("d1"),
            embeddedThumbnailReader: (_, _) => { Interlocked.Increment(ref reads); return Task.FromResult<IDecodedImage?>(null); });
        var sources = Enumerable.Range(0, 10).Select(i => Source($"s{i}.jpg")).ToArray();
        var tokens = sources.Select(_ => new CancellationTokenSource()).ToArray();

        // A key-held burst: each image asks for its thumbnail with a (very long) start delay and is superseded by the next press.
        var pending = new List<Task<IDecodedImage?>>();
        for (var i = 0; i < sources.Length; i++)
        {
            pending.Add(cache.GetAsync(sources[i], null, TimeSpan.FromHours(1), tokens[i].Token, CancellationToken.None));
            if (i > 0) await tokens[i - 1].CancelAsync();
        }

        for (var i = 0; i < sources.Length - 1; i++)
        {
            Assert.Null(await pending[i].WaitAsync(TimeSpan.FromSeconds(10)));
        }

        Assert.Equal(0, Volatile.Read(ref reads));   // was one read per image passed over
        await tokens[^1].CancelAsync();
        Assert.Null(await pending[^1].WaitAsync(TimeSpan.FromSeconds(10)));
        foreach (var t in tokens) t.Dispose();
    }

    [Fact(DisplayName = "BG-03: the image the user stops on is still read")]
    public async Task NotSuperseded_IsStillRead()
    {
        var reads = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _root.Dir("d2"),
            embeddedThumbnailReader: (_, _) => { Interlocked.Increment(ref reads); return Task.FromResult<IDecodedImage?>(null); });
        using var live = new CancellationTokenSource();

        await cache.GetAsync(Source("stay.jpg"), null, TimeSpan.FromMilliseconds(1), live.Token, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await cache.GetAsync(Source("stay0.jpg"), null, TimeSpan.Zero, live.Token, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, Volatile.Read(ref reads));
    }

    [Fact(DisplayName = "BG-08: with no .png in the thumbnail directory at start-up a RAM miss never probes the disk")]
    public async Task EmptyDirectory_NoDiskProbePerMiss()
    {
        var probes = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, _root.Dir("d3"),
            embeddedThumbnailReader: (_, _) => Task.FromResult<IDecodedImage?>(null));
        await cache.StartupCleanup.WaitAsync(TimeSpan.FromSeconds(10));
        cache.DiskEntryExists = _ => { Interlocked.Increment(ref probes); return false; };

        for (var i = 0; i < 5; i++) await cache.GetAsync(Source($"m{i}.jpg"), null).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, Volatile.Read(ref probes));   // was one File.Exists per miss
    }

    [Fact(DisplayName = "BG-08: a legacy .png already in the thumbnail directory keeps the disk probe")]
    public async Task LegacyPng_KeepsDiskProbe()
    {
        var dir = _root.Dir("d4");
        File.WriteAllBytes(Path.Combine(dir, "legacy.png"), [1]);
        var probes = 0;
        using var cache = new ThumbnailCache(PixelBufferImageCodec.Instance, dir,
            embeddedThumbnailReader: (_, _) => Task.FromResult<IDecodedImage?>(null));
        await cache.StartupCleanup.WaitAsync(TimeSpan.FromSeconds(10));
        cache.DiskEntryExists = _ => { Interlocked.Increment(ref probes); return false; };

        for (var i = 0; i < 3; i++) await cache.GetAsync(Source($"n{i}.jpg"), null).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, Volatile.Read(ref probes));
    }
}
