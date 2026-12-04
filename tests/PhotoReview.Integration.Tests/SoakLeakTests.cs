using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Composition;
using PhotoReview.App.Services;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Model;
using PhotoReview.Imaging;
using PhotoReview.Imaging.Decoding;
using PhotoReview.Integration.Tests.Infrastructure;
using Xunit.Abstractions;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// Soak / leak tests: the shared production graph and its real <see cref="PhotoReview.App.ViewModels.MainViewModel"/>
/// (<see cref="TestAppHost"/>, no window, no OS input) is driven thousands of times over a generated folder of mid-size JPEGs while the
/// process is sampled (managed heap after a forced collection, working set, private bytes, handles, GDI/USER objects,
/// threads, cache bytes, live decoded images). Each test asserts a plateau (growth over the measured window below a
/// threshold with margin) and that the caches stay inside their configured budgets, and prints the measured series.
/// Heavy: Category=Slow, one folder of 200 files of 3000x2000 generated once per class run in a temp dir.
/// </summary>
[Trait("Category", "UI")]
[Trait("Category", "Slow")]
[Trait("Category", "Integration")]
[Collection("GlobalState")]
public sealed class SoakLeakTests(SoakFolderFixture folder, ITestOutputHelper output) : IClassFixture<SoakFolderFixture>
{
    private static readonly TimeSpan HostTimeout = TimeSpan.FromSeconds(100);

