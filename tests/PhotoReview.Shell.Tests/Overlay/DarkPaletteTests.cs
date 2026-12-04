using PhotoReview.Shell.Win32.Overlay;

namespace PhotoReview.Shell.Tests.Overlay;

/// <summary>WP-17: <see cref="DarkPalette"/> keys and values, frozen from the removed WPF <c>DarkPalette.xaml</c> (WP-37).</summary>
public sealed class DarkPaletteTests
{
    private static readonly Dictionary<string, uint> Frozen = new(StringComparer.Ordinal)
    {
        ["Dark.Text"] = 0xFFE5E5E5,
        ["Dark.TextStrong"] = 0xFFFFFFFF,
        ["Dark.TextMuted"] = 0xFF9A9A9A,
        ["Dark.Input"] = 0xFF252525,
        ["Dark.Panel"] = 0xFF1E1E1E,
        ["Dark.Border"] = 0xFF3C3C3C,
        ["Dark.BorderStrong"] = 0xFF5A5A5A,
        ["Dark.Button"] = 0xFF2D2D2D,
        ["Dark.ButtonHover"] = 0xFF383838,
        ["Dark.ButtonPressed"] = 0xFF444444,
        ["Dark.Accent"] = 0xFF3A7BD5,
        ["Dark.AccentHover"] = 0xFF4A8BE5,
        ["Dark.Window"] = 0xFF171717,
        ["Dark.Backdrop"] = 0xFF181818,
        ["Dark.Canvas"] = 0xFF101010,
        ["Dark.Tooltip"] = 0xFF202020,
        ["Dark.Surface"] = 0xFF2A2A2A,
        ["Dark.RowAlt"] = 0xFF242424,
        ["Dark.Overlay"] = 0xB0181818,
        ["Dark.Selection"] = 0xFF3A5A80,
        ["Dark.SuccessBackground"] = 0xFF1E3B24,
        ["Dark.ErrorBackground"] = 0xFF3B1E1E,
        ["Dark.WindowText"] = 0xFFF5F5F5,
        ["Dark.TextBright"] = 0xFFEEEEEE,
        ["Dark.TextSoft"] = 0xFFCFCFCF,
        ["Dark.TextSecondary"] = 0xFFBBBBBB,
        ["Dark.TextSubtle"] = 0xFFAAAAAA,
        ["Dark.TextFaint"] = 0xFF777777,
        ["Dark.Warning"] = 0xFFFFC857,
        ["Dark.Caution"] = 0xFFF0B040,
        ["Dark.ErrorText"] = 0xFFFF9A9A,
        ["Dark.BorderSubtle"] = 0xFF3A3A3A,
        ["Dark.BorderToolbar"] = 0xFF454545,
        ["Dark.GridLine"] = 0xFF333333,
        ["Dark.ScrollTrack"] = 0xFF161616,
    };

    [Fact]
    public void EveryFrozenKey_IsInTheTable_WithTheSameColor()
    {
        foreach ((string key, uint argb) in Frozen)
        {
            Assert.True(DarkPalette.All.ContainsKey(key), $"{key} missing from DarkPalette");
            Assert.Equal(DarkPalette.FromArgb(argb), DarkPalette.Get(key));
        }
    }

    [Fact]
    public void TableHasNoKeyThatTheFrozenSetLacks()
    {
        foreach (string key in DarkPalette.All.Keys)
        {
            Assert.True(Frozen.ContainsKey(key), $"{key} is not in the frozen set");
        }

        Assert.Equal(Frozen.Count, DarkPalette.All.Count);
    }

    [Fact]
    public void ArgbConversion_UsesStraightAlpha()
    {
        // Dark.Overlay = #B0181818: A = 0xB0, RGB = 0x18.
        var overlay = DarkPalette.Overlay;
        Assert.Equal(0xB0 / 255f, overlay.A, 5);
        Assert.Equal(0x18 / 255f, overlay.R, 5);
        Assert.Equal(overlay.R, overlay.G);
        Assert.Equal(overlay.R, overlay.B);
        var c = DarkPalette.FromArgb(0x33FF0080);
        Assert.Equal((0x33 / 255f, 1f, 0f, 0x80 / 255f), (c.A, c.R, c.G, c.B));
    }

    [Fact]
    public void Get_UnknownKey_Throws() =>
        Assert.Throws<KeyNotFoundException>(() => DarkPalette.Get("Dark.DoesNotExist"));
}
