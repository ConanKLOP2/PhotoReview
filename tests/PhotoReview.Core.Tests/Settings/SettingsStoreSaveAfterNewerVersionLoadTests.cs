using System.Text.Json;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.Tests.Fakes;

namespace PhotoReview.Core.Tests.Settings;

/// <summary>
/// Audit C-04. A config.json written by a NEWER build (ConfigVersion greater than <see cref="AppSettings.CurrentConfigVersion"/>)
/// is left untouched by <see cref="SettingsStore.Load"/>; the first <see cref="SettingsStore.Save"/> in this older build rewrites
/// it as the current version (unknown fields are dropped), so it first keeps the verbatim original as
/// <c>config.json.newer-yyyyMMddHHmmss</c> (unique name, newest 3 kept). A failed backup refuses the Save (RP-SETTINGS-BACKUP-01).
/// </summary>
public sealed class SettingsStoreSaveAfterNewerVersionLoadTests
{
    private const string Newer = """{"ConfigVersion":99,"FutureField":123,"UiLanguage":"en","ClickZoomPercent":250}""";

    private readonly InMemoryFileSystem _fs = new();
    private readonly AppPaths _paths = new(@"C:\Users\test\AppData\Local");

    private SettingsStore NewStore(Action<string, Exception>? onStartupError = null) => new(_paths, _fs, NullLog.Instance, onStartupError);

    private List<string> Siblings() =>
        _fs.EnumerateFiles(Path.GetDirectoryName(_paths.ConfigFile)!, "*").Where(f => f != _paths.ConfigFile).ToList();

    private List<string> NewerBackups() =>
        Siblings().Where(f => Path.GetFileName(f).StartsWith("config.json.newer-", StringComparison.Ordinal)).ToList();

    private void LoadAndSave(string fileText)
    {
        _fs.AddFile(_paths.ConfigFile, fileText);
        var store = NewStore();
        store.Save(store.Load());
    }

    [Fact(DisplayName = "C-04: Save after loading a newer-build config rewrites it as the current version and drops unknown fields")]
    public void Save_AfterLoadingNewerVersion_WritesCurrentVersionWithoutUnknownFields()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var store = NewStore();
        var loaded = store.Load();
        Assert.Equal(99, loaded.ConfigVersion); // Load keeps the newer stamp in memory...
        Assert.Equal(Newer, _fs.ReadAllText(_paths.ConfigFile)); // ...and does not touch the file
        Assert.Empty(Siblings()); // Load itself makes no backup

        loaded.ClickZoomPercent = 300;
        store.Save(loaded);

