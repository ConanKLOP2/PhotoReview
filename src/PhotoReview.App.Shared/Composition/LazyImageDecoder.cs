using PhotoReview.Imaging.Decoding;

namespace PhotoReview.App.Composition;

/// <summary>
/// Builds the real decoder on the first call and forwards to it afterwards. Used for a decoder whose construction loads a native
/// library or runs a probe that most sessions (JPEG only) never need.
/// </summary>
internal sealed class LazyImageDecoder(Func<IImageDecoder> create) : IImageDecoder
{
    private readonly Lazy<IImageDecoder> _inner = new(
        create ?? throw new ArgumentNullException(nameof(create)), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>True once the real decoder has been built.</summary>
    internal bool IsCreated => _inner.IsValueCreated;

    public IDecodedImage Decode(DecodeRequest request) => _inner.Value.Decode(request);

    public ImageInfo ReadInfo(string path) => _inner.Value.ReadInfo(path);
}
