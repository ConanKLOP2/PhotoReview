using System.IO;
using PhotoReview.Imaging.LibRaw;
using PhotoReview.Imaging.Tests.Fixtures;

namespace PhotoReview.Imaging.Tests.Raw;

/// <summary>
/// C3: a valid RAW with no embedded JPEG uses the preview fallback (then the full-decode fallback) for every format
/// instead of failing with "No embedded preview".
/// </summary>
// Shares the collection of the other full-decoding LibRaw tests: the full-decode gate is process-wide.
[Collection(LibRawNativeDecodeGate.Name)]
public sealed class RawDecoderNoPreviewFallbackTests
{
    private const string LeicaDng = "Leica - M8 - 8bit 8bit uncompressed (3_2).DNG";

    /// <summary>TIFF whose JPEG tags point at a zero-length range: a well-formed RAW container with no usable preview.</summary>
    private static string WriteRawWithoutPreview(TempRoot temp, string name) =>
        temp.File(name, SyntheticRawBuilder.BuildTiff(littleEndian: true, jpegBytes: []));

    private static byte[] RealJpeg(TempRoot temp, int width, int height)
    {
        var jpegPath = Path.Combine(temp.Path, "thumb.jpg");
        FixtureGenerator.GenerateGradientJpeg(jpegPath, width, height);
        return File.ReadAllBytes(jpegPath);
    }

