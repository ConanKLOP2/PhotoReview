using System.Globalization;
using System.IO;
using System.Text;
using PhotoReview.Imaging.Pixels;
using PhotoReview.TestSupport.Windows;

namespace PhotoReview.Imaging.Tests.Pixels;

/// <summary>
/// WP-05, run by hand (Category=Manual, never in CI): fine-scale difference of TurboJPEG + WIC Fant against WPF's own decode on
/// real photos.
/// Env: PHOTOREVIEW_WP05_OUT (result file, required), PHOTOREVIEW_WP05_FILES (';'-separated JPEGs).
/// </summary>
[Trait("Category", "Manual")]
public sealed class TurboJpegWp05ManualTests
{
    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    private static TurboJpeg.TurboJpegDecoder? NewPixelDecoder()
    {
        var ctor = typeof(TurboJpeg.TurboJpegDecoder).GetConstructor([typeof(IPlatformImageCodec)]);
        return ctor?.Invoke([PixelBufferImageCodec.Instance]) as TurboJpeg.TurboJpegDecoder;
    }

    private static void Append(string text) => File.AppendAllText(Env("PHOTOREVIEW_WP05_OUT")!, text + Environment.NewLine, Encoding.UTF8);

    [Fact]
    public void FineScale_AreaFilter_VsWicFant_RealPhotos()
    {
        if (Env("PHOTOREVIEW_WP05_OUT") is null || Env("PHOTOREVIEW_WP05_FILES") is not { } files) return;
        var pixelDecoder = NewPixelDecoder();
        if (pixelDecoder is null) return;
        Append("# fine-scale: file | source | target width | size | MAE | PSNR dB");
        foreach (var path in files.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var target in new[] { 1920, 1280, 800, 400, 150 })
            {
                var request = new DecodeRequest(path, TargetWidth: target, ApplyOrientation: true);
                var expected = WpfReference.Decode(request); // WPF's own JPEG decoder and scaler
                var actual = pixelDecoder.Decode(request);
                var buffer = (PixelBuffer)actual.PlatformImage;
                using var reference = PixelAssert.FromBitmapSource(expected.Bitmap, PixelLayout.Bgr32);
                var same = (expected.PixelWidth, expected.PixelHeight) == (buffer.Width, buffer.Height);
                var mae = same ? PixelAssert.MeanAbsoluteError(reference, buffer) : double.NaN;
                var psnr = same ? PixelAssert.Psnr(reference, buffer) : double.NaN;
                Append(string.Create(CultureInfo.InvariantCulture,
                    $"{Path.GetFileName(path)} | {actual.OriginalWidth}x{actual.OriginalHeight} | {target} | {buffer.Width}x{buffer.Height} (wic {expected.PixelWidth}x{expected.PixelHeight}) | {mae:F3} | {psnr:F1}"));
                buffer.Dispose();
            }
        }
    }
}
