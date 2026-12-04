using System.IO;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Coordinators;
using PhotoReview.App.Services;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.Model;

namespace PhotoReview.App.Tests.Composition;

/// <summary>
/// Branch coverage of the shared service graph (<c>AddPhotoReviewShared</c>): the lazily evaluated lambdas and conditional arms that
/// the resolve-everything tests in <see cref="CompositionRootTests"/> never reach. Runs under a temp data root and a private
/// <see cref="FileLog"/>, and restores the process-wide <see cref="AppLog"/> instance.
/// </summary>
[Collection("GlobalState")]
[Trait("Category", "HotPath")]
public sealed class SharedServiceBranchTests : IDisposable
{
    private readonly DataRootFixture _data = new();
    private readonly FileLog _log;

    public SharedServiceBranchTests()
    {
        _log = new FileLog(PhotoReview.Core.AppPaths.FromEnvironment());
        AppLog.Instance = _log;
        AppLog.Enabled = false;
    }

    public void Dispose()
    {
        AppLog.Enabled = false;
        AppLog.Instance = null!;
        _log.Dispose();
        _data.Dispose();
    }

    private static ServiceProvider Build(Action<IServiceCollection>? overrides = null) => SharedTestHost.Build(overrides);

    private sealed class RecordingLog : ILog
    {
        private readonly object _gate = new();
        private readonly List<string> _warnings = [];
        public IReadOnlyList<string> Warnings { get { lock (_gate) return [.. _warnings]; } }
        public bool Enabled => true;
        public void Info(string message) { }
        public void Warn(string message) { lock (_gate) _warnings.Add(message); }
        public void Error(string message, Exception? ex = null) { }
    }

    [Fact]
    public void SourceBytesCachePolicy_EnabledButZeroCapacity_IsDisabledAndWarnsAboutNoRoom()
    {
        var recording = new RecordingLog();
        using var provider = Build(s => s.AddSingleton<ILog>(recording));
        var settings = provider.GetRequiredService<SettingsStore>().Current;
        settings.UseSourceBytesCache = true;
        settings.SourceBytesCapacityBytes = 0; // the share left over for the source-bytes cache is 0

        var policy = provider.GetRequiredService<SourceBytesCachePolicy>();

        Assert.Null(policy.Cache);
        Assert.Contains(recording.Warnings, w => w.Contains("Source-bytes cache disabled", StringComparison.Ordinal));
    }

    [Fact]
    public void SourceBytesCachePolicy_EnabledWithRoom_CreatesTheCacheAndDoesNotWarn()
    {
        var recording = new RecordingLog();
        using var provider = Build(s => s.AddSingleton<ILog>(recording));
        var settings = provider.GetRequiredService<SettingsStore>().Current;
        settings.UseSourceBytesCache = true;
        settings.SourceBytesCapacityBytes = 64L * 1024 * 1024;

        var policy = provider.GetRequiredService<SourceBytesCachePolicy>();

        Assert.NotNull(policy.Cache);
        Assert.Empty(recording.Warnings);
    }

    [Fact]
    public void PreviewImageService_WiresBackendAndDecodeBoxToTheCurrentSettingsAndViewport()
    {
        using var provider = Build();
        var store = provider.GetRequiredService<SettingsStore>();
        var viewport = provider.GetRequiredService<ViewportSizeSource>();
        _ = provider.GetRequiredService<PreviewImageService>(); // composing it installs the delegates on the context
        var ctx = provider.GetRequiredService<PreviewStateContext>();

        store.Current.DecoderBackend = DecoderBackend.TurboJpeg;
        viewport.TargetDecodeBox = new DecodeBox(1234, 567);

        Assert.Equal(DecoderBackend.TurboJpeg, ctx.CurrentBackend());
        Assert.Equal(new DecodeBox(1234, 567), ctx.TargetDecodeBox());

        // The delegates are live, not a snapshot taken at composition.
        store.Current.DecoderBackend = DecoderBackend.WicDirect;
        viewport.TargetDecodeBox = new DecodeBox(800, 600);
        Assert.Equal(DecoderBackend.WicDirect, ctx.CurrentBackend());
        Assert.Equal(new DecodeBox(800, 600), ctx.TargetDecodeBox());
    }

    [Fact]
    public void DecoderFactory_RawSupportSwitch_IsReadLiveFromTheSettings()
    {
        using var provider = Build();
        var store = provider.GetRequiredService<SettingsStore>();
        var decoder = provider.GetRequiredService<IImageDecoderFactory>().Create(DecoderBackend.Wpf);
        var missingRaw = Path.Combine(_data.Path, "no-such-file.cr3");

        store.Current.RawSupportEnabled = false;
        var disabled = Assert.Throws<NotSupportedException>(() => decoder.ReadInfo(missingRaw));
        Assert.Contains("RAW support is disabled", disabled.Message, StringComparison.Ordinal);

        // Enabled: the file is looked up by the RAW decoder instead (it does not exist), so the failure is no longer "disabled".
        store.Current.RawSupportEnabled = true;
        var enabled = Record.Exception(() => decoder.ReadInfo(missingRaw));
        Assert.NotNull(enabled);
        Assert.DoesNotContain("RAW support is disabled", enabled.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsStore_ReportsAStartupErrorThroughTheForcedLogWhileLoggingIsOff()
    {
        using var provider = Build();
        var paths = provider.GetRequiredService<IAppPaths>();
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ConfigFile)!);
        File.WriteAllText(paths.ConfigFile, "{ this is not json");
        Assert.False(AppLog.Enabled);

        provider.GetRequiredService<SettingsStore>().Load();

        // The store was composed with AppLog.ErrorForced: the entry reached the app log although logging is off.
        Assert.Contains("Corrupt config.json detected", File.ReadAllText(AppLog.FilePath), StringComparison.Ordinal);
        Assert.False(AppLog.Enabled);
    }

    [Fact]
    public void ILog_IsTheSharedProcessLog_AndTheContainerDoesNotDisposeIt()
    {
        var provider = Build();
        var log = provider.GetRequiredService<ILog>();
        Assert.Same(FileLog.Default, log);

        provider.Dispose();

        // FileLog.Default is owned by the process (its shutdown path), not by the container: it must still be usable.
        var disposed = (bool)typeof(FileLog).GetField("_disposed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(FileLog.Default)!;
        Assert.False(disposed);
    }
}
