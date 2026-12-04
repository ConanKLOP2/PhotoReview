using PhotoReview.Imaging.Pixels;

namespace PhotoReview.Imaging.Tests.Decoding;

/// <summary>RV-T53 (orientation part): <see cref="PixelOps.ApplyOrientation"/> pixel mapping on a non-square image, against the EXIF definition.</summary>
[Trait("Category", "HotPath")]
public sealed class ExifOrientationTests
{
    private const int W = 3;
    private const int H = 2;

    /// <summary>3x2 image where pixel (x, y) has B = x + 1, G = y + 1 so every pixel is unique.</summary>
    private static PixelBuffer Source()
    {
        var pixels = PixelBuffer.Allocate(W, H, PixelLayout.Pbgra32);
        for (var y = 0; y < H; y++)
        {
            var row = pixels.GetRow(y);
            for (var x = 0; x < W; x++)
            {
                row[x * 4] = (byte)(x + 1);
                row[(x * 4) + 1] = (byte)(y + 1);
                row[(x * 4) + 2] = 0;
                row[(x * 4) + 3] = 255;
            }
        }

        return pixels;
    }

    private static (int X, int Y) SourceOf(PixelBuffer image, int x, int y)
    {
        var row = image.GetRow(y);
        return (row[x * 4] - 1, row[(x * 4) + 1] - 1);
    }

    /// <summary>EXIF definition: where source pixel (x, y) of a W x H image lands.</summary>
    private static (int X, int Y) Expected(int orientation, int x, int y) => orientation switch
    {
        1 => (x, y),
        2 => (W - 1 - x, y),
        3 => (W - 1 - x, H - 1 - y),
        4 => (x, H - 1 - y),
        5 => (y, x),
        6 => (H - 1 - y, x),
        7 => (H - 1 - y, W - 1 - x),
        8 => (y, W - 1 - x),
        _ => throw new ArgumentOutOfRangeException(nameof(orientation)),
    };

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Apply_NonSquareImage_PutsEverySourcePixelWhereTheExifOrientationDefinesIt(int orientation)
    {
        using var result = PixelOps.ApplyOrientation(Source(), orientation);

        var transposed = orientation >= 5;
        Assert.Equal(transposed ? H : W, result.Width);
        Assert.Equal(transposed ? W : H, result.Height);
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var (ex, ey) = Expected(orientation, x, y);
                Assert.Equal((x, y), SourceOf(result, ex, ey));
            }
    }
}