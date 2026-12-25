using ErikTerm.App.Host;
using ErikTerm.App.SettingsPage;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui.Compare;

namespace ErikTerm.Tests;

/// <summary>color_scheme = { dark = "…", light = "…" } as the config reads it.</summary>
public class SchemePairConfigTests
{
    private const string Pair = "color_scheme = { dark = \"Catppuccin Macchiato\", light = \"Catppuccin Latte\" }\n";

    [Test]
    public async Task ATableNamesASchemeForEachAppearance()
    {
        // Act
        var r = SettingsLoader.Parse(Pair);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(r.Settings.SystemSchemes!.Dark.Name).IsEqualTo("Catppuccin Macchiato");
        await Assert.That(r.Settings.SystemSchemes!.Light.Name).IsEqualTo("Catppuccin Latte");
        await Assert.That(r.Settings.Colors.Name).IsEqualTo("Catppuccin Macchiato"); // dark until the system says otherwise
    }

    [Test]
    [Arguments(false, "Catppuccin Macchiato")]
    [Arguments(true, "Catppuccin Latte")]
    public async Task TheSystemsAppearancePicksTheScheme(bool light, string expected)
    {
        // Arrange
        var settings = SettingsLoader.Parse(Pair).Settings;

        // Act
        var shown = settings.ForSystem(light);

        // Assert
        await Assert.That(shown.Colors.Name).IsEqualTo(expected);
        await Assert.That(shown.SystemLight).IsEqualTo(light);
    }

    [Test]
    public async Task APlainNameIsOneSchemeWhateverTheSystemShows()
    {
        // Arrange
        var settings = SettingsLoader.Parse("color_scheme = \"Tokyo Night\"\n").Settings;

        // Act
        var shown = settings.ForSystem(light: true);

        // Assert
        await Assert.That(settings.SystemSchemes).IsNull();
        await Assert.That(shown.Colors.Name).IsEqualTo("Tokyo Night");
    }

    [Test]
    [Arguments("color_scheme = { dark = \"Nord\" }\n", "Nord")]
    [Arguments("color_scheme = { light = \"Catppuccin Latte\" }\n", "Catppuccin Latte")]
    public async Task AMissingAppearanceUsesTheOtherOne(string toml, string expected)
    {
        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(r.Settings.ForSystem(light: false).Colors.Name).IsEqualTo(expected);
        await Assert.That(r.Settings.ForSystem(light: true).Colors.Name).IsEqualTo(expected);
    }

    [Test]
    public async Task AnUnknownNameIsReportedWithItsLineAndTheOtherOneServes()
    {
        // Arrange
        const string toml = """
            font_size = 13
            [color_scheme]
            dark = "Nord"
            light = "Nope"
            """;

        // Act
        var r = SettingsLoader.Parse(toml, "cfg.toml");

        // Assert
        await Assert.That(r.Diagnostics).Count().IsEqualTo(1);
        await Assert.That(r.Diagnostics[0]).StartsWith("cfg.toml:4: color_scheme.light: unknown color scheme \"Nope\" (built in: ");
        await Assert.That(r.Settings.ForSystem(light: true).Colors.Name).IsEqualTo("Nord");
    }

    [Test]
    public async Task ATableWithoutAKnownSchemeKeepsTheDefault()
    {
        // Act
        var r = SettingsLoader.Parse("color_scheme = { dark = \"Nope\" }\n", "cfg.toml");

        // Assert
        await Assert.That(r.Diagnostics[0]).StartsWith("cfg.toml:1: color_scheme.dark: unknown color scheme \"Nope\"");
        await Assert.That(r.Settings.SystemSchemes).IsNull();
        await Assert.That(r.Settings.Colors).IsSameReferenceAs(ColorSchemes.Erik);
    }

