using System.IO;
using PhotoReview.Core.Abstractions;
using PhotoReview.Imaging.Decoding.Wic;
using PhotoReview.Imaging.Tests.Fixtures;

namespace PhotoReview.Imaging.Tests.Decoding;

/// <summary>
/// Mutation-testing gap closers for the injected <see cref="ISourceReader"/> of the WIC decoder (the
/// <c>sourceReader ?? PhysicalSourceReader.Instance</c> default, the buffer sizes handed to the reader, the priority lane).
/// </summary>
public sealed class SourceReaderSeamMutationTests : IDisposable
{
    private readonly TempRoot _root = new("reader-seam");
    private readonly string _plain;
    private readonly string _garbage;

    public SourceReaderSeamMutationTests()
    {
        _plain = FixtureGenerator.GenerateGradientJpeg(_root.Combine("plain-64x48.jpg"), 64, 48);
        _garbage = _root.File("garbage.jpg", [.. Enumerable.Range(0, 300).Select(i => (byte)(i * 7 + 3))]);
    }

    public void Dispose() => _root.Dispose();

    private sealed class RecordingReader(Func<string, Stream>? open = null) : ISourceReader
    {
        public List<(string Path, SourceReadPriority Priority, int BufferSize)> Calls { get; } = [];

        public Stream OpenSource(string path, SourceReadPriority priority, int bufferSize = 1024 * 1024)
        {
            Calls.Add((path, priority, bufferSize));
            return open is null
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : open(path);
        }
    }

    // ---- the injected reader is used, with the documented buffer size and priority lane ----

    [Fact]
    public void WicDecode_InjectedReader_IsUsedWithTheStreamBufferAndTheRequestPriority()
    {
        var reader = new RecordingReader();

        var decoded = new WicDirectDecoder(PixelBufferImageCodec.Instance, reader).Decode(new DecodeRequest(_plain, 0, Priority: SourceReadPriority.Preload));

        Assert.Equal(64, decoded.PixelWidth);
        var call = Assert.Single(reader.Calls);
        Assert.Equal((_plain, SourceReadPriority.Preload, WicDirectDecoder.StreamBufferBytes), call);
    }

    [Fact]
    public void WicReadInfo_InjectedReader_IsUsedWithSixtyFourKilobyteBufferOnTheViewerLane()
    {
        var reader = new RecordingReader();

        var info = new WicDirectDecoder(PixelBufferImageCodec.Instance, reader).ReadInfo(_plain);

        Assert.Equal((64, 48), (info.Width, info.Height));
        var call = Assert.Single(reader.Calls);
        Assert.Equal((_plain, SourceReadPriority.Viewer, 64 * 1024), call);
    }

    // ---- a plain decode failure is not retried ----

    [Fact]
    public void WicDecode_GarbageWithoutDownscale_FailsAfterASingleOpen()
    {
        var reader = new RecordingReader();

        Assert.ThrowsAny<Exception>(() => new WicDirectDecoder(PixelBufferImageCodec.Instance, reader).Decode(new DecodeRequest(_garbage, 0)));

        Assert.Single(reader.Calls);
    }
}