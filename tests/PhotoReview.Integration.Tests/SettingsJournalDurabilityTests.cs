using System.IO;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using PhotoReview.App.Presenters;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.IO;
using PhotoReview.Core.Model;
using PhotoReview.Integration.Tests.Infrastructure;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// TEST-06 (ADR 0007, IO03): the Settings "journal durability" radio, through Save, the SettingsStore and the
/// journal's settings delegate, down to the <c>durable</c> flag the journal passes to
/// <see cref="IFileSystem.OpenAppend(string, bool)"/> when a real Move is executed. Runs on the production
/// composition graph (<see cref="TestAppHost"/>) with a temp data root; only <see cref="IFileSystem"/> is
/// replaced by a recording pass-through.
/// </summary>
[Trait("Category", "UI")]
[Collection("GlobalState")]
public sealed class SettingsJournalDurabilityTests
{
    [Fact(DisplayName = "PowerLossSafe selected in Settings makes journal writes durable; selecting Fast turns it off again")]
    public async Task PowerLossSafe_SelectedInSettings_JournalWritesDurably()
    {
        using var root = new TempRoot("settings-journal");
        using var dataRoot = new DataRootFixture();
        var images = root.Dir("images");
        var dest = root.Dir("dest");
        File.WriteAllBytes(Path.Combine(images, "a.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(images, "b.jpg"), [4, 5, 6]);

        var recorder = AppendRecorder.Create(new PhysicalFileSystem(), out var appends);

        await StaTestHost.RunAsync(async () =>
        {
            using var app = TestAppHost.Create(null, new TestHostHooks { Configure = services => services.AddSingleton(recorder) });
            var store = app.SettingsStore;
            var service = app.Services.GetRequiredService<FileActionService>();
            var journalFile = app.Services.GetRequiredService<IAppPaths>().JournalFile;

            // Nothing selected yet: the default is Fast.
            Assert.Equal(JournalDurability.Fast, store.Current.JournalDurability);

            SaveFromSettingsDialog(store, safe: true);
            Assert.Equal(JournalDurability.PowerLossSafe, store.Current.JournalDurability);
            var safeFlags = await MoveAndGetJournalFlagsAsync(service, appends, journalFile, Path.Combine(images, "a.jpg"), dest);
            Assert.NotEmpty(safeFlags);
            Assert.All(safeFlags, durable => Assert.True(durable, "PowerLossSafe was selected in Settings but a journal write was not durable."));

            SaveFromSettingsDialog(store, safe: false);
            Assert.Equal(JournalDurability.Fast, store.Current.JournalDurability);
            var fastFlags = await MoveAndGetJournalFlagsAsync(service, appends, journalFile, Path.Combine(images, "b.jpg"), dest);
            Assert.NotEmpty(fastFlags);
            Assert.All(fastFlags, durable => Assert.False(durable, "Fast was selected in Settings but a journal write was durable."));
        });
    }

    private static async Task<List<bool>> MoveAndGetJournalFlagsAsync(
        FileActionService service, List<(string Path, bool Durable)> appends, string journalFile, string source, string dest)
    {
        lock (appends) appends.Clear();
        var result = await service.ExecuteAsync(new FileActionRequest(source, FileOperationType.Move, dest));
        Assert.True(result.Succeeded, result.Error);
        lock (appends)
            return [.. appends.Where(a => string.Equals(a.Path, journalFile, StringComparison.OrdinalIgnoreCase)).Select(a => a.Durable)];
    }

    /// <summary>What the Settings dialog does on OK: load the form from the store, pick the radio, save through the presenter.</summary>
    private static void SaveFromSettingsDialog(SettingsStore store, bool safe)
    {
        var presenter = new SettingsPresenter(store.Current, store, physicalMemoryBytes: 16L << 30);
        var state = presenter.LoadFields();
        state.JournalSafe = safe;
        Assert.Equal(SettingsSaveOutcome.Saved, presenter.TrySave(state).Outcome);
    }

    /// <summary>Pass-through <see cref="IFileSystem"/> that records every OpenAppend(path, durable) call.</summary>
    public class AppendRecorder : DispatchProxy
    {
        private IFileSystem _inner = null!;
        private List<(string Path, bool Durable)> _appends = null!;

        internal static IFileSystem Create(IFileSystem inner, out List<(string Path, bool Durable)> appends)
        {
            var proxy = Create<IFileSystem, AppendRecorder>();
            var recorder = (AppendRecorder)(object)proxy;
            recorder._inner = inner;
            recorder._appends = appends = [];
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IFileSystem.OpenAppend) && args is [string path, bool durable])
                lock (_appends) _appends.Add((path, durable));
            try { return targetMethod.Invoke(_inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