    [Fact(DisplayName = "Soak: 3000 Next/Previous/Jump navigations over 200 JPEGs plateau and keep caches within budget")]
    public async Task Navigation_Soak_Plateaus()
    {
        using var dataRoot = new DataRootFixture();
        var series = new List<SoakSample>();
        SoakSession? session = null;
        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                session = SoakSession.Create();
                await session.OpenAsync(folder.Dir);
                var vm = session.ViewModel;
                var rng = new Random(12345);
                var count = vm.TotalFiles;
                Assert.Equal(SoakFolderFixture.FileCount, count);

                // Warm-up: one pass over the folder so the cache is full and evicting, then settle.
                for (var i = 0; i < 260; i++) await StepForwardAsync(vm);
                await session.SettleAsync();
                series.Add(session.Sample("warm-up"));

                const int rounds = 12;
                for (var round = 1; round <= rounds; round++)
                {
                    for (var i = 0; i < 100; i++) await StepForwardAsync(vm);
                    for (var i = 0; i < 60; i++) await vm.PreviousAsync();
                    for (var i = 0; i < 40; i++) await session.ViewModel.Presenter.PresentAsync(rng.Next(count));
                    await vm.FirstAsync();
                    await vm.LastAsync();
                    // Rapid key-repeat shape: several navigations queued without awaiting each one.
                    var burst = new List<Task>();
                    for (var i = 0; i < 24; i++) burst.Add(i % 3 == 2 ? vm.PreviousAsync() : vm.NextAsync());
                    await Task.WhenAll(burst);
                    await session.SettleAsync();
                    series.Add(session.Sample($"round {round} (+{round * 250} navs)"));
                }
            }, HostTimeout);
            Report("navigation soak", series);
            SoakAsserts.AssertWithinBudgets(series);
            SoakAsserts.AssertPlateau(series, SoakLimits.Navigation);
        }
        finally
        {
            await CloseAsync(session);
        }
    }

    [Fact(DisplayName = "Soak: open-folder cycles (big folder <-> small folder) plateau")]
    public async Task OpenFolder_Soak_Plateaus()
    {
        await RunCycleSoakAsync("open-folder cycles", async (session, _) =>
        {
            var vm = session.ViewModel;
            for (var i = 0; i < 4; i++)
            {
                await session.OpenAsync(folder.SmallDir);
                for (var n = 0; n < 8; n++) await StepForwardAsync(vm);
                await session.OpenAsync(folder.Dir);
                for (var n = 0; n < 8; n++) await StepForwardAsync(vm);
            }
        });
        Assert.Equal(SoakFolderFixture.SmallCount, Directory.GetFiles(folder.SmallDir).Length);
    }

    [Fact(DisplayName = "Soak: compare toggle cycles over a real pair plateau")]
    public async Task Compare_Soak_Plateaus()
    {
        var toggles = 0;
        await RunCycleSoakAsync("compare cycles", async (session, _) =>
        {
            var vm = session.ViewModel;
            await session.ViewModel.Presenter.PresentAsync(SoakFolderFixture.PairIndex(vm));
            for (var i = 0; i < 12; i++)
            {
                vm.ToggleCompare();
                await vm.CompareToggleTask;
                vm.ToggleCompare();
                await vm.CompareToggleTask;
                toggles += 2;
            }
        });
        Assert.Equal(8 * 24, toggles);
    }

    [Fact(DisplayName = "Soak: move + undo cycles on real temp files plateau and restore every file")]
    public async Task MoveUndo_Soak_Plateaus()
    {
        var moved = 0;
        using var scratch = new TempRoot("soak-undo");
        await RunCycleSoakAsync("move+undo cycles", async (session, destination) =>
        {
            var vm = session.ViewModel;
            for (var i = 0; i < 8; i++)
            {
                await session.ViewModel.Presenter.PresentAsync(i * 3);
                var before = vm.TotalFiles;
                await vm.RunActionAsync(0);
                await vm.WhenFileActionIdleAsync();
                Assert.Equal(before - 1, vm.TotalFiles);
                moved++;
                await vm.UndoAsync();
                await vm.WhenFileActionIdleAsync();
                Assert.Equal(before, vm.TotalFiles);
            }
        }, scratch.Dir("sorted"));
        Assert.Empty(Directory.GetFiles(scratch.Combine("sorted")));
        output.WriteLine($"move+undo cycles completed: {moved}");
    }

    private async Task RunCycleSoakAsync(string name, Func<SoakSession, string, Task> oneRound, string? destination = null)
    {
        using var dataRoot = new DataRootFixture();
        var series = new List<SoakSample>();
        SoakSession? session = null;
        try
        {
            await StaTestHost.RunAsync(async () =>
            {
                session = SoakSession.Create();
                await session.OpenAsync(folder.Dir);
                var vm = session.ViewModel;
                if (destination is not null) session.InstallMoveAction(destination);
                // Two full passes: the cache must have turned over completely (decoder-built images replaced by the
                // disk-cache-restored ones, which changes the managed/native split) before the baseline is taken.
                for (var i = 0; i < 420; i++) await StepForwardAsync(vm);
                await session.SettleAsync();
                series.Add(session.Sample("warm-up"));
                for (var round = 1; round <= 8; round++)
                {
                    await oneRound(session, destination ?? "");
                    await session.SettleAsync();
                    series.Add(session.Sample($"round {round}"));
                }
            }, HostTimeout);
            Assert.Equal(SoakFolderFixture.FileCount, Directory.GetFiles(folder.Dir).Length);
            Report(name, series);
            SoakAsserts.AssertWithinBudgets(series);
            SoakAsserts.AssertPlateau(series, SoakLimits.Cycles);
        }
        finally
        {
            await CloseAsync(session);
        }
    }

    [Fact(DisplayName = "Soak: 12 app graph create/open/navigate/close cycles leave nothing alive and plateau")]
    public async Task WindowLifecycle_Soak_ReleasesEverything()
    {
        using var dataRoot = new DataRootFixture();
        var series = new List<SoakSample>();
        var survivors = new List<string>();
        await StaTestHost.RunAsync(async () =>
        {
            const int cycles = 12;
            var probe = new SoakSession.Probe();
            for (var cycle = 0; cycle <= cycles; cycle++)
            {
                var weak = await RunOneSessionAsync(folder.SmallDir);
                await StaTestHost.DrainAsync(TimeSpan.FromMilliseconds(250));
                SoakSession.ForceFullGc();
                var alive = weak.Where(w => w.Value.TryGetTarget(out _)).Select(w => w.Key).ToList();
                if (cycle > 0) survivors.AddRange(alive.Select(a => $"cycle {cycle}: {a}"));
                series.Add(SoakSample.Take($"cycle {cycle}", null, null, null, probe));
            }
        }, HostTimeout);
        Report("window lifecycle soak", series);
        // Every cycle's view model, preview service and preload scheduler must be collectable after close. USER/GDI handle
        // leaks of the real window are covered by PhotoReview.Shell.Integration.Tests (ShellWindowLifecycleLeakTests).
        Assert.True(survivors.Count == 0, "Objects still alive after close + forced GC: " + string.Join("; ", survivors));
        SoakAsserts.AssertPlateau(series, SoakLimits.WindowLifecycle);

        async Task<Dictionary<string, WeakReference<object>>> RunOneSessionAsync(string dir)
        {
            var session = SoakSession.Create();
            await session.OpenAsync(dir);
            for (var i = 0; i < 12; i++) await StepForwardAsync(session.ViewModel);
            await session.SettleAsync();
            var weak = session.WeakHandles();
            await session.CloseAsync();
            return weak;
        }
    }

    private static async Task StepForwardAsync(PhotoReview.App.ViewModels.MainViewModel vm)
    {
        if (vm.CanNavigateNext) await vm.NextAsync();
        else await vm.FirstAsync();
    }


    private static async Task CloseAsync(SoakSession? session)
    {
        if (session is null) return;
        await StaTestHost.RunAsync(() => session.CloseAsync());
    }

    private void Report(string name, IReadOnlyList<SoakSample> series)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"=== {name} ===");
        text.AppendLine(SoakSample.Header);
        foreach (var s in series) text.AppendLine(s.ToRow());
        output.WriteLine(text.ToString());
        // Also on the console so a bare `dotnet test --logger "console;verbosity=detailed"` run shows the series.
        Console.WriteLine(text.ToString());
    }
}

