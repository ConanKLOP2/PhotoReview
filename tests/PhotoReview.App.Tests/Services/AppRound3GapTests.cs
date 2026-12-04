using System.Globalization;
using System.IO;
using PhotoReview.App.Composition;
using PhotoReview.App.Services;
using PhotoReview.App.ViewModels;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Decoding.Wic;

namespace PhotoReview.App.Tests.Services;

/// <summary>Stryker gap pins (round 3) for the formatters, decoder providers and compare hashing. See docs/MUTATION-TESTING.md.</summary>
[Trait("Category", "HotPath")]
public sealed class AppRound3FormatterGapTests
{
    [Fact]
    public void SiblingFolderBoundary_ZeroIsTheFirstFolderMessage()
    {
        Assert.Equal(PhotoReview.Core.Localization.Tr.StatusSiblingFolderFirst, StatusFormatter.SiblingFolderBoundary(0));
        Assert.Equal(PhotoReview.Core.Localization.Tr.StatusSiblingFolderFirst, StatusFormatter.SiblingFolderBoundary(-1));
        Assert.Equal(PhotoReview.Core.Localization.Tr.StatusSiblingFolderLast, StatusFormatter.SiblingFolderBoundary(1));
    }

    [Fact]
    public void FormatDateTime_WhenTheProvidersCalendarCannotRepresentTheDate_FallsBackToInvariant()
    {
        var japanese = new CultureInfo("ja-JP");
        japanese.DateTimeFormat.Calendar = new JapaneseCalendar(); // starts in 1868: an earlier date cannot be formatted
        var date = new DateTime(1800, 1, 1, 12, 30, 0);

        var text = ExifFormatter.FormatDateTime(date, japanese);

        Assert.Equal(date.ToString("g", CultureInfo.InvariantCulture), text);
    }

    private static bool NoLibRaw(out string? reason)
    {
        reason = "libraw.dll not found";
        return false;
    }

    private static bool TurboJpegPresent(out string? reason)
    {
        reason = null;
        return true;
    }

    [Fact]
    public void DecoderProviders_RegistersTurboJpegWhenItsProbeSucceeds()
    {
        var providers = DecoderProviders.Create(PhysicalSourceReader.Instance, PixelBufferImageCodec.Instance, () => new WicDirectDecoder(PixelBufferImageCodec.Instance, PhysicalSourceReader.Instance), () => false, NoLibRaw, TurboJpegPresent, (_, _) => { }, _ => { });

        Assert.Contains(providers, p => p.Item1 == DecoderBackend.TurboJpeg);
    }

    // ---- compare: hash decisions ----

    private static readonly (string Left, string Right) RawAndJpeg = (@"C:\p\a.jpg", @"C:\p\a.cr2");

    [Fact]
    public async Task Compare_RawAgainstJpeg_WithHashingOff_NeverClaimsTheyDiffer()
    {
        var vm = new CompareViewModel();

        await vm.LoadAsync(RawAndJpeg, token: 1, isTokenCurrent: _ => true,
            loadImageAsync: _ => Task.FromResult<object?>(new object()),
            getHashAsync: _ => Task.FromResult("h"), compareHashEnabled: false);

        Assert.Equal(StatusFormatter.CompareHashText(null), vm.HashText);
    }

    [Fact]
    public async Task Compare_RawAgainstJpeg_WithoutAHashFunction_NeverClaimsTheyDiffer()
    {
        var vm = new CompareViewModel();

        await vm.LoadAsync(RawAndJpeg, token: 1, isTokenCurrent: _ => true,
            loadImageAsync: _ => Task.FromResult<object?>(new object()),
            getHashAsync: null, compareHashEnabled: true);

        Assert.Equal(StatusFormatter.CompareHashText(null), vm.HashText);
    }

    [Fact]
    public async Task Compare_RawAgainstJpeg_WithHashingOn_SaysTheyDifferWithoutHashing()
    {
        var vm = new CompareViewModel();
        var hashed = 0;

        await vm.LoadAsync(RawAndJpeg, token: 1, isTokenCurrent: _ => true,
            loadImageAsync: _ => Task.FromResult<object?>(new object()),
            getHashAsync: _ => { hashed++; return Task.FromResult("h"); }, compareHashEnabled: true);

        Assert.Equal(StatusFormatter.CompareHashText(false), vm.HashText);
        Assert.Equal(0, hashed);
    }

    [Fact]
    public async Task Compare_WhenOneHashThrows_ShowsTheHashAsUnknownAndStillLoads()
    {
        var vm = new CompareViewModel();

        var ok = await vm.LoadAsync((@"C:\p\a.jpg", @"C:\p\b.jpg"), token: 1, isTokenCurrent: _ => true,
            loadImageAsync: _ => Task.FromResult<object?>(new object()),
            getHashAsync: path => path.EndsWith("b.jpg", StringComparison.Ordinal)
                ? throw new System.IO.IOException("locked")
                : Task.FromResult("h"),
            compareHashEnabled: true);

        Assert.True(ok);
        Assert.Equal(StatusFormatter.CompareHashUnknown(), vm.HashText);
    }

    [Theory]
    [InlineData(typeof(System.IO.IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(ArgumentException))]
    public void Compare_TryGetFileSize_SwallowsTheExpectedStatFailures(Type exceptionType)
    {
        Assert.Null(CompareViewModel.TryGetFileSize(@"C:\p\a.jpg", _ => throw (Exception)Activator.CreateInstance(exceptionType, "nope")!));
    }

    [Fact]
    public void Compare_TryGetFileSize_DoesNotHideABug_AndReturnsTheLength()
    {
        Assert.Throws<InvalidOperationException>(() => CompareViewModel.TryGetFileSize(@"C:\p\a.jpg", _ => throw new InvalidOperationException("bug")));
        Assert.Equal(42, CompareViewModel.TryGetFileSize(@"C:\p\a.jpg", _ => 42L));
        Assert.Null(CompareViewModel.TryGetFileSize(Path.Combine(Path.GetTempPath(), "PhotoReview_missing_" + Guid.NewGuid().ToString("N"))));
    }
}
