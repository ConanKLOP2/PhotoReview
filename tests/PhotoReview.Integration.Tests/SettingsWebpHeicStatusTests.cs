using PhotoReview.App.Presenters;
using PhotoReview.Imaging.Decoding.Wic;

namespace PhotoReview.Integration.Tests;

/// <summary>Q-FMT-WEBP-HEIC: the codec status line of the Settings dialog.</summary>
[Collection("GlobalState")]
public sealed class SettingsWebpHeicStatusTests
{
    [Theory]
    [InlineData(true, true, true, "WebP available; HEIC/HEIF available")]
    [InlineData(false, false, false, "WebP missing (install \"WebP Image Extensions\"")]
    [InlineData(true, true, false, "HEIC/HEIF missing (\"HEIF Image Extensions\" is installed; also install \"HEVC Video Extensions\"")]
    [InlineData(true, false, true, "HEIC/HEIF missing (install \"HEIF Image Extensions\" and \"HEVC Video Extensions\"")]
    public void CodecStatus_NamesWhatIsMissing(bool webp, bool heifContainer, bool hevc, string expectedPart)
    {
        using var _ = TestLocalization.Use(TestLocalization.English);

        var text = SettingsPresenter.FormatWebpHeicCodecStatus(new WicCodecSupport(webp, heifContainer, hevc, "t"));

        Assert.Contains(expectedPart, text, StringComparison.Ordinal);
    }

    [Fact]
    public void CodecStatus_IsTranslated()
    {
        var codecs = new WicCodecSupport(true, true, false, "t");
        string english, vietnamese;
        using (TestLocalization.Use(TestLocalization.English)) english = SettingsPresenter.FormatWebpHeicCodecStatus(codecs);
        using (TestLocalization.Use(TestLocalization.Vietnamese)) vietnamese = SettingsPresenter.FormatWebpHeicCodecStatus(codecs);

        Assert.NotEqual(english, vietnamese);
        Assert.Contains("HEVC Video Extensions", vietnamese, StringComparison.Ordinal);
    }
}
