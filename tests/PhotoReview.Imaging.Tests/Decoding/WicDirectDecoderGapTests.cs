using System.IO;
using PhotoReview.Core.Abstractions;
using PhotoReview.Imaging.Tests.Fixtures;

namespace PhotoReview.Imaging.Tests.Decoding;

/// <summary>Mutation-gap tests for <see cref="WicDirectDecoder"/>: source faults and the EXIF orientation range.</summary>
public sealed class WicDirectDecoderGapTests : IDisposable
{
    private readonly TempRoot _root = new("wic-gap");

    public void Dispose() => _root.Dispose();

    // ---- decode streams ----

    private sealed class FaultStream(Stream inner, Func<Exception> fault) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw fault();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        // IMG-R04: the wrapper owns the file stream it was given; leaking it keeps a handle on the fixture file open.
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class Reader(Func<string, Stream> open) : ISourceReader
    {
        public Stream OpenSource(string path, SourceReadPriority priority, int bufferSize = 1024 * 1024) => open(path);
    }

    [Fact(DisplayName = "A source that keeps reporting E_INVALIDARG (with and without the colour profile) is invalid data, not a caller bug")]
    public void Decode_PersistentInvalidArgument_IsInvalidData()
    {
        var path = FixtureGenerator.GenerateGradientJpeg(_root.Combine("a.jpg"), 64, 48);
        var decoder = new WicDirectDecoder(PixelBufferImageCodec.Instance, new Reader(p => new FaultStream(File.OpenRead(p), () => new ArgumentException("E_INVALIDARG"))));

        var ex = Record.Exception(() => decoder.Decode(new DecodeRequest(path, 0)));

        Assert.IsType<InvalidDataException>(ex);
    }

    // ---- EXIF orientation range ----

    /// <summary>Rewrites the value of the EXIF orientation entry (tag 0x0112, SHORT, count 1) in place, in either byte order.</summary>
    private static void PatchOrientation(string path, ushort value)
    {
        var bytes = File.ReadAllBytes(path);
        for (var i = 0; i + 10 <= bytes.Length; i++)
        {
            if (bytes[i] == 0x01 && bytes[i + 1] == 0x12 && bytes[i + 2] == 0 && bytes[i + 3] == 3 && bytes[i + 7] == 1)
            {
                bytes[i + 8] = (byte)(value >> 8); bytes[i + 9] = (byte)value;
                File.WriteAllBytes(path, bytes);
                return;
            }
            if (bytes[i] == 0x12 && bytes[i + 1] == 0x01 && bytes[i + 2] == 3 && bytes[i + 3] == 0 && bytes[i + 4] == 1)
            {
                bytes[i + 8] = (byte)value; bytes[i + 9] = (byte)(value >> 8);
                File.WriteAllBytes(path, bytes);
                return;
            }
        }
        throw new InvalidOperationException("orientation entry not found");
    }

    [Theory]
    [InlineData((ushort)9)]
    [InlineData((ushort)0)]
    [InlineData((ushort)200)]
    public void Read_OutOfRangeOrientationTag_IsOne(ushort tag)
    {
        var path = FixtureGenerator.GenerateJpegWithOrientation(_root.Combine("o" + tag + ".jpg"), 32, 24, 6);
        PatchOrientation(path, tag);
        var decoder = new WicDirectDecoder(PixelBufferImageCodec.Instance);

        Assert.Equal(1, decoder.ReadInfo(path).Orientation);
        var decoded = decoder.Decode(new DecodeRequest(path, 0, ApplyOrientation: true));
        Assert.Equal((1, 32, 24), (decoded.Orientation, decoded.PixelWidth, decoded.PixelHeight));
    }
}