    [Test]
    [Arguments("color_scheme = { drak = \"Nord\" }\n", "cfg.toml:1: color_scheme.drak: unknown key (expected dark and light)")]
    [Arguments("color_scheme = { dark = 3 }\n", "cfg.toml:1: color_scheme.dark: expected a string")]
    [Arguments("color_scheme = {}\n", "cfg.toml:1: color_scheme: expected a scheme's name, or { dark = \"…\", light = \"…\" }")]
    public async Task AMalformedTableIsReported(string toml, string expected)
    {
        // Act
        var r = SettingsLoader.Parse(toml, "cfg.toml");

        // Assert
        await Assert.That(r.Diagnostics).IsEquivalentTo([expected]);
    }

    [Test]
    public async Task ColorOverridesGoOnTopOfBothSchemes()
    {
        // Arrange
        const string toml = Pair + "[colors]\ncursor_bg = \"#ff0000\"\nnope = \"#000000\"\n";

        // Act
        var r = SettingsLoader.Parse(toml, "cfg.toml");

        // Assert
        await Assert.That(r.Settings.ForSystem(light: false).Colors.CursorBg).IsEqualTo(0xFF0000u);
        await Assert.That(r.Settings.ForSystem(light: true).Colors.CursorBg).IsEqualTo(0xFF0000u);
        await Assert.That(r.Settings.ForSystem(light: true).Colors.Background).IsEqualTo(ColorSchemes.Find("Catppuccin Latte")!.Background);
        await Assert.That(r.Diagnostics).Count().IsEqualTo(1); // the unknown colour once, not once per scheme
    }

    [Test]
    public async Task ASetOverrideTakesTheTableToo()
    {
        // Arrange
        ConfigOverrides.TryParse("color_scheme={ dark = \"Nord\", light = \"GitHub Light\" }", out var o, out _);

        // Act
        var r = SettingsLoader.Parse("color_scheme = \"erik\"\n", "cfg.toml", new LoadOptions { Overrides = [o!] });

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(r.Settings.ForSystem(light: true).Colors.Name).IsEqualTo("GitHub Light");
    }

    [Test]
    [Arguments("color_scheme = \"erik\"\n", true, "Set color_scheme = \"Nord\" in the config to keep it")]
    [Arguments(Pair, false, "Set dark = \"Nord\" in the config's color_scheme to keep it")]
    [Arguments(Pair, true, "Set light = \"Nord\" in the config's color_scheme to keep it")]
    public async Task APickedThemeSaysWhichLineKeepsIt(string toml, bool light, string expected)
    {
        // Arrange
        var settings = SettingsLoader.Parse(toml).Settings.ForSystem(light);

        // Act
        string hint = settings.KeepSchemeHint("Nord");

        // Assert
        await Assert.That(hint).IsEqualTo(expected);
    }
}

