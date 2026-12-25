using ErikTerm.App.Host;
using ErikTerm.App.Notifications;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The first start's hint: the keys it names, and that it comes once and only without a config file.</summary>
public class FirstStartHintTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "et-firststart-" + Guid.NewGuid().ToString("N")[..8]);
    private string ConfigPath => Path.Combine(_dir, "config", "erikterm.toml");
    private string PreferencesPath => Path.Combine(_dir, "state", "erikterm", "preferences.json");

    [After(Test)]
    public void Cleanup()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>An action's key as the palette shows it, from the bindings of <paramref name="settings"/>.</summary>
    private static Func<string, string?> KeysOf(Settings settings) => action =>
    {
        var chords = settings.EffectiveKeys().Where(b => b.Action == new ActionSpec(action, null)).Select(b => b.Chord.ToString()).ToList();
        return chords.Count == 0 ? null : chords[0];
    };

    [Test]
    public async Task TheHintNamesTheKeysTheBindingsHave()
    {
        // Arrange: bindings of the user's own, as a config that rebinds them (or another platform's defaults) has
        var settings = SettingsLoader.Parse("disable_default_key_bindings = true\n[keys]\n\"ALT+p\" = \"ActivateCommandPalette\"\n\"F2\" = \"OpenSettings\"\n").Settings;

        // Act
        string? text = FirstStartHint.Text(KeysOf(settings));

        // Assert
        await Assert.That(text).IsEqualTo("Alt+P: every action · F2: settings");
    }

    [Test]
    public async Task AnActionWithoutAKeyIsLeftOut()
    {
        // Act
        string? onlySettings = FirstStartHint.Text(action => action == "OpenSettings" ? "Ctrl+," : null);
        string? neither = FirstStartHint.Text(_ => null);

        // Assert
        await Assert.That(onlySettings).IsEqualTo("Ctrl+,: settings");
        await Assert.That(neither).IsNull();
    }

    [Test]
    public async Task ItIsDueOnceWhenThereIsNoConfigFile()
    {
        // Act
        bool first = FirstStartHint.Take(ConfigPath, PreferencesPath);
        bool second = FirstStartHint.Take(ConfigPath, PreferencesPath);

        // Assert
        await Assert.That(first).IsTrue();
        await Assert.That(second).IsFalse();
        await Assert.That(PreferencesStore.Load(PreferencesPath).FirstStartHintShown).IsTrue();
    }

    [Test]
    public async Task ItIsNotDueWithAConfigFileAndStaysDueForLater()
    {
        // Arrange
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, "font_size = 13\n");

        // Act
        bool due = FirstStartHint.Take(ConfigPath, PreferencesPath);

        // Assert
        await Assert.That(due).IsFalse();
        await Assert.That(File.Exists(PreferencesPath)).IsFalse(); // nothing remembered: it wasn't shown
    }

    [Test]
    public async Task RememberingItKeepsTheOtherPreferences()
    {
        // Arrange
        PreferencesStore.Save(PreferencesPath, new PreferencesFile { OsNotifications = "on", WorktreeAgent = "mine" });

        // Act
        FirstStartHint.Take(ConfigPath, PreferencesPath);

        // Assert
        var prefs = PreferencesStore.Load(PreferencesPath);
        await Assert.That(prefs.OsNotifications).IsEqualTo("on");
        await Assert.That(prefs.WorktreeAgent).IsEqualTo("mine");
        await Assert.That(prefs.FirstStartHintShown).IsTrue();
    }
}
