using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Imaging.Decoding.Wic;
using PhotoReview.Imaging.LibRaw;
using PhotoReview.Imaging.TurboJpeg;

namespace PhotoReview.App.Composition;

/// <summary>
/// Builds the explicit set of <see cref="IImageDecoderFactory"/> providers for the App.
/// Replaces the reflection-based (<c>Type.GetType</c>/<c>Activator.CreateInstance</c>) lookup that
/// let the TurboJpeg backend silently disappear when the App did not reference its assembly (AR01).
/// TurboJpeg is usable only when <see cref="TurboJpegAvailability.Probe"/> confirms the native
/// library actually loads and initializes; otherwise the reason is logged once, forced past the
/// default logging-off setting so it is visible even without diagnostics enabled. The shipped wiring
/// (<see cref="CreateDeferred(ISourceReader, IPlatformImageCodec, Func{IImageDecoder}?, Func{bool}?)"/>) runs that probe lazily.
/// </summary>
internal static class DecoderProviders
{
    /// <param name="sourceReader">
    /// Q-R29 option C-2 seam: shared with every decoder this builds, so a perf-harness throttling
    /// decorator (never a production default) can see every decode's own source-file open.
    /// </param>
    /// <param name="isLibRawNeeded">
    /// Whether LibRaw is actually wanted right now (RAW support enabled, or the LibRaw backend selected). A missing
    /// libraw.dll is an error only then; with RAW support off it is an ordinary, expected state and is logged at info
    /// level (visible only with diagnostics on) instead of forcing an error entry into the log at every startup.
    /// Null = treated as needed (the previous behaviour).
    /// </param>
    /// <param name="codec">WP-06/WP-09: the platform codec (C-02) every decoder here hands its pixels to (shell: PixelBufferImageCodec).</param>
    /// <param name="wpfDecoder">
    /// The <see cref="DecoderBackend.Wpf"/> provider (INV-12 fallback of the other backends) supplied by the host. Null (Win32 shell, NE-8):
    /// no Wpf provider is listed and <c>ImageDecoderFactory</c> maps the saved "Wpf" setting onto WicDirect.
    /// </param>
    public static List<(DecoderBackend Backend, Func<IImageDecoder> Factory)> Create(ISourceReader sourceReader,
        IPlatformImageCodec codec, Func<IImageDecoder>? wpfDecoder, Func<bool>? isLibRawNeeded = null)
        => Create(sourceReader, codec, wpfDecoder, isLibRawNeeded, LibRawAvailability.Probe, TurboJpegAvailability.Probe,
            AppLog.ErrorForced, AppLog.Info);

    internal delegate bool LibRawProbe(out string? reason);

    internal delegate bool TurboJpegProbe(out string? reason);

    internal static List<(DecoderBackend Backend, Func<IImageDecoder> Factory)> Create(ISourceReader sourceReader,
        IPlatformImageCodec codec, Func<IImageDecoder>? wpfDecoder,
        Func<bool>? isLibRawNeeded, LibRawProbe libRawProbe, TurboJpegProbe turboJpegProbe,
        Action<string, Exception> logForcedError, Action<string> logInfo)
    {
        // Eager form: every optional backend is probed now (TurboJpeg first, then LibRaw) and an unavailable one is left out.
        var deferred = CreateDeferred(sourceReader, codec, wpfDecoder, isLibRawNeeded, libRawProbe, turboJpegProbe, logForcedError, logInfo);
        deferred.Providers.RemoveAll(p => deferred.Availability.TryGetValue(p.Backend, out var isAvailable) && !isAvailable());
        return deferred.Providers;
    }

    /// <summary>
    /// The shipped wiring: every provider is listed, and the optional native backends (TurboJpeg, LibRaw) carry a memoized
    /// availability check that probes (loads the DLL, runs its init) only when that backend is first asked about. The default
    /// WicDirect + JPEG path therefore never maps <c>turbojpeg.dll</c> / <c>libraw.dll</c> and never pays their probe.
    /// </summary>
    public static (List<(DecoderBackend Backend, Func<IImageDecoder> Factory)> Providers, IReadOnlyDictionary<DecoderBackend, Func<bool>> Availability)
        CreateDeferred(ISourceReader sourceReader, IPlatformImageCodec codec, Func<IImageDecoder>? wpfDecoder, Func<bool>? isLibRawNeeded = null)
        => CreateDeferred(sourceReader, codec, wpfDecoder, isLibRawNeeded, LibRawAvailability.Probe, TurboJpegAvailability.Probe,
            AppLog.ErrorForced, AppLog.Info);

    internal static (List<(DecoderBackend Backend, Func<IImageDecoder> Factory)> Providers, IReadOnlyDictionary<DecoderBackend, Func<bool>> Availability)
        CreateDeferred(ISourceReader sourceReader, IPlatformImageCodec codec, Func<IImageDecoder>? wpfDecoder,
            Func<bool>? isLibRawNeeded, LibRawProbe libRawProbe, TurboJpegProbe turboJpegProbe,
            Action<string, Exception> logForcedError, Action<string> logInfo)
    {
        ArgumentNullException.ThrowIfNull(codec);
        var providers = new List<(DecoderBackend, Func<IImageDecoder>)>();
        if (wpfDecoder is not null) providers.Add((DecoderBackend.Wpf, wpfDecoder));
        providers.Add((DecoderBackend.WicDirect, () => new WicDirectDecoder(codec, sourceReader)));
        providers.Add((DecoderBackend.TurboJpeg, () => new TurboJpegDecoder(codec)));
        providers.Add((DecoderBackend.LibRaw, () => new LibRawDecoder(codec)));

        // Lazy: one probe and one log line per process, whichever thread asks first.
        var turboJpeg = new Lazy<bool>(() =>
        {
            if (turboJpegProbe(out string? reason)) return true;
            logForcedError(
                $"TurboJPEG decoder backend is not available and will not be registered: {reason}",
                new InvalidOperationException(reason ?? "TurboJPEG probe failed."));
            return false;
        });
        var libRaw = new Lazy<bool>(() =>
        {
            if (libRawProbe(out string? libRawReason)) return true;
            if (isLibRawNeeded?.Invoke() ?? true)
            {
                logForcedError(
                    $"LibRaw decoder backend is not available and will not be registered: {libRawReason}",
                    new InvalidOperationException(libRawReason ?? "LibRaw probe failed."));
            }
            else
            {
                logInfo($"LibRaw decoder backend is not available (RAW support is off, so it is not needed): {libRawReason}");
            }

            return false;
        });
        var availability = new Dictionary<DecoderBackend, Func<bool>>
        {
            [DecoderBackend.TurboJpeg] = () => turboJpeg.Value,
            [DecoderBackend.LibRaw] = () => libRaw.Value,
        };
        return (providers, availability);
    }
}
