using System.Text;
using ErikTerm.App.Tabs;
using ErikTerm.Config;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>tab_title: a tab can show the title the program in it set (OSC 0 / 2), for as long as that program runs.</summary>
public class ProgramTabTitleTests
{
    private static LoadResult Parse(string toml) => SettingsLoader.Parse(toml, "cfg.toml", new LoadOptions());

    private static Terminal Term() => new(40, 4, 100);

    private static Terminal Feed(Terminal t, string s)
    {
        t.Feed(Encoding.UTF8.GetBytes(s));
        return t;
    }

    [Test]
    public async Task TabsAreNamedAfterTheProgramByDefault()
    {
        // Act
        var settings = new Settings();

        // Assert
        await Assert.That(settings.TabTitle).IsEqualTo(TabTitleMode.Program);
    }

    [Test]
    [Arguments("title", TabTitleMode.Title)]
    [Arguments("program", TabTitleMode.Program)]
    [Arguments("TITLE", TabTitleMode.Title)]
    public async Task ParsesTheSetting(string value, TabTitleMode expected)
    {
        // Act
        var result = Parse($"tab_title = \"{value}\"");

        // Assert
        await Assert.That(result.Settings.TabTitle).IsEqualTo(expected);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task WarnsAboutAnUnknownValueAndKeepsTheDefault()
    {
        // Act
        var result = Parse("tab_title = \"window\"");

        // Assert
        await Assert.That(result.Settings.TabTitle).IsEqualTo(TabTitleMode.Program);
        await Assert.That(result.Diagnostics.Any(d => d.Contains("tab_title"))).IsTrue();
    }

    [Test]
    public async Task TheSettingsPageListsIt()
    {
        // Act
        var info = SettingsCatalog.All.FirstOrDefault(s => s.Key == "tab_title");

        // Assert
        await Assert.That(info).IsNotNull();
        await Assert.That(info!.Choices).IsEquivalentTo(["program", "title"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ATabShowsTheProgramsTitleWhenAskedTo()
    {
        // Act
        string? title = TabTitles.FromProgram(TabTitleMode.Title, " prod-db-2: psql ");

        // Assert
        await Assert.That(title).IsEqualTo("prod-db-2: psql");
    }

    [Test]
    [Arguments(TabTitleMode.Program, "prod-db-2: psql")] // today's behaviour: the title is not used
    [Arguments(TabTitleMode.Title, null)]                // the program set none
    [Arguments(TabTitleMode.Title, "  ")]
    public async Task OtherwiseTheTabKeepsItsUsualName(TabTitleMode mode, string? programTitle)
    {
        // Act
        string? title = TabTitles.FromProgram(mode, programTitle);

        // Assert
        await Assert.That(title).IsNull();
    }

    [Test]
    public async Task ATerminalHasNoProgramTitleUntilAProgramSetsOne()
    {
        // Arrange
        var t = Term();

        // Act
        string? before = t.ProgramTitle;
        string? after = Feed(t, "\e]2;notes.md - NVIM\a").ProgramTitle;

        // Assert
        await Assert.That(before).IsNull();
        await Assert.That(after).IsEqualTo("notes.md - NVIM");
    }

    [Test]
    public async Task AnEmptyTitleIsNoTitle()
    {
        // Arrange
        var t = Feed(Term(), "\e]2;something\a");

        // Act
        string? title = Feed(t, "\e]2;\a").ProgramTitle;

        // Assert
        await Assert.That(title).IsNull();
    }

    [Test]
    public async Task ATitleSetByACommandGoesWhenThatCommandEnds()
    {
        // Arrange: a prompt, then the command "ssh prod" starts and the remote shell names the terminal
        var t = Feed(Term(), "\e]133;A\a$ \e]133;B\assh prod\r\n\e]133;C\a\e]0;erik@prod: ~\a");

        // Act
        string? running = t.ProgramTitle;
        string? ended = Feed(t, "\e]133;D;0\a").ProgramTitle;
        string kept = t.Title;

        // Assert
        await Assert.That(running).IsEqualTo("erik@prod: ~");
        await Assert.That(ended).IsNull();
        await Assert.That(kept).IsEqualTo("erik@prod: ~"); // the window title behaves as before
    }

    [Test]
    public async Task ATitleSetByACommandGoesAtTheNextPromptOfAShellThatReportsNoEnd()
    {
        // Arrange
        var t = Feed(Term(), "\e]133;A\a$ \e]133;C\a\e]2;top\a");

        // Act
        string? title = Feed(t, "\r\n\e]133;A\a$ ").ProgramTitle;

        // Assert
        await Assert.That(title).IsNull();
    }

    [Test]
    public async Task ATitleFromAnEarlierCommandIsNotTakenForTheNextCommands()
    {
        // Arrange: the first command set a title and ended
        var t = Feed(Term(), "\e]133;A\a$ \e]133;C\a\e]2;first\a\e]133;D;0\a");

        // Act: a second command runs and sets none
        string? title = Feed(t, "\e]133;A\a$ \e]133;C\a").ProgramTitle;

        // Assert
        await Assert.That(title).IsNull();
    }

    [Test]
    public async Task ATitleTheShellSetsAtItsPromptStaysWhileCommandsRun()
    {
        // Arrange: the shell names the terminal while drawing its prompt
        var t = Feed(Term(), "\e]133;A\a\e]2;~/src/shop\a$ ");

        // Act
        string? atPrompt = t.ProgramTitle;
        string? running = Feed(t, "\e]133;C\a").ProgramTitle;
        string? ended = Feed(t, "\e]133;D;0\a").ProgramTitle;

        // Assert
        await Assert.That(atPrompt).IsEqualTo("~/src/shop");
        await Assert.That(running).IsEqualTo("~/src/shop");
        await Assert.That(ended).IsEqualTo("~/src/shop");
    }

    [Test]
    public async Task WithoutShellIntegrationATitleStaysUntilItIsReplaced()
    {
        // Arrange
        var t = Feed(Term(), "\e]2;one\a");

        // Act
        string? first = Feed(t, "some output\r\n").ProgramTitle;
        string? second = Feed(t, "\e]2;two\a").ProgramTitle;

        // Assert
        await Assert.That(first).IsEqualTo("one");
        await Assert.That(second).IsEqualTo("two");
    }

    [Test]
    public async Task AResetDropsTheProgramsTitle()
    {
        // Arrange
        var t = Feed(Term(), "\e]2;something\a");

        // Act
        string? title = Feed(t, "\ec").ProgramTitle;

        // Assert
        await Assert.That(title).IsNull();
    }

    [Test]
    public async Task ATitlePoppedFromTheStackCountsAsSetByTheProgram()
    {
        // Arrange: a program saves the title it found, sets its own and puts the old one back (XTWINOPS 22 / 23)
        var t = Feed(Term(), "\e]2;outer\a\e[22;0t\e]2;inner\a");

        // Act
        string? title = Feed(t, "\e[23;0t").ProgramTitle;

        // Assert
        await Assert.That(title).IsEqualTo("outer");
    }
}
