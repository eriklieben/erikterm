using System.Text;
using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.Config;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>What a left press does to the selection: Shift+click extends, Alt+drag selects a block (Panes/MouseSelection.cs).</summary>
public class MouseSelectionTests
{
    private static Terminal Screen(string text)
    {
        var t = new Terminal(20, 4);
        t.Feed(Encoding.UTF8.GetBytes(text));
        return t;
    }

    [Test]
    [Arguments(1, false, "Cell")]
    [Arguments(2, false, "Word")]
    [Arguments(3, false, "Line")]
    [Arguments(1, true, "Block")]  // Alt+drag
    [Arguments(2, true, "Word")]   // Alt changes nothing about a double-click
    [Arguments(3, true, "Line")]
    public async Task ThePressPicksTheMode(int clicks, bool alt, string expected)
    {
        // Act
        string mode = MouseSelection.ModeFor(clicks, alt).ToString();

        // Assert
        await Assert.That(mode).IsEqualTo(expected);
    }

    [Test]
    public async Task ShiftClickExtendsTheSelectionThereIs()
    {
        // Arrange
        var selection = new Selection { Mode = SelectionMode.Cell };

        // Act
        bool extends = MouseSelection.Extends(selection, clicks: 1, shift: true);

        // Assert
        await Assert.That(extends).IsTrue();
    }

    [Test]
    [Arguments(false, 1, false, false)] // no selection yet: Shift+click starts one
    [Arguments(true, 1, false, false)]  // a plain click starts anew
    [Arguments(true, 2, true, false)]   // Shift+double-click selects a word, as before
    [Arguments(true, 1, true, true)]    // vim mode's selection follows vim's cursor, not the mouse
    public async Task OtherPressesStartANewSelection(bool hasSelection, int clicks, bool shift, bool vim)
    {
        // Arrange
        var selection = hasSelection ? new Selection { Vim = vim } : null;

        // Act
        bool extends = MouseSelection.Extends(selection, clicks, shift);

        // Assert
        await Assert.That(extends).IsFalse();
    }

    [Test]
    public async Task ExtendingMovesTheEndAndKeepsTheStart()
    {
        // Arrange: "one" is selected on the first row
        var t = Screen("one two three\r\nfour five six");
        long top = t.ScreenTopLine;
        var selection = new Selection { AnchorLine = top, AnchorCol = 0, HeadLine = top, HeadCol = 3, Mode = SelectionMode.Cell };

        // Act: Shift+click after "four" on the second row
        MouseSelection.Extend(selection, top + 1, col: 4, boundary: 4);
        string text = selection.Text(t);

        // Assert
        await Assert.That(text).IsEqualTo("one two three\nfour");
        await Assert.That(selection.Dragging).IsTrue(); // a drag goes on from the click
    }

    [Test]
    public async Task ExtendingBackwardsPastTheStartSelectsUpToIt()
    {
        // Arrange: "five" is selected on the second row
        var t = Screen("one two three\r\nfour five six");
        long top = t.ScreenTopLine;
        var selection = new Selection { AnchorLine = top + 1, AnchorCol = 5, HeadLine = top + 1, HeadCol = 9, Mode = SelectionMode.Cell };

        // Act: Shift+click before "two" on the first row
        MouseSelection.Extend(selection, top, col: 4, boundary: 4);
        string text = selection.Text(t);

        // Assert
        await Assert.That(text).IsEqualTo("two three\nfour");
    }

    [Test]
    public async Task AWordSelectionGrowsByWords()
    {
        // Arrange: a double-click selected "one"
        var t = Screen("one two three");
        long top = t.ScreenTopLine;
        var selection = new Selection { AnchorLine = top, AnchorCol = 1, HeadLine = top, HeadCol = 1, Mode = SelectionMode.Word };

        // Act: Shift+click inside "three"
        MouseSelection.Extend(selection, top, col: 10, boundary: 10);
        string text = selection.Text(t);

        // Assert
        await Assert.That(text).IsEqualTo("one two three");
    }

    [Test]
    public async Task AnAltDragSelectsTheSameColumnsOnEveryLine()
    {
        // Arrange
        var t = Screen("ab 111 x\r\ncd 222 y\r\nef 333 z");
        long top = t.ScreenTopLine;
        var mode = MouseSelection.ModeFor(clicks: 1, alt: true);
        var selection = new Selection { AnchorLine = top, AnchorCol = 3, HeadLine = top, HeadCol = 3, Mode = mode };

        // Act: dragged to the third row, column 5
        MouseSelection.Extend(selection, top + 2, col: 5, boundary: 6);
        string text = selection.Text(t);

        // Assert
        await Assert.That(text).IsEqualTo("111\n222\n333");
    }