/// <summary>Thresholds per scenario, derived from measured series (see the PR description) with a >= 2x margin.</summary>
internal sealed record SoakLimits(long ManagedBytes, long PrivateBytes, long WorkingSetBytes, int Handles, int GdiObjects, int UserObjects, int Threads, int LiveImages)
{
    // Measured growth (median of last 3 minus first 3 post-warm-up samples): managed ~5 MB, private/working set <= ~25 MB,
    // handles/threads/USER <= +8 (they fall as often as they rise), GDI 0, live images 0. Limits are >= 2x those.
    public static readonly SoakLimits Navigation = new(
        ManagedBytes: 48L << 20, PrivateBytes: 150L << 20, WorkingSetBytes: 150L << 20, Handles: 40, GdiObjects: 10, UserObjects: 15, Threads: 10, LiveImages: 12);

    public static readonly SoakLimits Cycles = new(
        ManagedBytes: 48L << 20, PrivateBytes: 150L << 20, WorkingSetBytes: 150L << 20, Handles: 40, GdiObjects: 10, UserObjects: 15, Threads: 10, LiveImages: 12);

    public static readonly SoakLimits WindowLifecycle = new(
        ManagedBytes: 64L << 20, PrivateBytes: 300L << 20, WorkingSetBytes: 300L << 20, Handles: 100, GdiObjects: 60, UserObjects: 30, Threads: 20, LiveImages: 12);
}

internal static class SoakAsserts
{
    /// <summary>Median of the last three samples minus the median of the first three after warm-up (robust to one noisy sample).</summary>
    private static T Growth<T>(IReadOnlyList<SoakSample> series, Func<SoakSample, T> pick, Func<T, T, T> subtract) where T : IComparable<T>
    {
        var values = series.Skip(1).Select(pick).ToList(); // series[0] is the warm-up sample
        var head = Median(values.Take(3).ToList());
        var tail = Median(values.Skip(Math.Max(0, values.Count - 3)).ToList());
        return subtract(tail, head);

        static T Median(List<T> list)
        {
            list.Sort();
            return list[list.Count / 2];
        }
    }

    public static void AssertPlateau(IReadOnlyList<SoakSample> series, SoakLimits limits)
    {
        Assert.True(series.Count >= 6, $"need at least 6 samples, got {series.Count}");
        var failures = new List<string>();
        void Check<T>(string name, Func<SoakSample, T> pick, Func<T, T, T> sub, T limit) where T : IComparable<T>
        {
            var growth = Growth(series, pick, sub);
            if (growth.CompareTo(limit) > 0) failures.Add($"{name} grew by {growth} (limit {limit})");
        }

        Check("managed heap bytes", s => s.ManagedBytes, (a, b) => a - b, limits.ManagedBytes);
        Check("private bytes", s => s.PrivateBytes, (a, b) => a - b, limits.PrivateBytes);
        Check("working set bytes", s => s.WorkingSetBytes, (a, b) => a - b, limits.WorkingSetBytes);
        Check("handles", s => s.Handles, (a, b) => a - b, limits.Handles);
        Check("GDI objects", s => s.GdiObjects, (a, b) => a - b, limits.GdiObjects);
        Check("USER objects", s => s.UserObjects, (a, b) => a - b, limits.UserObjects);
        Check("threads", s => s.Threads, (a, b) => a - b, limits.Threads);
        Check("live decoded images", s => s.LiveImages, (a, b) => a - b, limits.LiveImages);
        Assert.True(failures.Count == 0, "Growth beyond the plateau threshold (suspected leak): " + string.Join("; ", failures));
    }

