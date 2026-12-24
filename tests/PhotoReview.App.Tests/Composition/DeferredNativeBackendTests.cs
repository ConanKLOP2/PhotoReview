using PhotoReview.App.Composition;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Decoding;
using PhotoReview.Imaging.Decoding.Wic;

namespace PhotoReview.App.Tests.Composition;

/// <summary>
/// S1: the default WicDirect + JPEG path must not load turbojpeg.dll / libraw.dll or run their probes; a native backend is probed
/// once, when it is first asked about.
/// </summary>
[Trait("Category", "HotPath")]
public sealed class DeferredNativeBackendTests
{
    private sealed class Probes
    {
        public int TurboJpeg;
        public int LibRaw;
        public List<string> Errors { get; } = [];

        public bool TurboJpegProbe(out string? reason) { TurboJpeg++; reason = "turbojpeg.dll not found"; return false; }

        public bool LibRawProbe(out string? reason) { LibRaw++; reason = "libraw.dll not found"; return false; }
    }

    private static (ImageDecoderFactory Factory, Probes Probes) CreateFactory()
    {
        var probes = new Probes();
        var (providers, availability) = DecoderProviders.CreateDeferred(PhysicalSourceReader.Instance, PixelBufferImageCodec.Instance,
            wpfDecoder: null, isLibRawNeeded: () => true, probes.LibRawProbe, probes.TurboJpegProbe,
            (message, _) => probes.Errors.Add(message), _ => { });
        return (new ImageDecoderFactory(providers, availability: availability), probes);
    }

    [Fact]
    public void Building_TheFactory_AndTheDefaultBackend_RunNoNativeProbe()
    {
        var (factory, probes) = CreateFactory();

        var wic = factory.Create(DecoderBackend.WicDirect);
        _ = factory.Create(DecoderBackend.Wpf);

        Assert.NotNull(wic);
        Assert.Equal(0, probes.TurboJpeg);
        Assert.Equal(0, probes.LibRaw);
        Assert.Empty(probes.Errors);
    }

    [Fact]
    public void IsRegistered_ProbesOnlyThatBackend_OnceAndLogsOnce()
    {
        var (factory, probes) = CreateFactory();

        Assert.False(factory.IsRegistered(DecoderBackend.TurboJpeg));
        Assert.False(factory.IsRegistered(DecoderBackend.TurboJpeg));

        Assert.Equal(1, probes.TurboJpeg);
        Assert.Equal(0, probes.LibRaw);
        Assert.Single(probes.Errors);
        Assert.True(factory.IsRegistered(DecoderBackend.WicDirect));
        Assert.True(factory.IsRegistered(DecoderBackend.Wpf));
    }

    [Fact]
    public void Create_OfAnUnavailableNativeBackend_FallsBackToTheWpfSlot()
    {
        var (factory, probes) = CreateFactory();

        var decoder = factory.Create(DecoderBackend.LibRaw);

        Assert.IsType<WicDirectDecoder>(decoder); // the Wpf slot is served by WicDirect in this build
        Assert.Equal(1, probes.LibRaw);
        Assert.Equal(0, probes.TurboJpeg);
    }

    [Fact]
    public void LazyImageDecoder_BuildsTheRealDecoderOnFirstUseOnly()
    {
        var created = 0;
        var lazy = new LazyImageDecoder(() => { created++; return new NoopDecoder(); });

        Assert.Equal(0, created);
        Assert.False(lazy.IsCreated);

        lazy.ReadInfo("a.cr3");
        lazy.ReadInfo("b.cr3");

        Assert.Equal(1, created);
        Assert.True(lazy.IsCreated);
    }

    [Fact]
    public void CreateRawDecoder_PublicOverload_IsLazy()
    {
        var decoder = ServiceFactories.CreateRawDecoder(new NoopDecoder(), PhysicalSourceReader.Instance, null, PixelBufferImageCodec.Instance);

        var lazy = Assert.IsType<LazyImageDecoder>(decoder);
        Assert.False(lazy.IsCreated); // no libraw.dll probe, preview fallback or no-preview decoder until a RAW is decoded
    }

    private sealed class NoopDecoder : IImageDecoder
    {
        public IDecodedImage Decode(DecodeRequest request) => throw new NotSupportedException();

        public ImageInfo ReadInfo(string path) => default;
    }
}
