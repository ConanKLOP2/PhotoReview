using System.Runtime.InteropServices;
using PhotoReview.Imaging.Decoding.Wic;

namespace PhotoReview.Imaging.Tests.Decoding;

/// <summary>
/// IMG-04: only a failure while evaluating the lazily-run colour transform (CopyPixels) is an ICC
/// failure; the guard must not be active for any other COM error.
/// </summary>
public sealed class WicIccDiagnosticsTests
{
    [Fact]
    public void CopyPixelsGuarded_TransformActive_ReportsIccFailureAsFallbackable()
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            WicDirectDecoder.CopyPixelsGuarded(Throwing, colorTransformActive: true));
        Assert.Contains("ICC", ex.Message, StringComparison.Ordinal);
        Assert.IsType<COMException>(ex.InnerException);
    }

    [Fact]
    public void CopyPixelsGuarded_TransformInactive_LeavesComFailureUntouched()
    {
        var ex = Assert.Throws<COMException>(() =>
            WicDirectDecoder.CopyPixelsGuarded(Throwing, colorTransformActive: false));
        Assert.DoesNotContain("ICC", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x88982F72)] // WINCODEC_ERR_STREAMREAD: the source could not be read (truncated file / I/O), not the profile
    [InlineData(0x88982F70)] // WINCODEC_ERR_BADSTREAMDATA
    [InlineData(0x88982F60)] // WINCODEC_ERR_BADIMAGE
    [InlineData(0x80070020)] // HRESULT_FROM_WIN32 (sharing violation / I/O)
#pragma warning disable CA2201
    public void CopyPixelsGuarded_DataOrIoFailure_IsNotRetryEligible(uint hresult)
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            WicDirectDecoder.CopyPixelsGuarded(() => throw new COMException("read failed", unchecked((int)hresult)), colorTransformActive: true));
        Assert.False(WicDirectDecoder.IsIccProfileFailure(ex));
    }
#pragma warning restore CA2201

    [Theory]
    [InlineData(0x88982F50)]
    [InlineData(0x800707DB)] // ERROR_INVALID_PROFILE-range ICM error: what WIC reports for a damaged embedded profile
    #pragma warning disable CA2201
    public void CopyPixelsGuarded_ProfileFailure_IsRetryEligible(uint hresult)
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            WicDirectDecoder.CopyPixelsGuarded(() => throw new COMException("bad profile", unchecked((int)hresult)), colorTransformActive: true));
    #pragma warning restore CA2201
        Assert.True(WicDirectDecoder.IsIccProfileFailure(ex));
    }

    // CA2201: a COMException is exactly what a failing WIC call raises; that is the type under test.
#pragma warning disable CA2201
    private static void Throwing() =>
        throw new COMException("converter exploded", unchecked((int)0x88982F50));
#pragma warning restore CA2201
}