    public static void AssertWithinBudgets(IReadOnlyList<SoakSample> series)
    {
        foreach (var s in series)
        {
            Assert.True(s.CacheCapacityBytes > 0, "preview cache capacity unknown");
            Assert.True(s.CacheBytes <= s.CacheCapacityBytes,
                $"{s.Label}: preview cache holds {s.CacheBytes} bytes, over its {s.CacheCapacityBytes} budget");
            Assert.True(s.SourceBytes <= s.SourceCapacityBytes,
                $"{s.Label}: source-bytes cache holds {s.SourceBytes} bytes, over its {s.SourceCapacityBytes} budget");
            // The cache budget counts decoded pixels only; the process also holds managed copies and a baseline. Measured steady
            // state: private bytes ~1.25x the budget at a 1.3 GB budget. A 1.6x + 256 MiB ceiling catches a cache that stops evicting.
            Assert.True(s.PrivateBytes <= s.CacheCapacityBytes * 8 / 5 + (256L << 20),
                $"{s.Label}: private bytes {s.PrivateBytes} far above the {s.CacheCapacityBytes} cache budget");
            // Decoded images alive after a forced GC are the cache's entries plus a few the view/presenter/preload hold.
            Assert.True(s.LiveImages <= s.CacheCount + 12,
                $"{s.Label}: {s.LiveImages} decoded images alive but only {s.CacheCount} cached (decoded images leaked outside the cache)");
        }
    }
}

internal sealed record SoakSample(
    string Label, long ManagedBytes, long WorkingSetBytes, long PrivateBytes, int Handles, int GdiObjects, int UserObjects, int Threads,
    long CacheBytes, long CacheCapacityBytes, int CacheCount, long SourceBytes, long SourceCapacityBytes, int LiveImages, long TotalDecoded)
{
    public const string Header = "label | managedMB | wsMB | privMB | handles | gdi | user | threads | cacheMB/budgetMB (n) | srcMB/budgetMB | liveImages | decodedTotal";

    public string ToRow() => string.Create(CultureInfo.InvariantCulture,
        $"{Label} | {Mb(ManagedBytes)} | {Mb(WorkingSetBytes)} | {Mb(PrivateBytes)} | {Handles} | {GdiObjects} | {UserObjects} | {Threads} | {Mb(CacheBytes)}/{Mb(CacheCapacityBytes)} ({CacheCount}) | {Mb(SourceBytes)}/{Mb(SourceCapacityBytes)} | {LiveImages} | {TotalDecoded}");

    private static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);

    internal static SoakSample Take(string label, PhotoReview.Imaging.Caching.PreviewImageService? preview,
        PhotoReview.Imaging.Caching.SourceBytesCache? sourceBytes, SoakDecodeTracker? tracker, SoakSession.Probe probe)
    {
        SoakSession.ForceFullGc();
        var managed = GC.GetTotalMemory(forceFullCollection: true);
        using var process = Process.GetCurrentProcess();
        var gdi = (int)SoakSession.GetGuiResources(process.Handle, 0);
        var user = (int)SoakSession.GetGuiResources(process.Handle, 1);
        _ = probe;
        return new SoakSample(label, managed, process.WorkingSet64, process.PrivateMemorySize64, process.HandleCount, gdi, user, process.Threads.Count,
            preview?.CacheBytes ?? 0, preview?.CapacityBytes ?? 1, preview?.CacheCount ?? 0,
            sourceBytes?.CurrentSize ?? 0, sourceBytes?.CapacityBytes ?? 0, tracker?.LiveCount() ?? 0, tracker?.Total ?? 0);
    }
}

/// <summary>Counts decoded images that are still reachable (weak references, checked after a forced GC).</summary>
internal sealed class SoakDecodeTracker
{
    private readonly object _gate = new();
    private readonly List<WeakReference<PhotoReview.Imaging.Decoding.IDecodedImage>> _images = [];
    private long _total;

    public long Total => Interlocked.Read(ref _total);

    public void Add(PhotoReview.Imaging.Decoding.IDecodedImage image)
    {
        Interlocked.Increment(ref _total);
        lock (_gate) _images.Add(new WeakReference<PhotoReview.Imaging.Decoding.IDecodedImage>(image));
    }

    public int LiveCount()
    {
        lock (_gate)
        {
            _images.RemoveAll(w => !w.TryGetTarget(out _));
            return _images.Count;
        }
    }
}

