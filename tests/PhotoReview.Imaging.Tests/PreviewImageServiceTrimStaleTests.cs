using System.IO;
using PhotoReview.Core.Catalog;
using PhotoReview.Core.Diagnostics;

namespace PhotoReview.Imaging.Tests;

/// <summary>IMG-STALE-CACHE-FILL: <see cref="PreviewImageService.TrimStaleCache"/> frees previews of other folders and boxes only.</summary>
[Trait("Category", "Slow")]
public sealed class PreviewImageServiceTrimStaleTests : IDisposable
{
    private readonly TempRoot _root = new("trim-stale");
    private readonly List<PreviewImageService> _services = [];

    public void Dispose()
    {
        foreach (var s in _services) s.ShutdownPersistWorkersAsync().GetAwaiter().GetResult();
        _root.Dispose();
    }

    [Fact(DisplayName = "Trim drops the previews of another folder and of another decode box, keeps the open folder at the current box")]
    public async Task Trim_DropsOtherFolderAndOtherBox()
    {
        var box = new DecodeBox(512, 512);
        var service = new PreviewImageService(new ReviewMetrics(), () => false, () => box, PixelBufferImageCodec.Instance,
            capacityBytes: 64L * 1024 * 1024, diskCacheDirectory: _root.Dir("disk"), disableDiskCacheOverride: true);
        _services.Add(service);
        var oldFolder = Write("old", "a.png");
        var open1 = Write("open", "b.png");
        var open2 = Write("open", "c.png");

        await service.GetPreviewAsync(oldFolder);
        await service.GetPreviewAsync(open1);
        box = new DecodeBox(256, 256);
        await service.GetPreviewAsync(open2); // open1 now holds a preview of the previous box
        await service.GetPreviewAsync(open1);
        Assert.Equal(4, service.CacheCount);

        var catalog = new[] { new CatalogEntry(open1), new CatalogEntry(open2) };
        var before = service.CacheBytes;
        var freed = service.TrimStaleCache(catalog, box);

        Assert.Equal(2, service.CacheCount);
        Assert.Equal(before - service.CacheBytes, freed);
        Assert.True(freed > 0);
        Assert.True(service.TryGetCachedPreview(service.GetCurrentCacheKey(open1), out _));
        Assert.True(service.TryGetCachedPreview(service.GetCurrentCacheKey(open2), out _));
        Assert.False(service.TryGetCachedPreview(service.GetCurrentCacheKey(oldFolder), out _));
    }

    private string Write(string dir, string name)
    {
        var path = Path.Combine(_root.Dir(dir), name);
        File.WriteAllBytes(path, TestImages.PreviewPng);
        return path;
    }
}