/// <summary>What the system shows, and the running process following it.</summary>
public class SystemThemeTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "et-systheme-" + Guid.NewGuid().ToString("N")[..8]);
    private string ConfigPath => Path.Combine(_dir, "erikterm.toml");

    [After(Test)]
    public void Cleanup()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private sealed class Owner : IConfigOwner
    {
        public void Wake() { /* no loop to wake */ }
        public void ApplyReloadedSettings(Settings old) { /* no windows */ }
        public void ToastAll(ToastKind kind, string title, string? detail) { /* no windows */ }
        public void AddFontWarnings(List<string> problems) { /* no windows */ }
    }

    private ProcessConfig Loaded(string toml)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(ConfigPath, toml);
        var config = new ProcessConfig(ConfigPath, [], new Owner(), schemeDirectories: [Path.Combine(_dir, "colors")]); // not the user's scheme files
        config.LoadInitial();
        return config;
    }

    [Test]
    [Arguments(0, null, false)] // SDL doesn't know: dark
    [Arguments(1, null, true)]
    [Arguments(2, null, false)]
    [Arguments(2, "light", true)] // the variable wins
    [Arguments(1, "Dark", false)]
    [Arguments(1, "purple", true)] // not a word it knows: SDL's answer
    public async Task LightIsWhatSdlSaysUnlessTheVariablePretends(int sdlTheme, string? pretend, bool expected)
    {
        // Act
        bool light = SystemTheme.IsLight(sdlTheme, pretend);

        // Assert
        await Assert.That(light).IsEqualTo(expected);
    }

    [Test]
    public async Task TheSchemeFollowsTheSystemGoingLightAndBack()
    {
        // Arrange
        var config = Loaded("color_scheme = { dark = \"Catppuccin Macchiato\", light = \"Catppuccin Latte\" }\n");
        string atStart = config.Settings.Colors.Name;

        // Act
        var before = config.SetSystemLight(true);
        string whenLight = config.Settings.Colors.Name;
        config.SetSystemLight(false);

        // Assert
        await Assert.That(atStart).IsEqualTo("Catppuccin Macchiato");
        await Assert.That(before!.Colors.Name).IsEqualTo("Catppuccin Macchiato"); // what the windows had
        await Assert.That(whenLight).IsEqualTo("Catppuccin Latte");
        await Assert.That(config.Settings.Colors.Name).IsEqualTo("Catppuccin Macchiato");
    }

    [Test]
    public async Task AReloadKeepsTheSchemeForTheSystemsAppearance()
    {
        // Arrange
        var config = Loaded("color_scheme = { dark = \"Nord\", light = \"Catppuccin Latte\" }\n");
        config.SetSystemLight(true);
        File.WriteAllText(ConfigPath, "color_scheme = { dark = \"Nord\", light = \"GitHub Light\" }\n");

        // Act
        config.OnConfigChanged();
        await Task.Delay(150); // the reload's quiet period
        config.ReloadIfDue();

        // Assert
        await Assert.That(config.Settings.Colors.Name).IsEqualTo("GitHub Light");
    }

    [Test]
    public async Task TheSameAppearanceAgainChangesNothing()
    {
        // Arrange
        var config = Loaded("color_scheme = { dark = \"Nord\", light = \"Catppuccin Latte\" }\n");
        config.SetSystemLight(true);

        // Act
        var before = config.SetSystemLight(true);

        // Assert
        await Assert.That(before).IsNull();
    }

    [Test]
    public async Task AThemePickedInThePaletteGivesWayToTheSystemsSwitch()
    {
        // Arrange
        var config = Loaded("color_scheme = { dark = \"Nord\", light = \"Catppuccin Latte\" }\n");
        config.SchemeOverride = ColorSchemes.TokyoNight;

        // Act
        config.SetSystemLight(true);

        // Assert
        await Assert.That(config.SchemeOverride).IsNull();
    }

    [Test]
    public async Task WithOneSchemeTheSystemsSwitchLeavesTheWindowsAndAPickedThemeAlone()
    {
        // Arrange
        var config = Loaded("color_scheme = \"Nord\"\n");
        config.SchemeOverride = ColorSchemes.TokyoNight;

        // Act
        var before = config.SetSystemLight(true);

        // Assert
        await Assert.That(before).IsNull();
        await Assert.That(config.SchemeOverride).IsSameReferenceAs(ColorSchemes.TokyoNight);
        await Assert.That(config.Settings.Colors.Name).IsEqualTo("Nord");
        await Assert.That(config.Settings.SystemLight).IsTrue(); // the settings page is told which one to change
    }
}

/// <summary>The settings page on a color_scheme that names a scheme per system appearance.</summary>
public class SettingsSchemePairTests
{
    private sealed class MemoryHost(string text) : ISettingsHost
    {
        public string Text { get; private set; } = text;
        public string DisplayPath => "~/.config/erikterm/erikterm.toml";
        public string Read() => Text;

        public string? Write(string text)
        {
            Text = text;
            return null;
        }

        public IReadOnlyList<string> Problems(string text) => SettingsLoader.Parse(text).Diagnostics;
        public IReadOnlyList<string> SchemeNames() => ["Alpha", "Catppuccin Latte", "Catppuccin Macchiato", "Nord"];
        public void EditFile(int line) { /* no editor in a test */ }
    }