internal sealed class SoakTrackingDecoderFactory(PhotoReview.Imaging.Decoding.IImageDecoderFactory inner, SoakDecodeTracker tracker)
    : PhotoReview.Imaging.Decoding.IImageDecoderFactory
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<DecoderBackend, PhotoReview.Imaging.Decoding.IImageDecoder> _wrapped = new();

    public PhotoReview.Imaging.Decoding.IImageDecoder Create(DecoderBackend backend) =>
        _wrapped.GetOrAdd(backend, b => new SoakTrackingDecoder(inner.Create(b), tracker));

    public bool IsRegistered(DecoderBackend backend) => inner.IsRegistered(backend);
}

internal sealed class SoakTrackingDecoder(PhotoReview.Imaging.Decoding.IImageDecoder inner, SoakDecodeTracker tracker) : PhotoReview.Imaging.Decoding.IImageDecoder
{
    public PhotoReview.Imaging.Decoding.IDecodedImage Decode(PhotoReview.Imaging.Decoding.DecodeRequest request)
    {
        var image = inner.Decode(request);
        tracker.Add(image);
        return image;
    }

    public PhotoReview.Imaging.Decoding.ImageInfo ReadInfo(string path) => inner.ReadInfo(path);
}

/// <summary>One production DI graph and view model with the preview cache squeezed so the soak actually evicts.</summary>
internal sealed partial class SoakSession
{
    internal sealed class Probe;

    [LibraryImport("user32.dll")]
    internal static partial uint GetGuiResources(nint hProcess, uint flags);

    private TestApp? _app;
    private SoakDecodeTracker _tracker = null!;

    public PhotoReview.App.ViewModels.MainViewModel ViewModel => _app!.ViewModel;
    public PhotoReview.Imaging.Caching.PreviewImageService Preview { get; private set; } = null!;
    private PhotoReview.Imaging.Caching.SourceBytesCache? SourceBytes { get; set; }

    public static SoakSession Create()
    {
        var tracker = new SoakDecodeTracker();
        var app = TestAppHost.Create(null, new TestHostHooks
        {
            // A small RAM share, clamped up by the app to the preload-window floor (window images x a fixed minimum box x
            // 4 bytes). The default window (41 images) puts that floor at ~1.3 GB, which a machine with a small decode box
            // never fills with 200 photos, so the soak silently stopped exercising eviction. A small window (6 images) makes
            // the budget a few hundred MB, so the 200-photo folder always overflows the cache and the soak always evicts.
            InitialSettings = settings =>
            {
                settings.ImageCacheRamPercent = 1;
                settings.PreloadForwardCount = 4;
                settings.PreloadBackwardCount = 1;
            },
            // The production decoder factory, plus a weak-reference tracker around every decode.
            Configure = services =>
            {
                var production = services.Last(d => d.ServiceType == typeof(IImageDecoderFactory)).ImplementationFactory!;
                services.AddSingleton<IImageDecoderFactory>(p => new SoakTrackingDecoderFactory((IImageDecoderFactory)production(p), tracker));
            },
        });
        // No window: a fixed 1280x720 preview box stands in for the viewport the shell would report (small enough that the
        // 3000-navigation soak stays inside the hang guard, large enough that 200 previews overflow the cache budget).
        app.Services.GetRequiredService<ViewportSizeSource>().TargetDecodeBox = new DecodeBox(1280, 720);
        return new SoakSession
        {
            _app = app,
            _tracker = tracker,
            Preview = app.Services.GetRequiredService<PhotoReview.Imaging.Caching.PreviewImageService>(),
            SourceBytes = app.Services.GetRequiredService<SourceBytesCachePolicy>().Cache,
        };
    }

    public async Task OpenAsync(string folder)
    {
        // The folder reopens at the position the session remembers, which can be a compare pair (no single CurrentImage),
        // so "presented" is the metrics counter moving, not CurrentImage being set.
        var vm = ViewModel;
        var before = vm.Metrics.Snapshot().PresentedImages;
        await vm.OpenFolderAsync(folder, null);
        Assert.True(
            await StaTestHost.WaitForAsync(() =>
                vm.TotalFiles > 0
                && string.Equals(Path.GetDirectoryName(vm.Catalog.Paths[0]), folder, StringComparison.OrdinalIgnoreCase)
                && vm.Metrics.Snapshot().PresentedImages > before, TimeSpan.FromSeconds(30)),
            $"folder never presented. StatusText={vm.StatusText}");
    }

