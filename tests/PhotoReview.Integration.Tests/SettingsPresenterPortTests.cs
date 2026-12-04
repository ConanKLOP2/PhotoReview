using System.IO;
using System.Reflection;
using System.Text.Json;
using PhotoReview.App.Presenters;
using PhotoReview.Core;
using PhotoReview.Core.Abstractions;
using PhotoReview.Core.Diagnostics;
using PhotoReview.Core.IO;
using PhotoReview.Core.Model;

namespace PhotoReview.Integration.Tests;

/// <summary>
/// Invariants of the Settings dialog that its drawing-free <see cref="SettingsPresenter"/> owns: Restore defaults, what
/// survives a Save, which input a Save refuses, and import/export of the whole settings file.
/// </summary>
[Collection("GlobalState")]
public sealed class SettingsPresenterPortTests
{
    private static SettingsPresenter NewPresenter(AppSettings settings, SettingsStore? store = null) =>
        new(settings, store, physicalMemoryBytes: 16L << 30);

    private static SettingsSaveResult Save(SettingsPresenter presenter, Action<SettingsFormState> edit)
    {
        var state = presenter.LoadFields();
        edit(state);
        return presenter.TrySave(state);
    }

    // ---- Restore defaults ----

    [Fact(DisplayName = "Restore defaults re-enables both compare options in the settings and in the form")]
    public void RestoreDefaults_ReEnablesCompareOptions()
    {
        var presenter = NewPresenter(new AppSettings { CompareHashEnabled = false, CompareSizeEnabled = false });
        Assert.False(presenter.LoadFields().CompareHashEnabled);

        var state = presenter.ApplyDefaults();

        Assert.True(presenter.Settings.CompareHashEnabled);
        Assert.True(presenter.Settings.CompareSizeEnabled);
        Assert.True(state.CompareHashEnabled);
        Assert.True(state.CompareSizeEnabled);
    }

    [Fact(DisplayName = "Restore defaults selects the default decoder (WicDirect) and hides the EXIF line")]
    public void RestoreDefaults_UsesDecoderAndExifDefaults()
    {
        var presenter = NewPresenter(new AppSettings { DecoderBackend = DecoderBackend.Wpf, ShowExifInfo = true });

        var state = presenter.ApplyDefaults();

        Assert.Equal(new AppSettings().DecoderBackend, presenter.Settings.DecoderBackend);
        Assert.Equal(DecoderBackend.WicDirect, presenter.Settings.DecoderBackend);
        Assert.False(presenter.Settings.ShowExifInfo);
        Assert.Equal(NewPresenter(new AppSettings()).LoadFields().DecoderBackendIndex, state.DecoderBackendIndex);
        Assert.False(state.ShowExifInfo);
    }

