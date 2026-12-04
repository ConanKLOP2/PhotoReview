using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Metadata;
using PhotoReview.Imaging.Pixels;
using PhotoReview.TestSupport.Windows;

namespace PhotoReview.Imaging.Tests;

/// <summary>
/// Test-side bridge between WPF bitmaps (used to author fixtures and to inspect pixels) and the shipping platform image, a
/// <see cref="PixelBuffer"/>.
/// </summary>
internal static class TestBitmaps
{
    /// <summary>True when the bitmap's format (or palette) can carry transparency.</summary>
    public static bool CanCarryAlpha(BitmapSource bitmap)
    {
        var format = bitmap.Format;
        if (format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64
            || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float)
            return true;
        if (format == PixelFormats.Indexed1 || format == PixelFormats.Indexed2 || format == PixelFormats.Indexed4 || format == PixelFormats.Indexed8)
            return bitmap.Palette?.Colors.Any(c => c.A < 255) == true;
        return false;
    }

    /// <summary>A new owned buffer with the bitmap's pixels: Pbgra32 when the source can carry alpha, Bgr32 otherwise.</summary>
    public static PixelBuffer ToPixels(BitmapSource bitmap) =>
        PixelAssert.FromBitmapSource(bitmap, CanCarryAlpha(bitmap) ? PixelLayout.Pbgra32 : PixelLayout.Bgr32);

    /// <summary>A decoded image holding a <see cref="PixelBuffer"/> copy of <paramref name="source"/>, for fake decoders and cache writers.</summary>
    public static DecodedImage Decoded(BitmapSource source, bool downscaled = false, int orientation = 1,
        DecoderBackend actualBackend = DecoderBackend.Wpf, int originalWidth = 0, int originalHeight = 0, ExifSummary? exif = null)
    {
        var pixels = ToPixels(source);
        return new DecodedImage(pixels, pixels.Width, pixels.Height, pixels.ByteCount, downscaled, orientation, actualBackend,
            originalWidth, originalHeight, exif);
    }

    /// <summary>A frozen BitmapSource copy of a decoded image's <see cref="PixelBuffer"/> (fails when the platform image is anything else).</summary>
    public static BitmapSource ToBitmap(this IDecodedImage image) =>
        PixelAssert.ToBitmapSource(Assert.IsType<PixelBuffer>(image.PlatformImage));
}