    /// <summary>Lets the background preload finish so samples are taken at rest (bounded; never required to be idle).</summary>
    public async Task SettleAsync()
    {
        var idle = ViewModel.PreloadController;
        await StaTestHost.WaitForAsync(() => idle?.IsIdle ?? true, TimeSpan.FromSeconds(20));
        await StaTestHost.DrainAsync(TimeSpan.FromMilliseconds(150));
    }

    public SoakSample Sample(string label) => SoakSample.Take(label, Preview, SourceBytes, _tracker, new Probe());

    public void InstallMoveAction(string destination) => _app!.SaveSettings(settings => settings.Actions =
    [
        new ReviewAction { Name = "Soak", Shortcut = "F3", Operation = FileOperationType.Move, Destination = destination, Confirm = false },
    ]);

    public Dictionary<string, WeakReference<object>> WeakHandles() => new()
    {
        ["MainViewModel"] = new WeakReference<object>(ViewModel),
        ["PreviewImageService"] = new WeakReference<object>(Preview),
        ["PreloadController"] = new WeakReference<object>((object?)ViewModel.PreloadController ?? Preview),
    };

    /// <summary>Closes the session as the shell does and drops every reference to the graph. STA thread only.</summary>
    public Task CloseAsync()
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null) return Task.CompletedTask;
        app.Dispose();
        Preview = null!;
        SourceBytes = null;
        return Task.CompletedTask;
    }

    internal static void ForceFullGc()
    {
        for (var i = 0; i < 2; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }
}

/// <summary>Generates the 200-file folder once (a few distinct noisy 3000x2000 JPEGs, copied under many names).</summary>
public sealed class SoakFolderFixture : IAsyncLifetime, IDisposable
{
    public const int FileCount = 200;
    public const int SmallCount = 24;
    private TempRoot? _root;

    public string Dir { get; private set; } = "";
    public string SmallDir { get; private set; } = "";

    /// <summary>Index (in the catalog's current order) of the first "Q*.jpg" that has a numbered twin.</summary>
    internal static int PairIndex(PhotoReview.App.ViewModels.MainViewModel vm)
    {
        for (var i = 0; i < vm.Catalog.Count; i++)
        {
            if (Path.GetFileName(vm.Catalog.PathAt(i)).StartsWith('Q') && vm.Presenter.HasComparePair(vm.Catalog.PathAt(i))) return i;
        }
        throw new InvalidOperationException("no compare pair in the soak folder");
    }

    public async Task InitializeAsync()
    {
        _root = new TempRoot("soak-photos");
        Dir = _root.Dir("big");
        SmallDir = _root.Dir("small");
        byte[][] bases = null!;
        await StaTestHost.RunAsync(() =>
        {
            bases = Enumerable.Range(0, 6).Select(seed => MakeJpeg(3000, 2000, seed)).ToArray();
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(60));

        // 190 plain files + 5 compare pairs (Q01.jpg and "Q01 (1).jpg") = 200 files.
        for (var i = 0; i < FileCount - 10; i++)
            File.WriteAllBytes(Path.Combine(Dir, $"P{i:000}.jpg"), bases[i % bases.Length]);
        for (var i = 0; i < 5; i++)
        {
            File.WriteAllBytes(Path.Combine(Dir, $"Q{i:00}.jpg"), bases[i % bases.Length]);
            File.WriteAllBytes(Path.Combine(Dir, $"Q{i:00} (1).jpg"), bases[(i + 1) % bases.Length]);
        }
        for (var i = 0; i < SmallCount; i++)
            File.WriteAllBytes(Path.Combine(SmallDir, $"S{i:00}.jpg"), bases[i % bases.Length]);
        if (Directory.GetFiles(Dir).Length != FileCount) throw new InvalidOperationException("fixture generation produced the wrong file count");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _root?.Dispose();

    private static byte[] MakeJpeg(int width, int height, int seed)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var rng = new Random(seed * 7919 + 1);
        var noise = new byte[4096];
        rng.NextBytes(noise);
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var o = row + x * 4;
                var n = noise[(x * 31 + y * 17) & 4095] >> 3; // mild texture so the JPEG is ~1-2 MB, not 50 KB
                pixels[o] = (byte)(((x + seed * 90) >> 4) + n);
                pixels[o + 1] = (byte)((y >> 3) + n);
                pixels[o + 2] = (byte)(((x ^ y) >> 4) + seed * 20 + n);
                pixels[o + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