    [Theory]
    [InlineData("nopreview.dng")]
    [InlineData("nopreview.nef")]
    public void Decode_NoEmbeddedPreviewWithFallback_DecodesTheFallbackThumbnail(string fileName)
    {
        using var temp = new TempRoot("raw-no-preview-fallback");
        var path = WriteRawWithoutPreview(temp, fileName);
        var fallback = new RecordingFallback(RealJpeg(temp, 96, 64));

        var decoded = new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), previewFallback: fallback)
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));

        Assert.Equal(1, fallback.CallCount);
        Assert.Equal(path, fallback.LastPath);
        Assert.Equal((96, 64), (decoded.PixelWidth, decoded.PixelHeight));
    }

    [Fact]
    public void Decode_NoEmbeddedPreviewWithoutAnyFallback_KeepsTheTypedError()
    {
        using var temp = new TempRoot("raw-no-preview-nofallback");
        var path = WriteRawWithoutPreview(temp, "nopreview.dng");

        var ex = Assert.Throws<InvalidDataException>(() =>
            new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance)).Decode(new DecodeRequest(path, DecodeBox.Unbounded)));

        // Not "corrupt": the file is valid, it just carries no JPEG preview, so it gets its own localized sentence.
        Assert.True(PhotoReview.Core.Localization.UserFacingError.IsLocalized(ex));
        Assert.Equal(PhotoReview.Core.Localization.Tr.ImageErrorRawNoPreview, PhotoReview.Core.Localization.UserFacingError.Describe(ex));
    }

    [Fact]
    public void Decode_NoEmbeddedPreviewAndFallbackHasNoJpeg_UsesTheFullDecoder()
    {
        using var temp = new TempRoot("raw-no-preview-fulldecode");
        var path = WriteRawWithoutPreview(temp, "nopreview.dng");
        var full = new RecordingFullDecoder(RealJpeg(temp, 48, 32));
        var fallback = new ThrowingFallback(new NotSupportedException("thumbnail fallback is not enabled for Dng"));

        var decoded = new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), previewFallback: fallback, noPreviewDecoder: full)
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));

        Assert.Equal(1, fallback.CallCount);
        Assert.Equal(1, full.CallCount);
        Assert.Equal((48, 32), (decoded.PixelWidth, decoded.PixelHeight));
    }

    [Fact]
    public void Decode_NoEmbeddedPreviewWithOnlyTheFullDecoder_UsesIt()
    {
        using var temp = new TempRoot("raw-no-preview-fullonly");
        var path = WriteRawWithoutPreview(temp, "nopreview.dng");
        var full = new RecordingFullDecoder(RealJpeg(temp, 48, 32));

        var decoded = new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), noPreviewDecoder: full)
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));

        Assert.Equal(1, full.CallCount);
        Assert.Equal((48, 32), (decoded.PixelWidth, decoded.PixelHeight));
    }

    [Fact]
    public void Decode_EmbeddedPreviewPresent_NeverTouchesTheFallbacks()
    {
        using var temp = new TempRoot("raw-with-preview");
        var jpeg = RealJpeg(temp, 64, 48);
        var path = temp.File("preview.dng", SyntheticRawBuilder.BuildTiff(littleEndian: true, jpegBytes: jpeg));
        var fallback = new RecordingFallback(jpeg);
        var full = new RecordingFullDecoder(jpeg);

        _ = new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), previewFallback: fallback, noPreviewDecoder: full)
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));

        Assert.Equal(0, fallback.CallCount);
        Assert.Equal(0, full.CallCount);
    }

    [Fact]
    public void Decode_EmbeddedPreview_ExposesTheJpegsOwnSizeEvenWhenDownscaledIntoTheBox()
    {
        using var temp = new TempRoot("raw-preview-info");
        var jpeg = RealJpeg(temp, 640, 480);
        var path = temp.File("preview.dng", SyntheticRawBuilder.BuildTiff(littleEndian: true, jpegBytes: jpeg));

        var decoded = new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance))
            .Decode(new DecodeRequest(path, new DecodeBox(160, 120)));

        Assert.True(decoded.PixelWidth < 640, "the box must have downscaled the bitmap");
        var info = Assert.IsAssignableFrom<IRawPreviewInfo>(decoded);
        Assert.Equal((640, 480), (info.EmbeddedPreviewWidth, info.EmbeddedPreviewHeight));
    }

    [Fact]
    public void Decode_FallbackThumbnailJpeg_ExposesItsSizeButTheFullDecodeDoesNot()
    {
        using var temp = new TempRoot("raw-preview-info-fallback");
        var path = WriteRawWithoutPreview(temp, "nopreview.dng");
        var jpeg = RealJpeg(temp, 96, 64);

        var thumb = (IRawPreviewInfo)new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), previewFallback: new RecordingFallback(jpeg))
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));
        Assert.Equal((96, 64), (thumb.EmbeddedPreviewWidth, thumb.EmbeddedPreviewHeight));

        var full = (IRawPreviewInfo)new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), noPreviewDecoder: new RecordingFullDecoder(jpeg))
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));
        Assert.Equal((0, 0), (full.EmbeddedPreviewWidth, full.EmbeddedPreviewHeight)); // pixels are the sensor's, not a preview
    }

    [Fact]
    public void Decode_NoEmbeddedPreviewAndFallbackThumbnailEmpty_FailsWithTypedError()
    {
        using var temp = new TempRoot("raw-no-preview-badthumb");
        var path = WriteRawWithoutPreview(temp, "nopreview.dng");

        Assert.Throws<InvalidDataException>(() =>
            new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), previewFallback: new RecordingFallback([]))
                .Decode(new DecodeRequest(path, DecodeBox.Unbounded)));
    }

    [Fact]
    [Trait("Category", "Native")]
    public void Decode_CorpusLeicaDngWithLibRaw_ProducesAnImage()
    {
        var path = RawCorpus.TryGetFile(LeicaDng);
        if (path is null || !RawCorpus.RequireNative(LibRawAvailability.Probe(out var reason), reason)) return;

        var decoded = new RawDecoder(new WicDirectDecoder(PixelBufferImageCodec.Instance), previewFallback: new LibRawThumbnailFallback(),
                noPreviewDecoder: new LibRawDecoder(PixelBufferImageCodec.Instance))
            .Decode(new DecodeRequest(path, DecodeBox.Unbounded));

        Assert.True(decoded.PixelWidth > 0 && decoded.PixelHeight > 0);
    }

    private sealed class RecordingFallback(byte[] thumbnail) : IRawPreviewFallback
    {
        public int CallCount { get; private set; }
        public string? LastPath { get; private set; }

        public ReadOnlyMemory<byte> ReadJpegThumbnail(string path, RawFormat format)
        {
            CallCount++;
            LastPath = path;
            return thumbnail;
        }
    }

    private sealed class ThrowingFallback(Exception error) : IRawPreviewFallback
    {
        public int CallCount { get; private set; }

        public ReadOnlyMemory<byte> ReadJpegThumbnail(string path, RawFormat format)
        {
            CallCount++;
            throw error;
        }
    }

    /// <summary>Stands in for LibRaw's full decode: returns the image decoded from a prepared JPEG.</summary>
    private sealed class RecordingFullDecoder(byte[] jpeg) : IImageDecoder
    {
        public int CallCount { get; private set; }

        public IDecodedImage Decode(DecodeRequest request)
        {
            CallCount++;
            return new WicDirectDecoder(PixelBufferImageCodec.Instance).Decode(request with { Bytes = jpeg });
        }

        public ImageInfo ReadInfo(string path) => throw new NotSupportedException();
    }

    private sealed class LibRawThumbnailFallback : IRawPreviewFallback
    {
        public ReadOnlyMemory<byte> ReadJpegThumbnail(string path, RawFormat format) => LibRawDecoder.ReadJpegThumbnail(path);
    }
}
