using System.Globalization;
using System.Text.Json;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Localization;

namespace PhotoReview.Core.Settings;

public sealed class SettingsStore
{
    private readonly IAppPaths _appPaths;
    private readonly IFileSystem _fileSystem;
    private readonly ILog _log;
    private readonly Action<string, Exception>? _onStartupError;
    private readonly SettingsValidator _settingsValidator;
    private AppSettings _current;
    private bool _newerFileOnDisk; // the last Load saw a config.json stamped by a NEWER build: the next write backs it up first
    internal const int MaxNewerBackups = 3;
    private readonly object _persistGate = new(); // RP-SETTINGS-HARDEN-01 (Rust P-466 (4)): one write at a time, so Current always matches the file
    private bool _keepCorruptFile; // the corrupt config.json could not be backed up: never overwrite the only copy this session

    public AppSettings Current => _current;

    /// <summary>
    /// The key-name validator this store's <see cref="ValidateShortcuts"/> uses (AR11a: replaces the old static
    /// <c>AppSettings.Validator</c>). Defaults to a permissive fallback (any non-blank name) when the caller does not
    /// have a platform-specific one (e.g. <c>WpfKeyNameValidator</c>, wired in <c>App.ConfigureServices</c>).
    /// </summary>
    public IKeyNameValidator KeyNames { get; }

    /// <summary>
    /// Names of the settings the last <see cref="Load"/> had to reset because <c>config.json</c> held unusable values
    /// (R2-F-04); empty when the file was valid. The app shows a one-time warning for them.
    /// </summary>
    public IReadOnlyList<string> LastLoadRepairs { get; private set; } = [];
    public event EventHandler<AppSettings>? Changed;

    public SettingsStore(
        IAppPaths appPaths,
        IFileSystem fileSystem,
        ILog log,
        Action<string, Exception>? onStartupError = null,
        IKeyNameValidator? keyNameValidator = null)
    {
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _onStartupError = onStartupError;
        KeyNames = keyNameValidator ?? new SimpleKeyNameValidator();
        _settingsValidator = new SettingsValidator(KeyNames);
        _current = new AppSettings();
    }

    /// <summary>
    /// AR11a: replaces the old static <c>AppSettings.ValidateShortcuts</c> -- uses this store's <see cref="KeyNames"/>
    /// instead of a process-wide mutable static.
    /// </summary>
    public string? ValidateShortcuts(AppSettings settings) => _settingsValidator.ValidateShortcuts(settings);

    /// <summary>Permissive fallback used when a caller does not wire a platform-specific <see cref="IKeyNameValidator"/>.</summary>
    private sealed class SimpleKeyNameValidator : IKeyNameValidator
    {
        public bool IsValidKeyName(string keyName) => !string.IsNullOrWhiteSpace(keyName);
    }

    // A transient lock (antivirus scan, a sibling instance mid-rename) must not demote the whole session to defaults: retry the
    // read a few times with a short back-off, then let the caller degrade exactly as before.
    private static readonly int[] ReadRetryDelaysMs = [50, 100, 200, 400];