    private static readonly SettingInfo Scheme = SettingsCatalog.All.First(s => s.Key == "color_scheme");

    private static SettingsScreen At(MemoryHost host, bool systemLight)
    {
        var screen = new SettingsScreen(host, systemLight);
        while (screen.Selected.Key != "color_scheme") screen.OnKey(new KeyEvent(TuiKey.Down));
        return screen;
    }

    [Test]
    [Arguments(false, "color_scheme = { dark = \"Nord\", light = \"Catppuccin Latte\" }                 # follows the system\n")] // the comment keeps its column
    [Arguments(true, "color_scheme = { dark = \"Catppuccin Macchiato\", light = \"Catppuccin Macchiato\" } # follows the system\n")]
    public async Task SteppingChangesTheSchemeInUseAndKeepsTheOther(bool systemLight, string expected)
    {
        // Arrange
        var host = new MemoryHost("color_scheme = { dark = \"Catppuccin Macchiato\", light = \"Catppuccin Latte\" } # follows the system\n");
        var screen = At(host, systemLight);

        // Act
        screen.OnKey(new KeyEvent(TuiKey.Right));

        // Assert
        await Assert.That(host.Text).IsEqualTo(expected);
    }

    [Test]
    public async Task ATableWithOneAppearanceGetsTheOtherWhenThatOneIsInUse()
    {
        // Arrange
        var host = new MemoryHost("color_scheme = { dark = \"Catppuccin Macchiato\" }\n");
        var screen = At(host, systemLight: true);

        // Act
        screen.OnKey(new KeyEvent(TuiKey.Right)); // from Catppuccin Macchiato, which serves for light too

        // Assert
        await Assert.That(host.Text).IsEqualTo("color_scheme = { dark = \"Catppuccin Macchiato\", light = \"Nord\" }\n");
    }

    [Test]
    [Arguments(false, "Catppuccin Macchiato (dark)")]
    [Arguments(true, "Catppuccin Latte (light)")]
    public async Task ThePageShowsTheSchemeInUseAndWhichOneItIs(bool systemLight, string expected)
    {
        // Arrange
        var host = new MemoryHost("color_scheme = { dark = \"Catppuccin Macchiato\", light = \"Catppuccin Latte\" }\n");

        // Act
        string shown = new SettingsFile(host, systemLight).ValueText(Scheme);

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
    }

    [Test]
    public async Task APlainNameStaysAPlainName()
    {
        // Arrange
        var host = new MemoryHost("color_scheme = \"Catppuccin Latte\"\n");
        var screen = At(host, systemLight: true);

        // Act
        screen.OnKey(new KeyEvent(TuiKey.Right));

        // Assert
        await Assert.That(host.Text).IsEqualTo("color_scheme = \"Catppuccin Macchiato\"\n");
    }

    [Test]
    [Arguments(new[] { "--config-file", "/a.toml" }, true, "/a.toml", false)]
    [Arguments(new[] { "--config-file", "/a.toml", "--system-theme", "light" }, true, "/a.toml", true)]
    [Arguments(new[] { "--system-theme", "dark" }, true, null, false)]
    [Arguments(new string[0], true, null, false)]
    [Arguments(new[] { "--system-theme", "purple" }, false, null, false)]
    [Arguments(new[] { "--config-file" }, false, null, false)]
    [Arguments(new[] { "extra", "words" }, false, null, false)]
    public async Task TheSettingsCommandTakesTheFileAndTheSystemsAppearance(string[] args, bool ok, string? path, bool light)
    {
        // Act
        bool read = SettingsTool.TryReadArguments(args, out string? configPath, out bool systemLight);

        // Assert
        await Assert.That(read).IsEqualTo(ok);
        if (!ok) return;
        await Assert.That(configPath).IsEqualTo(path);
        await Assert.That(systemLight).IsEqualTo(light);
    }
}
