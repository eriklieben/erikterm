using System.Text;
using ErikTerm.App.Panes;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>What a double-click (a word) and a triple-click (a line) select, on a line that wraps onto the next row.</summary>
public class SelectionTests
{
    // On a 20-column screen: "see https://example." / "com/a/b/c ok".
    private const string WrappedUrl = "see https://example.com/a/b/c ok";

    private static Terminal Screen(string text, int columns = 20, int rows = 5)
    {
        var t = new Terminal(columns, rows);
        t.Feed(Encoding.UTF8.GetBytes(text));
        return t;
    }

    /// <summary>A click on screen row <paramref name="row"/>, column <paramref name="col"/>: twice for a word, three times for a line.</summary>
    private static Selection Click(Terminal t, SelectionMode mode, int row, int col) =>
        new() { AnchorLine = t.ScreenTopLine + row, AnchorCol = col, HeadLine = t.ScreenTopLine + row, HeadCol = col, Mode = mode };

    [Test]
    [Arguments(0, 10)] // on the part before the wrap
    [Arguments(1, 2)]  // on the part after it
    public async Task DoubleClickSelectsAWordThatWrapsOnBothRows(int row, int col)
    {
        // Arrange
        var t = Screen(WrappedUrl);
        long top = t.ScreenTopLine;

        // Act
        var selection = Click(t, SelectionMode.Word, row, col);
        var range = selection.Range(t);
        string text = selection.Text(t);

        // Assert
        await Assert.That(range).IsEqualTo((top, 4, top + 1, 8));
        await Assert.That(text).IsEqualTo("https://example.com/a/b/c");
    }

    [Test]
    public async Task DoubleClickFollowsAWordOverMoreThanTwoRows()
    {
        // Arrange: 45 characters on rows of 20.
        var t = Screen("go " + new string('x', 45) + " end");
        long top = t.ScreenTopLine;

        // Act: on the middle row.
        var range = Click(t, SelectionMode.Word, 1, 7).Range(t);

        // Assert
        await Assert.That(range).IsEqualTo((top, 3, top + 2, 7));
    }

    [Test]
    public async Task DoubleClickStaysOnItsRowWhenTheNextLineIsANewLine()
    {
        // Arrange: the first line fills its row, and the program ended it itself.
        var t = Screen(new string('a', 20) + "\r\nbbb ccc");
        long top = t.ScreenTopLine;

        // Act
        var first = Click(t, SelectionMode.Word, 0, 5).Range(t);
        var second = Click(t, SelectionMode.Word, 1, 1).Range(t);

        // Assert
        await Assert.That(first).IsEqualTo((top, 0, top, 19));
        await Assert.That(second).IsEqualTo((top + 1, 0, top + 1, 2));
    }

    [Test]
    public async Task DoubleClickStopsAtABlankAtTheWrap()
    {
        // Arrange: the row ends in a space, so "next" on the second row is a word of its own.
        var t = Screen("0123456789012345678 next");
        long top = t.ScreenTopLine;

        // Act
        var before = Click(t, SelectionMode.Word, 0, 3).Range(t);
        var after = Click(t, SelectionMode.Word, 1, 2).Range(t);

        // Assert
        await Assert.That(before).IsEqualTo((top, 0, top, 18));
        await Assert.That(after).IsEqualTo((top + 1, 0, top + 1, 3));
    }

    [Test]
    public async Task DoubleClickFollowsAWordPastTheBlankAWideCharacterLeftAtTheEdge()
    {
        // Arrange: 世 does not fit in the last column, which stays empty; it starts the second row.
        var t = Screen(new string('a', 19) + "世界 b");
        long top = t.ScreenTopLine;

        // Act
        var fromFirstRow = Click(t, SelectionMode.Word, 0, 5);
        var fromSecondRow = Click(t, SelectionMode.Word, 1, 2);
        string text = fromFirstRow.Text(t);

        // Assert
        await Assert.That(fromFirstRow.Range(t)).IsEqualTo((top, 0, top + 1, 3));
        await Assert.That(fromSecondRow.Range(t)).IsEqualTo((top, 0, top + 1, 3));
        await Assert.That(text).IsEqualTo(new string('a', 19) + "世界");
    }

    [Test]
    public async Task ADraggedWordSelectionStartsWhereItsFirstWordStartsAboveTheRow()
    {
        // Arrange: pressed on the URL's second row, dragged right to "ok" on the same row.
        var t = Screen(WrappedUrl);
        long top = t.ScreenTopLine;
        var selection = new Selection { AnchorLine = top + 1, AnchorCol = 2, HeadLine = top + 1, HeadCol = 11, Mode = SelectionMode.Word };

        // Act
        var range = selection.Range(t);
        string text = selection.Text(t);

        // Assert: the whole URL, from the row above.
        await Assert.That(range).IsEqualTo((top, 4, top + 1, 11));
        await Assert.That(text).IsEqualTo("https://example.com/a/b/c ok");
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task TripleClickSelectsTheWholeWrappedLine(int row)
    {
        // Arrange
        var t = Screen("before\r\n" + WrappedUrl + "\r\nafter");
        long top = t.ScreenTopLine;

        // Act
        var selection = Click(t, SelectionMode.Line, 1 + row, 3);
        var range = selection.Range(t);
        string text = selection.Text(t);

        // Assert
        await Assert.That(range).IsEqualTo((top + 1, 0, top + 2, 19));
        await Assert.That(text).IsEqualTo(WrappedUrl);
    }

    [Test]
    public async Task TripleClickOnALineThatFitsSelectsThatRow()
    {
        // Arrange
        var t = Screen("before\r\n" + WrappedUrl + "\r\nafter");
        long top = t.ScreenTopLine;

        // Act
        var range = Click(t, SelectionMode.Line, 3, 2).Range(t);

        // Assert
        await Assert.That(range).IsEqualTo((top + 3, 0, top + 3, 19));
    }

    [Test]
    public async Task VimsLineSelectionKeepsToItsRows()
    {
        // Arrange: vim's V counts screen rows, and the selection only shows what vim will yank.
        var t = Screen(WrappedUrl);
        long top = t.ScreenTopLine;
        var selection = Click(t, SelectionMode.Line, 1, 0);
        selection.Vim = true;

        // Act
        var range = selection.Range(t);

        // Assert
        await Assert.That(range).IsEqualTo((top + 1, 0, top + 1, 19));
    }

    [Test]
    public async Task AWrappedWordIsFollowedIntoTheScrollback()
    {
        // Arrange: the URL's first row has scrolled off a two-row screen.
        var t = Screen(WrappedUrl + "\r\nlast", rows: 2);
        long urlStart = t.ScreenTopLine - 1;

        // Act: on its second row, the top of the screen.
        var word = t.WordSpan(t.ScreenTopLine, 2);
        var line = t.WrappedLine(t.ScreenTopLine);

        // Assert
        await Assert.That(word).IsEqualTo((urlStart, 4, urlStart + 1, 8));
        await Assert.That(line).IsEqualTo((urlStart, urlStart + 1));
    }
}
