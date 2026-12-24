using System.IO;
using PhotoReview.Imaging.Decoding.Wic;
using PhotoReview.Imaging.Tests.Fixtures;
using Xunit.Abstractions;

namespace PhotoReview.Imaging.Tests.Decoding;

/// <summary>IMG-LOH-STREAM-BUFFER: a file-backed WIC decode must not allocate a 1 MiB FileStream buffer (LOH) per image.</summary>
[Trait("Category", "HotPath")]
public sealed class WicDirectAllocationTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempRoot _root = new("WicDirectAlloc");

    public void Dispose() => _root.Dispose();

    [Fact(DisplayName = "WicDirect file decode allocates far less than a 1 MiB stream buffer per image")]
    public void Decode_FromFile_DoesNotAllocateLohStreamBuffer()
    {
        var path = FixtureGenerator.GenerateGradientJpeg(Path.Combine(_root.Dir("src"), "a.jpg"), 1600, 1200);
        var decoder = new WicDirectDecoder(PixelBufferImageCodec.Instance);
        var request = new DecodeRequest(path, new DecodeBox(320, 240));
        decoder.Decode(request); // warm-up (JIT, COM)

        const int rounds = 20;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < rounds; i++) decoder.Decode(request);
        var perDecode = (GC.GetAllocatedBytesForCurrentThread() - before) / rounds;

        output.WriteLine($"allocated per decode: {perDecode / 1024} KiB");
        Assert.True(perDecode < 512 * 1024, $"{perDecode / 1024} KiB allocated per decode");
    }
}
