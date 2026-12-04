using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoReview.Imaging.Pixels;
using PhotoReview.Imaging.Tests.Fixtures;
using PhotoReview.Imaging.TurboJpeg.Native;

namespace PhotoReview.Imaging.Tests.Decoding;

/// <summary>
/// Decoders must hand the UI thread render-native, fully materialized pixels:
/// Bgr32 for opaque JPEG, premultiplied Pbgra32 for alpha.
/// </summary>
[Trait("Category", "HotPath")]
public sealed class DecoderOutputFormatTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), "PhotoReview-DecoderOutputFormatTests-" + Guid.NewGuid().ToString("N"));

    public DecoderOutputFormatTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData(0, (ushort)1)]
    [InlineData(40, (ushort)1)]
    [InlineData(0, (ushort)6)]
    [InlineData(40, (ushort)6)]
    public void WicDirectJpegOutputsMaterializedBgr32(int targetWidth, ushort orientation)
    {
        var path = FixtureGenerator.GenerateJpegWithOrientation(
            Path.Combine(_tempDir, $"wic-{targetWidth}-{orientation}.jpg"), 64, 48, orientation);

        var decoded = new WicDirectDecoder(PixelBufferImageCodec.Instance).Decode(new DecodeRequest(path, targetWidth));

        AssertMaterialized(decoded, PixelLayout.Bgr32);
    }

    [Fact]
    public void WicDirectPngWithAlphaOutputsPremultipliedPbgra32()
    {
        var path = Path.Combine(_tempDir, "alpha.png");
        const int width = 16;
        const int height = 8;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 200;     // B
            pixels[i + 1] = 100; // G
            pixels[i + 2] = 40;  // R
            pixels[i + 3] = 128; // A (half transparent)
        }

        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        FixtureGenerator.SavePng(source, path, is32Bit: true);

        var decoded = new WicDirectDecoder(PixelBufferImageCodec.Instance).Decode(new DecodeRequest(path, 0));
        var buffer = AssertMaterialized(decoded, PixelLayout.Pbgra32);

        var first = buffer.GetRow(0)[..4].ToArray();
        Assert.Equal(128, first[3]);
        Assert.InRange(first[0], 99, 101); // 200 * 128/255, premultiplied
        Assert.InRange(first[1], 49, 51);
        Assert.InRange(first[2], 19, 21);
    }

    [Theory]
    [InlineData(0, (ushort)1)]
    [InlineData(40, (ushort)1)]
    [InlineData(0, (ushort)6)]
    [InlineData(40, (ushort)6)]
    [InlineData(40, (ushort)5)]
    public void TurboJpegOutputsMaterializedBgr32(int targetWidth, ushort orientation)
    {
        var path = FixtureGenerator.GenerateJpegWithOrientation(
            Path.Combine(_tempDir, $"turbo-{targetWidth}-{orientation}.jpg"), 64, 48, orientation);

        var decoded = new TurboJpegDecoder(PixelBufferImageCodec.Instance).Decode(new DecodeRequest(path, targetWidth));

        // Scale + rotation run on the worker; the result is Bgr32 (opaque) or Pbgra32 if WIC's
        // scaler chose a premultiplied intermediate - both render without conversion.
        var layout = Assert.IsType<PixelBuffer>(decoded.PlatformImage).Layout;
        Assert.True(layout is PixelLayout.Bgr32 or PixelLayout.Pbgra32, $"Unexpected layout {layout}");
        AssertMaterialized(decoded, layout);

        bool transposed = orientation is >= 5 and <= 8;
        int expectedWidth = targetWidth > 0 ? targetWidth : (transposed ? 48 : 64);
        Assert.Equal(expectedWidth, decoded.PixelWidth);
    }

    [Theory]
    [InlineData(6000, 4000, 2190, 1460, 3, 8)] // 2250x1500: smallest eighth still >= target
    [InlineData(6000, 4000, 3000, 2000, 1, 2)] // exact half
    [InlineData(6000, 4000, 2251, 1501, 1, 2)] // just above 3/8
    [InlineData(6000, 4000, 1500, 1000, 1, 4)]
    [InlineData(6000, 4000, 700, 466, 1, 8)]
    [InlineData(6000, 4000, 5999, 3999, 1, 1)] // nothing smaller covers the target
    [InlineData(4000, 6000, 1460, 2190, 3, 8)] // portrait
    public void TurboJpegSelectsSmallestScalingFactorCoveringTarget(
        int origW, int origH, int targetW, int targetH, int expectedNum, int expectedDenom)
    {
        var factor = TurboJpegDecoder.SelectScalingFactor(origW, origH, targetW, targetH);

        Assert.Equal(new TjScalingFactor(expectedNum, expectedDenom), factor);
        long scaledW = ((long)origW * factor.Num + factor.Denom - 1) / factor.Denom;
        long scaledH = ((long)origH * factor.Num + factor.Denom - 1) / factor.Denom;
        Assert.True(scaledW >= targetW && scaledH >= targetH, "Scaled decode must never undershoot the target.");
    }

    /// <summary>The platform image is a finished pixel buffer of the expected layout, sized like the decoded image.</summary>
    private static PixelBuffer AssertMaterialized(IDecodedImage decoded, PixelLayout expectedLayout)
    {
        var pixels = Assert.IsType<PixelBuffer>(decoded.PlatformImage);
        Assert.Equal(expectedLayout, pixels.Layout);
        Assert.Equal((decoded.PixelWidth, decoded.PixelHeight), (pixels.Width, pixels.Height));
        Assert.Equal((long)pixels.Width * pixels.Height * 4, decoded.EstimatedBytes);
        return pixels;
    }
}
