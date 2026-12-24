using ErikTerm.App.Host;
using ErikTerm.App.Windowing;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>Palette › Show Config Problems: each row says the line and what is wrong, and Enter opens the file there.</summary>
public class ConfigProblemListTests
{
    // Long enough that a row starting with it has no room left for the message.
    private const string ConfigPath = "/home/someone/.config/erikterm/erikterm.toml";

    private const string Mistakes = """
        font = "Iosevka"

        font_size = "big"
        colour_scheme = "Dracula"
        """;

    private sealed class Rows
    {
        public readonly List<(string File, int Line)> Opened = [];
        public readonly List<string> Copied = [];
        public readonly List<ErikTerm.App.Ui.Command> Commands;

        public Rows(params string[] problems) =>
            Commands = [.. AboutPanel.ProblemCommands(problems, ConfigPath, (file, line) => Opened.Add((file, line)), Copied.Add)];

        public IEnumerable<string> Shown => Commands.Select(c => $"{c.Category} › {c.Title}");
    }

    [Test]
    public async Task ARowShowsTheLineAndTheMessageNotTheFilesPath()
    {
        // Arrange: what the loader really says about a config with two mistakes.
        var diagnostics = SettingsLoader.Parse(Mistakes, ConfigPath).Diagnostics;

        // Act
        var rows = new Rows([.. diagnostics]);

        // Assert
        await Assert.That(rows.Shown).IsEquivalentTo(
        [
            "Line 3 › font_size: expected a number",
            "Line 4 › colour_scheme: unknown setting (ignored) — did you mean \"color_scheme\"?",
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task EnterOnARowOpensTheFileAtItsLine()
    {
        // Arrange
        var rows = new Rows([.. SettingsLoader.Parse(Mistakes, ConfigPath).Diagnostics]);

        // Act
        rows.Commands[1].Run!();

        // Assert
        await Assert.That(rows.Opened).IsEquivalentTo([(ConfigPath, 4)]);
        await Assert.That(rows.Copied).IsEmpty();
    }

    [Test]
    public async Task ASyntaxErrorShowsItsLineToo()
    {
        // Arrange: the inline table on line 2 never closes.
        var diagnostics = SettingsLoader.Parse("font_size = 15\nkeys = { \"CTRL+h\" = \"ActivatePaneDirection(Left)\"\n", ConfigPath).Diagnostics;

        // Act
        var problem = ConfigProblem.Parse(diagnostics[0], ConfigPath);

        // Assert
        await Assert.That(problem.File).IsEqualTo(ConfigPath);
        await Assert.That(problem.Line).IsEqualTo(2);
        await Assert.That(problem.Label(ConfigPath)).IsEqualTo("Line 2");
        await Assert.That(problem.Message).DoesNotContain(ConfigPath);
    }

    [Test]
    [Arguments("/home/someone/.config/erikterm/colors/night.toml:7: colors.cursor: expected a color like \"#rrggbb\"", "night.toml:7", "colors.cursor: expected a color like \"#rrggbb\"")]
    [Arguments("/home/someone/.config/erikterm/colors/night.toml: line 2: unterminated string", "night.toml:2", "unterminated string")]
    [Arguments(@"C:\Users\someone\erikterm.toml:12: font_size: expected a number", "erikterm.toml:12", "font_size: expected a number")]
    [Arguments(ConfigPath + ": Permission denied", "erikterm.toml", "Permission denied")]
    [Arguments("--set: keys can only be set in the config file (ignored)", "Problem", "--set: keys can only be set in the config file (ignored)")]
    [Arguments("font \"Iosevka\" not found: using JetBrains Mono", "Problem", "font \"Iosevka\" not found: using JetBrains Mono")]
    public async Task AProblemIsSplitIntoWhereAndWhat(string text, string label, string message)
    {
        // Act
        var problem = ConfigProblem.Parse(text, ConfigPath);

        // Assert
        await Assert.That(problem.Label(ConfigPath)).IsEqualTo(label);
        await Assert.That(problem.Message).IsEqualTo(message);
    }

    [Test]
    public async Task AFileThatCouldNotBeReadOpensAtItsFirstLine()
    {
        // Arrange
        var rows = new Rows(ConfigPath + ": Permission denied");

        // Act
        rows.Commands[0].Run!();

        // Assert
        await Assert.That(rows.Opened).IsEquivalentTo([(ConfigPath, 1)]);
    }

    [Test]
    public async Task EnterOnAProblemThatNamesNoFileCopiesIt()
    {
        // Arrange
        const string warning = "font \"Iosevka\" not found: using JetBrains Mono";
        var rows = new Rows(warning);

        // Act
        rows.Commands[0].Run!();

        // Assert
        await Assert.That(rows.Copied).IsEquivalentTo([warning]);
        await Assert.That(rows.Opened).IsEmpty();
    }
}
