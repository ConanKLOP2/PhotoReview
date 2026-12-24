using PhotoReview.App.ViewModels;

namespace PhotoReview.App.Tests.ViewModels;

/// <summary>APP-COMPARE-HASH-SIZE: two files of different length are never hashed (they cannot be byte-identical).</summary>
[Trait("Category", "HotPath")]
public sealed class CompareViewModelHashSizeSkipTests
{
    private static readonly (string Left, string Right) Pair = (@"C:\photos\img1.jpg", @"C:\photos\img2.jpg");

    private static async Task<(CompareViewModel Vm, int HashCalls)> RunAsync(long leftLen, long rightLen, bool sizeEnabled)
    {
        var vm = new CompareViewModel();
        var calls = 0;
        await vm.LoadAsync(Pair, token: 1, isTokenCurrent: _ => true,
            loadImageAsync: _ => Task.FromResult<object?>(new object()),
            getHashAsync: _ => { Interlocked.Increment(ref calls); return Task.FromResult("same"); },
            compareSizeEnabled: sizeEnabled, compareHashEnabled: true,
            getFileSize: p => p == Pair.Left ? leftLen : rightLen);
        return (vm, calls);
    }

    [Theory(DisplayName = "Different lengths: no hash call, reported as different")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DifferentLengths_SkipHash(bool sizeEnabled)
    {
        var (vm, calls) = await RunAsync(100, 200, sizeEnabled);
        Assert.Equal(0, calls);
        Assert.Equal(StatusFormatter.CompareHashText(false), vm.HashText);
    }

    [Fact(DisplayName = "Equal lengths still hash both files")]
    public async Task EqualLengths_StillHash()
    {
        var (vm, calls) = await RunAsync(100, 100, sizeEnabled: true);
        Assert.Equal(2, calls);
        Assert.Equal(StatusFormatter.CompareHashText(true), vm.HashText);
    }
}