    [Test]
    public async Task AnAltClickWithoutADragSelectsNothing()
    {
        // Arrange
        var click = new Selection { AnchorLine = 5, AnchorCol = 3, HeadLine = 5, HeadCol = 3, Mode = SelectionMode.Block };
        var drag = new Selection { AnchorLine = 5, AnchorCol = 3, HeadLine = 5, HeadCol = 4, Mode = SelectionMode.Block };
        var vims = new Selection { AnchorLine = 5, AnchorCol = 3, HeadLine = 5, HeadCol = 3, Mode = SelectionMode.Block, Vim = true };

        // Act
        bool[] dropped = [MouseSelection.IsBlockClick(click), MouseSelection.IsBlockClick(drag), MouseSelection.IsBlockClick(vims)];

        // Assert: vim's Ctrl-v on one cell is a selection of one cell
        await Assert.That(dropped).IsEquivalentTo([true, false, false], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("shift", Sdl.KMOD_SHIFT)]
    [Arguments("alt", Sdl.KMOD_LALT)]
    [Arguments("Shift+Alt", (ushort)(Sdl.KMOD_SHIFT | Sdl.KMOD_LALT))]
    [Arguments("none", (ushort)0)]
    [Arguments("", (ushort)0)]
    public async Task ADebugScriptNamesTheKeysItHolds(string arg, ushort expected)
    {
        // Act
        ushort mods = MouseSelection.ScriptMods(arg);

        // Assert
        await Assert.That(mods).IsEqualTo(expected);
    }
}

/// <summary>selection_word_characters: the punctuation a double-click takes as part of a word.</summary>
public class WordCharactersTests
{
    private static LoadResult Parse(string toml) => SettingsLoader.Parse(toml, "cfg.toml", new LoadOptions());

    [Test]
    public async Task TheDefaultIsWhatPathsUrlsAndOptionsAreMadeOf()
    {
        // Act
        var settings = new Settings();

        // Assert
        await Assert.That(settings.SelectionWordCharacters).IsEqualTo("_-./~:@#%+=?&");
        await Assert.That(WordCharacters.Default).IsEqualTo("_-./~:@#%+=?&");
    }

    [Test]
    [Arguments("_-./~", "_-./~")]
    [Arguments("", "")] // letters and digits only
    [Arguments("_-./~:@#%+=?&,", "_-./~:@#%+=?&,")]
    public async Task ParsesTheSetting(string value, string expected)
    {
        // Act
        var result = Parse($"selection_word_characters = \"{value}\"");

        // Assert
        await Assert.That(result.Settings.SelectionWordCharacters).IsEqualTo(expected);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("a-z")]   // letters always count: a range is a mistake
    [Arguments("_ -")]   // a space never joins words
    [Arguments("_│")]    // characters outside ASCII always count
    public async Task AnythingButAsciiPunctuationIsReportedAndTheDefaultStays(string value)
    {
        // Act
        var result = Parse($"selection_word_characters = \"{value}\"");

        // Assert
        await Assert.That(result.Settings.SelectionWordCharacters).IsEqualTo(WordCharacters.Default);
        await Assert.That(result.Diagnostics.Any(d => d.Contains("selection_word_characters"))).IsTrue();
    }

    [Test]
    public async Task TheSettingsPageListsIt()
    {
        // Act
        var info = SettingsCatalog.All.FirstOrDefault(s => s.Key == "selection_word_characters");

        // Assert
        await Assert.That(info).IsNotNull();
        await Assert.That(info!.Default).IsEqualTo(WordCharacters.Default);
    }

    [Test]
    [Arguments('a', "", true)]
    [Arguments('7', "", true)]
    [Arguments('é', "", true)]   // outside ASCII
    [Arguments('│', "", true)]
    [Arguments(':', "_-", false)]
    [Arguments(':', "_-:", true)]
    [Arguments(',', "_-./~:@#%+=?&", false)]
    [Arguments(' ', " ", false)] // a blank is never part of a word
    public async Task ACharacterIsPartOfAWordWhenItIsALetterADigitOrListed(char c, string punctuation, bool expected)
    {
        // Act
        bool word = WordCharacters.Contains(c, punctuation);

        // Assert
        await Assert.That(word).IsEqualTo(expected);
    }

    [Test]
    [NotInParallel] // sets the process-wide word characters, which every other test reads at their default
    public async Task ADoubleClickFollowsTheSetting()
    {
        // Arrange
        var t = new Terminal(40, 2);
        t.Feed("error: a,b,c src/main.c"u8);
        long line = t.ScreenTopLine;
        string Word(int col)
        {
            var (start, end) = t.WordAt(line, col);
            return t.GetText(line, start, line, end);
        }

        // Act
        string colonByDefault = Word(1), listByDefault = Word(7), pathByDefault = Word(15);
        string colonDropped, listJoined, pathKept;
        try
        {
            WordCharacters.Punctuation = "_-./,";
            (colonDropped, listJoined, pathKept) = (Word(1), Word(7), Word(15));
        }
        finally
        {
            WordCharacters.Punctuation = WordCharacters.Default;
        }

        // Assert
        await Assert.That(colonByDefault).IsEqualTo("error:");
        await Assert.That(listByDefault).IsEqualTo("a");
        await Assert.That(pathByDefault).IsEqualTo("src/main.c");
        await Assert.That(colonDropped).IsEqualTo("error");
        await Assert.That(listJoined).IsEqualTo("a,b,c");
        await Assert.That(pathKept).IsEqualTo("src/main.c");
    }
}
