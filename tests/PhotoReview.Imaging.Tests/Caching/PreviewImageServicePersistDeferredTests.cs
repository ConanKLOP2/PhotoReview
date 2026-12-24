using System.IO;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Imaging.Tests.Fixtures;

namespace PhotoReview.Imaging.Tests.Caching;

/// <summary>IMG-PERSIST-PRIORITY-DROP: previews that arrive while the persist queue is full are written later, not dropped.</summary>
[Trait("Category", "HotPath")]
public sealed class PreviewImageServicePersistDeferredTests : IDisposable
{
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(60);
    private readonly TempRoot _root = new("PersistDeferred");

    public void Dispose() => _root.Dispose();

    [Fact(DisplayName = "A burst larger than the persist queue still ends with every preview on disk")]
    public async Task Burst_LargerThanQueue_IsFullyPersisted()
    {
        const int count = 60; // queue capacity 16 + 2 workers parked in the hook: the rest used to be dropped
        var src = _root.Dir("src");
        var paths = Enumerable.Range(0, count)
            .Select(i => FixtureGenerator.GenerateGradientJpeg(Path.Combine(src, $"p{i:D3}.jpg"), 400, 300)).ToArray();
        var dir = _root.Dir("cache");
        var service = new PreviewImageService(new ReviewMetrics(), () => false, () => new DecodeBox(64, 64), PixelBufferImageCodec.Instance,
            capacityBytes: 256L * 1024 * 1024, diskCacheDirectory: dir);
        using var release = new ManualResetEventSlim(false);
        var timedOut = false;
        service.AfterPersistWriteForTests = () => { if (!release.Wait(GateTimeout)) timedOut = true; };
        try
        {
            foreach (var path in paths) await service.GetPreviewAsync(path);

            release.Set();
            await service.ShutdownPersistWorkersAsync();

            Assert.False(timedOut);
            Assert.Equal(count, Directory.EnumerateFiles(dir, "*.pv4").Count());
        }
        finally
        {
            release.Set();
            await service.ShutdownPersistWorkersAsync();
            await service.WaitForPruneAsync(TimeSpan.FromSeconds(10));
        }
    }
}
