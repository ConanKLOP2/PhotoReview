using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoReview.Imaging.Metadata;

namespace PhotoReview.Imaging.Tests;

/// <summary>
/// An independent reference for the parity tests, built only on WPF's managed imaging (BitmapDecoder, BitmapImage,
/// BitmapMetadata, TransformedBitmap): a different decode path from the product's WIC COM and TurboJPEG decoders.
/// </summary>
internal static class WpfReference
{
    /// <summary>EXIF orientation 1..8 from WPF's metadata queries; 1 when absent, unreadable or out of range.</summary>
    public static int ReadOrientation(BitmapMetadata? metadata)
    {
        if (metadata is null) return 1;
        foreach (var query in new[] { ExifOrientation.ExifOrientationQuery, ExifOrientation.WindowsOrientationQuery })
        {
            var value = ExifQueryInterpreter.AsInteger(Query(metadata, query));
            if (value is >= 1 and <= 8) return (int)value;
        }

        return 1;
    }

    /// <summary>The photo-information EXIF fields from WPF's metadata queries (JPEG and TIFF).</summary>
    public static ExifSummary? ReadExif(BitmapMetadata? metadata)
    {
        if (metadata is null) return null;
        var root = metadata.Format switch
        {
            "jpg" => ExifQueryInterpreter.JpegIfdRoot,
            "tiff" => ExifQueryInterpreter.TiffIfdRoot,
            _ => null,
        };
        return root is null ? null : ExifQueryInterpreter.Read(query => Query(metadata, query), root);
    }

    /// <summary>Rotates/flips with WPF's TransformedBitmap and copies the result into a frozen in-memory bitmap.</summary>
    public static BitmapSource ApplyOrientation(BitmapSource source, int orientation)
    {
        if (orientation is <= 1 or > 8)
        {
            if (!source.IsFrozen) source.Freeze();
            return source;
        }

        Transform transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => Group(new ScaleTransform(-1, 1), new RotateTransform(270)),
            6 => new RotateTransform(90),
            7 => Group(new ScaleTransform(-1, 1), new RotateTransform(90)),
            _ => new RotateTransform(270),
        };
        var transformed = new TransformedBitmap(source, transform);
        var stride = (((transformed.PixelWidth * transformed.Format.BitsPerPixel) + 7) / 8 + 3) & ~3;
        var bytes = new byte[stride * transformed.PixelHeight];
        transformed.CopyPixels(bytes, stride, 0);
        var result = BitmapSource.Create(transformed.PixelWidth, transformed.PixelHeight, transformed.DpiX, transformed.DpiY,
            transformed.Format, transformed.Palette, bytes, stride);
        result.Freeze();
        return result;
    }

    public sealed record Result(BitmapSource Bitmap, int Orientation, int OriginalWidth, int OriginalHeight, bool Downscaled)
    {
        public int PixelWidth => Bitmap.PixelWidth;
        public int PixelHeight => Bitmap.PixelHeight;
    }

    /// <summary>
    /// WPF's own colour-managed decode of <paramref name="request"/>: a header read for size and orientation, then a
    /// <see cref="BitmapImage"/> scaled with DecodePixelWidth/Height to the box (never upscaled) and rotated.
    /// </summary>
    public static Result Decode(DecodeRequest request)
    {
        using Stream stream = request.Bytes.HasValue
            ? new MemoryStream(request.Bytes.Value.ToArray(), writable: false)
            : new FileStream(request.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var orientation = request.ApplyOrientation ? request.SourceOrientation ?? ReadOrientation(frame.Metadata as BitmapMetadata) : 1;
        var transposed = request.ApplyOrientation && ExifOrientation.IsTransposed(orientation);
        int width = frame.PixelWidth, height = frame.PixelHeight;
        stream.Position = 0;

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        var downscaled = false;
        if (request.IsDownscaleRequested)
        {
            var (targetWidth, targetHeight) = request.Box.FitStored(width, height, transposed);
            if (targetWidth < width || targetHeight < height)
            {
                bitmap.DecodePixelWidth = targetWidth;
                bitmap.DecodePixelHeight = targetHeight;
                downscaled = true;
            }
        }

        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        var oriented = ApplyOrientation(bitmap, orientation);
        return new Result(oriented, orientation, transposed ? height : width, transposed ? width : height, downscaled);
    }

    private static object? Query(BitmapMetadata metadata, string query)
    {
        try
        {
            return metadata.ContainsQuery(query) ? metadata.GetQuery(query) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException or COMException
            or IOException or FileFormatException or OverflowException or InvalidCastException or FormatException)
        {
            return null;
        }
    }

    private static TransformGroup Group(Transform first, Transform second)
    {
        var group = new TransformGroup();
        group.Children.Add(first);
        group.Children.Add(second);
        return group;
    }
}