    private string ReadAllTextWithRetry(string filePath)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return _fileSystem.ReadAllText(filePath);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < ReadRetryDelaysMs.Length)
            {
                _log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"config.json read failed ({ex.GetType().Name}), retrying: {ex.Message}"));
                Thread.Sleep(ReadRetryDelaysMs[attempt]);
            }
        }
    }

    public AppSettings Load(string? path = null)
    {
        var filePath = path ?? _appPaths.ConfigFile;
        LastLoadRepairs = [];
        _keepCorruptFile = false;
        _newerFileOnDisk = false;
        AppSettings? ready = null;
        var backedUp = false; // the salvage path already kept the original: no second backup for the same file
        try
        {
            if (_fileSystem.FileExists(filePath))
            {
                var json = ReadAllTextWithRetry(filePath);
                var parsed = ParseText(json); // the shared parse pipeline (also used by Settings > Import); throws JsonException for an unreadable file
                var loaded = parsed.Settings;
                if (parsed.SalvageCause is { } salvageCause)
                {
                    // One mistyped value (e.g. "ClickZoomPercent": "abc") must not throw away the user's actions and shortcuts:
                    // ParseText kept every property that reads fine and reset only the unusable ones; keep the original as a backup.
                    LogStartupError("config.json has unreadable values (" + string.Join(", ", parsed.Salvaged) + "); the rest was kept", salvageCause);
                    try
                    {
                        _fileSystem.Copy(filePath, UniqueBackupPath(filePath));
                        backedUp = true;
                    }
                    catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
                    {
                        _keepCorruptFile = path is null; // never overwrite the only copy of the unreadable values
                        LogStartupError("Could not back up config.json with unreadable values", copyEx);
                    }
                }
                if (parsed.ResetSettings.Count > 0)
                    _log.Warn("config.json had invalid values, reset to defaults: " + string.Join(", ", parsed.ResetSettings));
                if (parsed.DisabledShortcuts.Count > 0)
                    _log.Info("Optional shortcuts disabled because their key is already bound: " + string.Join(", ", parsed.DisabledShortcuts));
                // The startup dialog lists LastLoadRepairs (resets + "Shortcuts.<name>" entries): the user must not silently lose a shortcut.
                LastLoadRepairs = parsed.Repairs;
                _current = loaded;
                _newerFileOnDisk = path is null && loaded.ConfigVersion > AppSettings.CurrentConfigVersion;
                // Write the repaired settings back once so the start-up dialog does not repeat on every launch (the repairs
                // are recomputed from the file on each Load). Only the default file is rewritten; Changed is raised once below, after the
                // try (R23: a throwing handler must be neither mistaken for a failed write nor invoked twice).
                // A file from a NEWER build is never rewritten: persisting would drop its unknown fields and stamp the older version.
                if (LastLoadRepairs.Count > 0 && path is null && loaded.ConfigVersion <= AppSettings.CurrentConfigVersion)
                {
                    // F06: normalized values (clamped, reset, a shortcut disabled) overwrite the user's original text, so keep it first;
                    // when the backup fails the file stays untouched and the repairs live in memory only (Persist honours _keepCorruptFile).
                    if (!backedUp)
                    {
                        try
                        {
                            _fileSystem.Copy(filePath, UniqueBackupPath(filePath, "repaired"));
                        }
                        catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
                        {
                            _keepCorruptFile = true; // path is null in this branch
                            LogStartupError("Could not back up config.json before writing repairs", copyEx);
                        }
                    }
                    TryPersistRepairs(loaded);
                }
                ready = _current; // RV-S04: Changed is raised after the try, so a throwing handler cannot be mistaken for an IO failure
            }
        }
        catch (JsonException ex)
        {
            LogStartupError("Corrupt config.json detected, resetting to defaults", ex);
            try
            {
                _fileSystem.Copy(filePath, UniqueBackupPath(filePath));
            }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
            {
                // The corrupt file could not be preserved: keep defaults in memory and do not overwrite the only copy.
                LogStartupError("Could not back up corrupt config.json, using in-memory defaults for this session", copyEx);
                _keepCorruptFile = path is null;
                _current = new AppSettings();
                Changed?.Invoke(this, _current);
                return _current;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogStartupError("Config.json inaccessible, using in-memory defaults for this session", ex);
            _keepCorruptFile = path is null; // a briefly locked but valid config must not be replaced by defaults on the next Save
            _current = new AppSettings();
            Changed?.Invoke(this, _current);
            return _current;
        }

        if (ready is not null)
        {
            Changed?.Invoke(this, ready);
            return ready;
        }

        var settings = new AppSettings();
        if (path is null)
        {
            try
            {
                Persist(settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // First run / corrupt config: a failed default write (disk full, locked or read-only folder) must not fail startup.
                LogStartupError("Could not write default config.json, using in-memory defaults for this session", ex);
                _current = settings;
            }
            Changed?.Invoke(this, _current); // R23: after the try, exactly once, whether or not the write succeeded
        }
        else
        {
            _current = settings;
            Changed?.Invoke(this, _current);
        }
        return _current;
    }

    /// <summary>Saves the repaired settings; false (nothing thrown) when the file cannot be written, so the repairs stay in memory only.</summary>
    private bool TryPersistRepairs(AppSettings repaired)
    {
        try
        {
            Persist(repaired);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogStartupError("Could not write the repaired config.json; the repairs apply to this session only", ex);
            return false;
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Persist(settings);
        Changed?.Invoke(this, _current);
    }

    /// <summary>Writes <paramref name="settings"/> (or keeps them in memory only) and makes them current; never raises <see cref="Changed"/>,
    /// so a caller can separate the write's own IO failures from a subscriber's exception (R23).</summary>
    private void Persist(AppSettings settings)
    {
        lock (_persistGate) PersistLocked(settings);
    }

    private void PersistLocked(AppSettings settings)
    {
        if (_keepCorruptFile)
        {
            _log.Warn("Settings kept in memory only: config.json is preserved untouched because it could not be read or backed up");
            _current = settings;
            return;
        }
        var filePath = _appPaths.ConfigFile;
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            _fileSystem.CreateDirectory(dir);
        }

        // RP-SETTINGS-BACKUP-01: a failed backup refuses the Save (IOException, config.json untouched, flag kept so the next
        // Save retries the backup); the flag is cleared only after the rewrite below succeeded.
        if (_newerFileOnDisk) BackupNewerConfig(filePath);

        ShortcutKeyCanonical.CanonicalizeAll(settings); // Q-R25: always saved canonical
        ExternalEditors.Reconcile(settings); // FEAT-EXTERNAL-EDITORS: the legacy path always mirrors the default editor
        settings.ConfigVersion = AppSettings.CurrentConfigVersion;
        var json = JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings);
        _fileSystem.WriteAllTextAtomic(filePath, json, durable: true);

        _newerFileOnDisk = false; // the file is now the current version
        _current = settings;
    }

    /// <summary>
    /// Keeps the verbatim bytes of a config.json written by a newer build as <c>config.json.newer-yyyyMMddHHmmss</c> (unique name,
    /// newest <see cref="MaxNewerBackups"/> kept) before it is overwritten with the current version. A failure to make the copy is
    /// logged and rethrown, so the Save is refused and the newer file stays untouched (same rule as the Load salvage/repair backups);
    /// only pruning old backups is best effort (warning, never blocks the Save).
    /// </summary>
    private void BackupNewerConfig(string filePath)
    {
        string backup;
        try
        {
            if (!_fileSystem.FileExists(filePath)) return;
            backup = NewerBackupPath(filePath);
            _fileSystem.Copy(filePath, backup);
            _log.Info("config.json from a newer build backed up before being overwritten: " + backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn("Could not back up the newer-build config.json; the Save is refused and config.json is left untouched: " + ex.Message);
            throw; // keep every existing backup: nothing new was added
        }
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir)) return;
            var prefix = Path.GetFileName(filePath) + ".newer-";
            var stale = _fileSystem.EnumerateFiles(dir, Path.GetFileName(filePath) + ".newer-*")
                // RP-SETTINGS-HARDEN-01 (Rust P-466 (1)): the backup just made is never pruned, even when the clock moved back and its
                // stamp sorts below older ones; the older backups compete for the remaining slots.
                .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.Ordinal) && !string.Equals(f, backup, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => NewerBackupSortKey(Path.GetFileName(f)[prefix.Length..]).Stamp, StringComparer.Ordinal)
                .ThenByDescending(f => NewerBackupSortKey(Path.GetFileName(f)[prefix.Length..]).Counter)
                .Skip(MaxNewerBackups - 1)
                .ToList();
            foreach (var old in stale)
            {
                try { _fileSystem.Delete(old); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.Warn("Could not delete an old newer-build config backup: " + ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn("Could not prune old newer-build config backups: " + ex.Message);
        }
    }

    /// <summary>
    /// <c>config.json.newer-&lt;stamp&gt;</c>, or <c>...-N</c> with N above every counter already used in the same second, so the
    /// newest backup always sorts last even after older ones were pruned (a plain "first free suffix" would reuse a freed name).
    /// </summary>
    private string NewerBackupPath(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        var name = Path.GetFileName(filePath);
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var stem = filePath + ".newer-" + stamp;
        if (string.IsNullOrEmpty(dir)) return stem;
        var prefix = name + ".newer-";
        var max = 0;
        foreach (var existing in _fileSystem.EnumerateFiles(dir, prefix + stamp + "*"))
        {
            var file = Path.GetFileName(existing);
            if (!file.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var key = NewerBackupSortKey(file[prefix.Length..]);
            if (key.Stamp == stamp && key.Counter > max) max = key.Counter;
        }
        return max == 0 ? stem : stem + "-" + (max + 1).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>"yyyyMMddHHmmss" or "yyyyMMddHHmmss-N" (N from <see cref="UniqueBackupPath"/>) to a sortable (stamp, N).</summary>
    private static (string Stamp, int Counter) NewerBackupSortKey(string suffix)
    {
        var dash = suffix.IndexOf('-');
        if (dash < 0) return (suffix, 1);
        return int.TryParse(suffix[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? (suffix[..dash], n)
            : (suffix, 0);
    }

    /// <summary>
    /// Reads <paramref name="json"/> property by property so that unusable values are skipped instead of failing the
    /// whole file. False when the text is not a JSON object at all (then the caller treats the file as corrupt).
    /// </summary>
    private static bool TrySalvage(string json, out AppSettings settings, out IReadOnlyList<string> unusable)
    {
        settings = new AppSettings();
        var bad = new List<string>();
        unusable = bad;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var typeInfo = AppSettingsJsonContext.Default.AppSettings;
            foreach (var element in doc.RootElement.EnumerateObject())
            {
                var info = typeInfo.Properties.FirstOrDefault(p => string.Equals(p.Name, element.Name, StringComparison.Ordinal));
                if (info?.Set is null) continue; // unknown property
                try
                {
                    var value = JsonSerializer.Deserialize(element.Value, info.PropertyType, AppSettingsJsonContext.Default);
                    if (value is null && info.PropertyType.IsValueType) throw new JsonException("null for a value type");
                    info.Set(settings, value);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                {
                    bad.Add(element.Name);
                }
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Second resolution is not unique when the app crash-loops on a bad file: never overwrite (or fail on) an earlier backup.
    private string UniqueBackupPath(string filePath, string kind = "corrupt")
    {
        var stem = filePath + "." + kind + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var candidate = stem;
        for (var i = 2; i < 100 && _fileSystem.FileExists(candidate); i++) candidate = stem + "-" + i.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    private void LogStartupError(string message, Exception ex)
    {
        if (_onStartupError is not null)
        {
            _onStartupError(message, ex);
        }
        else
        {
            _log.Error(message, ex);
        }
    }

    /// <summary>
    /// AR11a: deserializes a config.json-shaped string and applies the same post-processing <see cref="Load"/>
    /// does (migrate + fill in missing <see cref="AppSettings.Shortcuts"/>/<see cref="AppSettings.Actions"/>), without
    /// touching disk. Internal test seam (<c>InternalsVisibleTo PhotoReview.Core.Tests</c>) for fixture-driven
    /// migration tests that used to go through the now-removed <c>AppSettings.Load(path)</c>.
    /// </summary>
    internal static AppSettings Parse(string json)
    {
        var loaded = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        FinishDeserialize(loaded, json);
        return loaded;
    }

    /// <summary>
    /// The ONE parse pipeline for a config.json-shaped text, shared by <see cref="Load"/> and Settings > Import (no disk
    /// access): deserialize (on a <see cref="JsonException"/> salvage property by property), mark an unversioned file as
    /// legacy, migrate, normalize (out-of-range values and unparsable enums reset to defaults) and turn off optional
    /// shortcuts whose key is already bound. Missing keys keep their defaults. Throws <see cref="JsonException"/> when the
    /// text is not a JSON object at all (empty, garbage, an array...).
    /// </summary>
    public static SettingsParseResult ParseText(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        AppSettings loaded;
        IReadOnlyList<string> salvaged = [];
        JsonException? cause = null;
        var isNull = false;
        try
        {
            var deserialized = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings);
            isNull = deserialized is null;
            loaded = deserialized ?? new();
        }
        catch (JsonException ex) when (TrySalvage(json, out var salvagedSettings, out var unusable))
        {
            loaded = salvagedSettings;
            salvaged = unusable;
            cause = ex;
        }
        FinishDeserialize(loaded, json);
        IReadOnlyList<string> reset = [.. salvaged, .. SettingsNormalizer.Normalize(loaded).Except(salvaged, StringComparer.Ordinal)];
        var disabled = SettingsNormalizer.DisableConflictingOptionalShortcuts(loaded);
        return new SettingsParseResult(loaded, salvaged, reset, disabled, cause, isNull);
    }

    private static void FinishDeserialize(AppSettings loaded, string json)
    {
        MarkUnversionedAsLegacy(loaded, json);
        Migrate(loaded, UiLanguageDeclared(json));
        loaded.Shortcuts ??= ShortcutMappings.Default();
        loaded.Actions ??= ReviewAction.Defaults();
    }

    /// <summary>
    /// <see cref="AppSettings.ConfigVersion"/> defaults to the current version, so a pre-versioned config (no key) would
    /// deserialize as current and skip every migration (Q-L1: such users must keep the Vietnamese UI). Peek at the raw JSON.
    /// </summary>
    private static void MarkUnversionedAsLegacy(AppSettings loaded, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("ConfigVersion", out _))
                loaded.ConfigVersion = 1;
        }
        catch (JsonException)
        {
            // Not parseable here: leave the version as deserialized.
        }
    }

    /// <summary>True when the raw JSON object spells out <c>UiLanguage</c>: a user (or a hand-written import) who named a language
    /// must keep it even when the file predates the setting, so the pre-v3 "vi" default only fills an absent property.</summary>
    private static bool UiLanguageDeclared(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("UiLanguage", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Migrates an in-memory settings object: with no raw text to inspect, a blank or "auto" language counts as not chosen.</summary>
    public static void Migrate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Migrate(settings, !string.IsNullOrWhiteSpace(settings.UiLanguage)
            && !string.Equals(settings.UiLanguage, LanguageLoader.AutoCode, StringComparison.OrdinalIgnoreCase));
    }

    private static void Migrate(AppSettings settings, bool uiLanguageDeclared)
    {
        if (settings.ConfigVersion < 2)
        {
            settings.Actions ??= ReviewAction.Defaults();
        }
        if (settings.ConfigVersion < 3)
        {
            // Q-L1 (ADR 0006): the UI was Vietnamese-only before version 3; existing users keep it. A file that names a
            // language itself (hand-written or imported) keeps that language.
            if (!uiLanguageDeclared) settings.UiLanguage = "vi";
        }
        if (settings.ConfigVersion < 4)
        {
            // FEAT-EXTERNAL-EDITORS: the single ExternalEditorPath becomes the first (default) entry of the editors list.
            ExternalEditors.Reconcile(settings);
        }
        if (settings.ConfigVersion < AppSettings.CurrentConfigVersion)
        {
            settings.ConfigVersion = AppSettings.CurrentConfigVersion;
        }
        if (string.IsNullOrWhiteSpace(settings.UiLanguage)) settings.UiLanguage = LanguageLoader.AutoCode;
        settings.Actions ??= ReviewAction.Defaults();
        settings.Shortcuts ??= ShortcutMappings.Default();
        // A config without the hidden-items list: carry the three legacy Show*MenuItems flags over into it (explicit migration).
        settings.HiddenContextMenuItems ??= ContextMenuItems.ToStored(ContextMenuItems.LegacyHidden(settings));
    }
}