        var written = _fs.ReadAllText(_paths.ConfigFile);
        using var doc = JsonDocument.Parse(written);
        Assert.Equal(AppSettings.CurrentConfigVersion, doc.RootElement.GetProperty("ConfigVersion").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("FutureField", out _));
        Assert.Equal(300, doc.RootElement.GetProperty("ClickZoomPercent").GetInt32());
        Assert.Equal(AppSettings.CurrentConfigVersion, store.Current.ConfigVersion);
    }

    [Fact(DisplayName = "C-04: that overwrite first keeps a byte-for-byte config.json.newer-<stamp> backup and raises no startup error")]
    public void Save_AfterLoadingNewerVersion_KeepsVerbatimBackupOfTheOriginal()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var errors = 0;
        var store = NewStore((_, _) => errors++);
        var loaded = store.Load();
        Assert.Empty(store.LastLoadRepairs);

        store.Save(loaded);

        var backup = Assert.Single(NewerBackups());
        Assert.Matches(@"^config\.json\.newer-\d{14}$", Path.GetFileName(backup));
        Assert.Equal(Path.GetDirectoryName(_paths.ConfigFile), Path.GetDirectoryName(backup));
        Assert.Equal(Newer, _fs.ReadAllText(backup));
        Assert.Equal(0, errors);
        Assert.Empty(store.LastLoadRepairs);
    }

    [Fact(DisplayName = "C-04: a second Save of the same store does not back up again (the file is already the current version)")]
    public void Save_Twice_BacksUpOnlyTheNewerOriginal()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var store = NewStore();
        var loaded = store.Load();
        store.Save(loaded);
        store.Save(loaded);

        var backup = Assert.Single(NewerBackups());
        Assert.Equal(Newer, _fs.ReadAllText(backup));
    }

    [Theory(DisplayName = "C-04: no backup when the file version equals or is below the app version")]
    [InlineData(AppSettings.CurrentConfigVersion)]
    [InlineData(2)]
    [InlineData(1)]
    public void Save_FileNotNewer_MakesNoBackup(int version)
    {
        LoadAndSave("{\"ConfigVersion\":" + version + ",\"ClickZoomPercent\":250}");

        Assert.Empty(NewerBackups());
    }

    [Fact(DisplayName = "C-04: two newer-file Saves in the same second get unique backup names and keep both originals")]
    public void Save_TwiceInSameSecond_UsesUniqueNames()
    {
        var first = Newer.Replace("123", "1");
        var second = Newer.Replace("123", "2");
        LoadAndSave(first);
        LoadAndSave(second);

        var contents = NewerBackups().Select(f => _fs.ReadAllText(f)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.Equal([first, second], contents);
        Assert.Equal(2, NewerBackups().Select(f => Path.GetFileName(f)).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact(DisplayName = "C-04: only the 3 newest config.json.newer-* backups are kept; other files are untouched")]
    public void Save_ManyTimes_KeepsAtMostThreeNewestBackups()
    {
        var corrupt = _paths.ConfigFile + ".corrupt-20200101000000";
        _fs.AddFile(corrupt, "keep me");
        for (var i = 1; i <= 5; i++) LoadAndSave(Newer.Replace("123", i.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var contents = NewerBackups().Select(f => _fs.ReadAllText(f)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.Equal([Newer.Replace("123", "3"), Newer.Replace("123", "4"), Newer.Replace("123", "5")], contents);
        Assert.True(_fs.FileExists(corrupt));
    }

    [Fact(DisplayName = "RP-SETTINGS-HARDEN-01: the backup just made survives the prune even when the clock moved back")]
    public void Save_WhenOlderBackupsHaveFutureStamps_KeepsTheNewBackupAndTheTwoNewestOlderOnes()
    {
        var dir = Path.GetDirectoryName(_paths.ConfigFile)!;
        foreach (var stamp in new[] { "29990101000000", "29990101000001", "29990101000002", "29990101000003" })
            _fs.AddFile(Path.Combine(dir, "config.json.newer-" + stamp), "old " + stamp);

        LoadAndSave(Newer.Replace("123", "777"));

        var names = NewerBackups().Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(3, names.Count);
        Assert.Contains("config.json.newer-29990101000003", names);
        Assert.Contains("config.json.newer-29990101000002", names);
        var fresh = Assert.Single(NewerBackups(), f => !Path.GetFileName(f).Contains("2999", StringComparison.Ordinal));
        Assert.Equal(Newer.Replace("123", "777"), _fs.ReadAllText(fresh)); // the file we just backed up is the one the Save must never lose
    }

    [Fact(DisplayName = "RP-SETTINGS-HARDEN-01: concurrent Saves leave Current equal to what is on disk")]
    public async Task Save_Concurrently_CurrentMatchesTheFileOnDisk()
    {
        _fs.AddFile(_paths.ConfigFile, "{}");
        var store = NewStore();
        store.Load();
        for (var round = 0; round < 20; round++)
        {
            using var start = new Barrier(8);
            var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                start.SignalAndWait(TimeSpan.FromSeconds(10));
                store.Save(new AppSettings { ClickZoomPercent = 200 + round * 5 + i });
            })).ToArray();
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

            using var doc = JsonDocument.Parse(_fs.ReadAllText(_paths.ConfigFile));
            Assert.Equal(store.Current.ClickZoomPercent, doc.RootElement.GetProperty("ClickZoomPercent").GetInt32());
        }
    }

    [Fact(DisplayName = "RP-SETTINGS-BACKUP-01: a failing backup refuses the Save and leaves config.json byte for byte")]
    public void Save_WhenBackupFails_RefusesTheSaveAndKeepsTheNewerFile()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var store = NewStore();
        var loaded = store.Load();
        var before = store.Current;
        var raised = 0;
        store.Changed += (_, _) => raised++;
        var changed = new AppSettings { ClickZoomPercent = 310 };
        _fs.CopyHook = (_, _) => new IOException("disk full");

        Assert.Throws<IOException>(() => store.Save(changed));

        Assert.Equal(Newer, _fs.ReadAllText(_paths.ConfigFile));
        Assert.Empty(NewerBackups());
        Assert.Equal(0, raised);
        Assert.Same(before, store.Current);
    }

    [Fact(DisplayName = "RP-SETTINGS-BACKUP-01: after a refused Save the next Save retries the backup, then rewrites the file")]
    public void Save_AfterRefusedBackup_NextSaveBacksUpAndWrites()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var store = NewStore();
        var loaded = store.Load();
        _fs.CopyHook = (_, _) => new IOException("disk full");
        Assert.Throws<IOException>(() => store.Save(loaded));
        _fs.CopyHook = null;

        loaded.ClickZoomPercent = 310;
        store.Save(loaded);

        Assert.Equal(Newer, _fs.ReadAllText(Assert.Single(NewerBackups())));
        using var doc = JsonDocument.Parse(_fs.ReadAllText(_paths.ConfigFile));
        Assert.Equal(AppSettings.CurrentConfigVersion, doc.RootElement.GetProperty("ConfigVersion").GetInt32());
        Assert.Equal(310, doc.RootElement.GetProperty("ClickZoomPercent").GetInt32());
    }

    [Fact(DisplayName = "RP-SETTINGS-BACKUP-01: backup done but the rewrite fails keeps the flag, so the next Save backs up again")]
    public void Save_WhenWriteFailsAfterBackup_KeepsTheFlagForTheNextSave()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var store = NewStore();
        var loaded = store.Load();
        _fs.WriteHook = path => path == _paths.ConfigFile ? new IOException("locked") : null;
        Assert.Throws<IOException>(() => store.Save(loaded));
        Assert.Single(NewerBackups());
        _fs.WriteHook = null;

        store.Save(loaded);

        Assert.Equal(2, NewerBackups().Count);
        using var doc = JsonDocument.Parse(_fs.ReadAllText(_paths.ConfigFile));
        Assert.Equal(AppSettings.CurrentConfigVersion, doc.RootElement.GetProperty("ConfigVersion").GetInt32());
    }

    [Fact(DisplayName = "C-04: a second Load after the Save sees the current version and keeps the known fields")]
    public void Load_AfterSaveOfNewerVersionFile_ReadsBackCurrentVersion()
    {
        _fs.AddFile(_paths.ConfigFile, Newer);
        var first = NewStore();
        first.Save(first.Load());

        var second = NewStore();
        var reloaded = second.Load();

        Assert.Equal(AppSettings.CurrentConfigVersion, reloaded.ConfigVersion);
        Assert.Equal(250, reloaded.ClickZoomPercent);
        Assert.Empty(second.LastLoadRepairs);
    }

    [Fact(DisplayName = "C-04: Save stamps the current version even when the in-memory settings carry another one")]
    public void Save_AlwaysStampsCurrentConfigVersion()
    {
        var store = NewStore();
        var settings = new AppSettings { ConfigVersion = 99 };

        store.Save(settings);

        using var doc = JsonDocument.Parse(_fs.ReadAllText(_paths.ConfigFile));
        Assert.Equal(AppSettings.CurrentConfigVersion, doc.RootElement.GetProperty("ConfigVersion").GetInt32());
    }
}
