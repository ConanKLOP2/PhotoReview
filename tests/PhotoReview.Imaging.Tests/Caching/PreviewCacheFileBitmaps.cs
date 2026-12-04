using System.Windows.Media.Imaging;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Metadata;
using PhotoReview.TestSupport.Windows;

namespace PhotoReview.Imaging.Tests.Caching;

/// <summary>
/// Test bridge keeping a BitmapSource-shaped API for the cache tests written before WP-04: converts to and from
/// <see cref="Pixels.PixelBuffer"/> and calls the <see cref="PreviewCacheFile"/> API directly, so every check (alpha Q-R7,
/// orientation, header) is still the product's.
/// </summary>
internal static class PreviewCacheFileBitmaps
{
    public readonly record struct ReadResult(BitmapSource Bitmap, DecoderBackend ActualBackend, int Orientation, long FileBytes, int OriginalWidth,
        int OriginalHeight, ExifSummary? Exif = null);

    public static async Task WriteAtomicallyAsync(BitmapSource bitmap, DecoderBackend actualBackend, int orientation, int originalWidth,
        int originalHeight, string cachePath, bool opacityVerified = false, ExifSummary? exif = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        using var pixels = TestBitmaps.ToPixels(bitmap);
        await PreviewCacheFile.WriteAtomicallyAsync(pixels, actualBackend, orientation, originalWidth, originalHeight, cachePath,
            opacityVerified, exif, cancellationToken).ConfigureAwait(false);
    }

    public static ReadResult Read(string cachePath)
    {
        var entry = PreviewCacheFile.Read(cachePath);
        using var pixels = entry.Pixels;
        var bitmap = PixelAssert.ToBitmapSource(pixels);
        return new ReadResult(bitmap, entry.ActualBackend, entry.Orientation, entry.FileBytes, entry.OriginalWidth, entry.OriginalHeight, entry.Exif);
    }
}