    /// <summary>
    /// Properties Restore defaults intentionally leaves untouched, each with a one-line reason. Everything else on
    /// <see cref="AppSettings"/> must be reset by <see cref="SettingsPresenter.ApplyDefaults"/> -- the regression net for
    /// "a new setting was added but Restore defaults forgot to reset it".
    /// </summary>
    private static readonly HashSet<string> Keepers = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.ConfigVersion),       // schema version -- not a user preference
        nameof(AppSettings.Actions),             // user's own action profiles -- Restore defaults must not discard them
        nameof(AppSettings.UiLanguage),          // UI language choice -- unrelated to the rest of the settings being reset
        nameof(AppSettings.LastMoveToFolder),    // remembered last-used folder -- convenience state, not a setting
        nameof(AppSettings.LastCopyToFolder),    // remembered last-used folder -- convenience state, not a setting
    };

    private static IEnumerable<PropertyInfo> SettableProperties() =>
        typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite);

    private static object? MutatedValue(string name, Type type, object? defaultValue)
    {
        if (type == typeof(bool)) return !(bool)defaultValue!;
        if (type == typeof(int)) return (int)defaultValue! + 1;
        if (type == typeof(long)) return (long)defaultValue! + 1;
        if (type == typeof(double)) return (double)defaultValue! + 1;
        if (type == typeof(string)) return defaultValue + "x"; // null default + "x" => "x"
        if (type.IsEnum)
        {
            foreach (var value in Enum.GetValues(type))
                if (!Equals(value, defaultValue)) return value;
            throw new InvalidOperationException($"Enum {type} has no value other than the default -- teach this test another one.");
        }
        if (type == typeof(List<string>) && name == nameof(AppSettings.HiddenContextMenuItems)) return new List<string> { "Undo", "OpenFolder" };
        if (type == typeof(List<ExternalEditor>))
            return new List<ExternalEditor> { new() { Id = "m", Name = "Mutated", Path = @"C:\Mutated\m.exe" } };
        if (type == typeof(ShortcutMappings)) return new ShortcutMappings { Next = "F12" };
        if (type == typeof(List<ReviewAction>))
            return new List<ReviewAction> { new() { Name = "Mutated", Shortcut = "F9", Operation = FileOperationType.Copy, Destination = "Mutated-Dest", Confirm = true } };

        Assert.Fail($"Teach this test how to change {name} ({type}).");
        return null; // unreachable
    }

    [Fact(DisplayName = "Restore defaults resets every setting except the documented keepers")]
    public void RestoreDefaults_ResetsEverySetting_ExceptDocumentedKeepers()
    {
        var mutated = new AppSettings();
        var defaults = new AppSettings();
        foreach (var prop in SettableProperties())
            prop.SetValue(mutated, MutatedValue(prop.Name, prop.PropertyType, prop.GetValue(defaults)));
        var presenter = NewPresenter(mutated);

        presenter.ApplyDefaults();

        var fresh = new AppSettings();
        var mismatches = SettableProperties()
            .Where(p => !Keepers.Contains(p.Name))
            .Where(p => JsonSerializer.Serialize(p.GetValue(presenter.Settings)) != JsonSerializer.Serialize(p.GetValue(fresh)))
            .Select(p => p.Name)
            .ToList();
        Assert.True(mismatches.Count == 0,
            "ApplyDefaults did not reset: " + string.Join(", ", mismatches) +
            ". Reset the property in ApplyDefaults, or if it must survive Restore defaults, add it to Keepers with a reason.");

        foreach (var name in Keepers)
        {
            var prop = typeof(AppSettings).GetProperty(name)!;
            Assert.True(JsonSerializer.Serialize(prop.GetValue(presenter.Settings)) == JsonSerializer.Serialize(prop.GetValue(mutated)),
                $"Keeper {name} should survive Restore defaults unchanged.");
        }
    }

    // ---- Save ----

    [Fact(DisplayName = "Every setting the dialog does not edit survives open + Save (SAVE-01)")]
    public void PropertiesNotEditedInDialog_SurviveOpenAndSave()
    {
        var names = SettingsFieldMap.NotEditedInDialog.Keys.Where(n => n != nameof(AppSettings.ConfigVersion)).ToList();
        Assert.NotEmpty(names); // the walker itself must find candidates, or this test would vacuously pass

        var defaults = new AppSettings();
        foreach (var name in names)
        {
            var property = typeof(AppSettings).GetProperty(name)!;
            var mutated = MutatedValue(name, Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, property.GetValue(defaults));
            var source = new AppSettings();
            property.SetValue(source, mutated);
            var presenter = NewPresenter(source);

            var result = Save(presenter, _ => { });

            Assert.Equal(SettingsSaveOutcome.Saved, result.Outcome);
            Assert.True(Equals(mutated, property.GetValue(presenter.Settings)), $"Save dropped {name}.");
        }
    }

    [Fact(DisplayName = "Save refuses an unparsable key name typed into ANY shortcut box, optional or mandatory")]
    public void Save_UnparsableKeyInAnyShortcutBox_IsRejected()
    {
        Assert.Equal(SettingsSaveOutcome.Saved, Save(NewPresenter(new AppSettings()), _ => { }).Outcome); // control
        var accepted = SettingsFieldMap.Shortcuts
            .Where(s => Save(NewPresenter(new AppSettings()), state => state.ShortcutTexts[s.Property] = "NotARealKeyName").Outcome != SettingsSaveOutcome.Invalid)
            .Select(s => s.Property)
            .ToList();

        Assert.True(accepted.Count == 0, "Save accepted an invalid key name for: " + string.Join(", ", accepted));
    }

    [Theory(DisplayName = "Keyboard zoom step: above the maximum is refused and leaves the setting alone")]
    [InlineData("101")]
    public void Save_KeyboardZoomStepAboveTheMaximum_IsRefused(string text)
    {
        var presenter = NewPresenter(new AppSettings());

        var result = Save(presenter, s => s.KeyboardZoomStepPercentText = text);

        Assert.Equal(SettingsSaveOutcome.Invalid, result.Outcome);
        Assert.Equal(AppSettings.DefaultKeyboardZoomStepPercent, presenter.Settings.KeyboardZoomStepPercent);
    }

    [Fact(DisplayName = "Keyboard zoom step: the maximum itself is accepted and stored")]
    public void Save_KeyboardZoomStepAtTheMaximum_IsStored()
    {
        var presenter = NewPresenter(new AppSettings());

        var result = Save(presenter, s => s.KeyboardZoomStepPercentText = "100");

        Assert.Equal(SettingsSaveOutcome.Saved, result.Outcome);
        Assert.Equal(100, presenter.Settings.KeyboardZoomStepPercent);
    }

    [Fact(DisplayName = "A negative-infinity info overlay font size is refused (R05)")]
    public void Save_NegativeInfinityFontSize_IsRefused()
    {
        var presenter = NewPresenter(new AppSettings());

        var result = Save(presenter, s => s.InfoOverlayFontSizeText = "-Infinity");

        Assert.Equal(SettingsSaveOutcome.Invalid, result.Outcome);
        Assert.Equal(AppSettings.DefaultInfoOverlayFontSize, presenter.Settings.InfoOverlayFontSize);
    }

    [Fact(DisplayName = "R7-8: Settings Save refuses an escaping destination typed in the raw actions JSON and writes nothing")]
    public void Save_EscapingDestinationInActionsJson_IsRefusedAndConfigIsUnchanged()
    {
        using var root = new TempRoot("r7-settings-dest");
        var appPaths = new AppPaths(root.Path);
        var store = new SettingsStore(appPaths, new PhysicalFileSystem(), NullLog.Instance);
        store.Load();
        var configBefore = File.Exists(appPaths.ConfigFile) ? File.ReadAllText(appPaths.ConfigFile) : null;
        var bad = new ReviewAction { Name = "Loai-9", Shortcut = "F9", Operation = FileOperationType.Move, Destination = @"..\x" };

        var result = Save(NewPresenter(store.Current, store), s => s.ActionsJson = SettingsPresenter.ActionsToText([bad]));

        Assert.Equal(SettingsSaveOutcome.Invalid, result.Outcome);
        Assert.Equal(ActionProfilesPresenter.FindDestinationProblem([bad]), result.Message);
        Assert.DoesNotContain(store.Current.Actions, action => action.Destination == @"..\x");
        Assert.Equal(configBefore, File.Exists(appPaths.ConfigFile) ? File.ReadAllText(appPaths.ConfigFile) : null);
    }

    // ---- Import / export ----

    [Fact(DisplayName = "Import of a half-valid file reports no error and names the reset values in the notice")]
    public void ImportSettingsFrom_HalfValidFile_GivesARepairNoticeNotAnError()
    {
        using var root = new TempRoot("settings-import-half");
        var path = Path.Combine(root.Path, "half.json");
        File.WriteAllText(path, """{"ConfigVersion":3,"UiLanguage":"en","ClickZoomPercent":"abc","KeyboardZoomStepPercent":40}""");
        var presenter = NewPresenter(new AppSettings());

        var result = presenter.ImportSettingsFrom(path, () => presenter.LoadFields());

        Assert.Null(result.Error);
        Assert.Contains(nameof(AppSettings.ClickZoomPercent), result.RepairsNotice);
        Assert.Equal(40, presenter.Settings.KeyboardZoomStepPercent);
    }

    [Fact(DisplayName = "Import of an unusable file reports an error, no repair notice, and keeps the settings")]
    public void ImportSettingsFrom_NotJson_GivesAnErrorNotANotice()
    {
        using var root = new TempRoot("settings-import-bad");
        var path = Path.Combine(root.Path, "bad.json");
        File.WriteAllText(path, "this is not json");
        var presenter = NewPresenter(new AppSettings { KeyboardZoomStepPercent = 33 });

        var result = presenter.ImportSettingsFrom(path, () => presenter.LoadFields());

        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Null(result.RepairsNotice);
        Assert.Equal(33, presenter.Settings.KeyboardZoomStepPercent);
    }

    [Fact(DisplayName = "Export then Import carries the hidden right-click menu list into the other dialog")]
    public void ExportImport_RoundTripsTheHiddenContextMenuList()
    {
        using var root = new TempRoot("ctx-menu-rt");
        var path = Path.Combine(root.Path, "settings.json");
        var source = NewPresenter(new AppSettings { UiLanguage = "en", HiddenContextMenuItems = ["Undo", "CopyFullPath", "ZoomFitHeight"] });
        var target = NewPresenter(new AppSettings { UiLanguage = "en", HiddenContextMenuItems = [] });
        var shown = new HashSet<ContextMenuItemId>();

        Assert.Null(source.ExportSettingsTo(path));
        var result = target.ImportSettingsFrom(path, () => shown = [.. target.LoadFields().ContextMenuShown]);

        Assert.Null(result.Error);
        Assert.Equal(["Undo", "CopyFullPath", "ZoomFitHeight"], target.Settings.HiddenContextMenuItems);
        Assert.DoesNotContain(ContextMenuItemId.Undo, shown);
        Assert.DoesNotContain(ContextMenuItemId.ZoomFitHeight, shown);
        Assert.Contains(ContextMenuItemId.NextFolder, shown);
    }

    [Fact(DisplayName = "Import of an old-format file (legacy menu flags only) migrates them into the hidden list")]
    public void Import_OldFormat_MigratesLegacyMenuFlags()
    {
        var presenter = NewPresenter(new AppSettings());
        var shown = new HashSet<ContextMenuItemId>();

        var ok = presenter.TryApplyImportedJson(
            """{"ConfigVersion":3,"UiLanguage":"en","ShowFolderMenuItems":false,"ShowZoomMenuItems":true,"ShowRecycleMenuItem":true}""",
            () => shown = [.. presenter.LoadFields().ContextMenuShown], out var message);

        Assert.True(ok);
        Assert.Null(message);
        Assert.Equal(["OpenFolder", "NextFolder", "PreviousFolder"], presenter.Settings.HiddenContextMenuItems);
        Assert.DoesNotContain(ContextMenuItemId.OpenFolder, shown);
        Assert.Contains(ContextMenuItemId.Fit, shown);
    }

    [Fact(DisplayName = "Import replaces the in-memory settings through Clone + Normalize, without touching disk (Q-R50)")]
    public void ImportSettings_JsonRoundTrip_AppliesCloneAndNormalize()
    {
        var source = new AppSettings { KeyboardZoomStepPercent = 40, ConfirmBeforeDelete = true, ShowZoomIndicator = true, ExternalEditorPath = @"C:\Tools\editor.exe" };
        var json = JsonSerializer.Serialize(source, AppSettingsJsonContext.Default.AppSettings);

        var imported = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings);
        Assert.NotNull(imported);
        var cloned = AppSettings.Clone(imported!);
        SettingsNormalizer.Normalize(cloned);

        Assert.Equal(40, cloned.KeyboardZoomStepPercent);
        Assert.True(cloned.ConfirmBeforeDelete);
        Assert.True(cloned.ShowZoomIndicator);
        Assert.Equal(@"C:\Tools\editor.exe", cloned.ExternalEditorPath);
    }
}
