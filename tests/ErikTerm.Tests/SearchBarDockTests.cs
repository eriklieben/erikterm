using System.Text;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>
/// Where the find bar sits: a pane of 40 columns and 6 rows in cells of 10 by 20 pixels, the bar over the right half of
/// rows 0 and 1 at the top, or of rows 4 and 5 at the bottom.
/// </summary>
public class SearchBarDockTests
{
    private static readonly SearchBarDock.Layout Layout = new(new RectF(200, 0, 200, 40), new RectF(200, 80, 200, 40), 0, 0, 10, 20);
    private static readonly SearchBarDock.View View = new(100, 6, 40);

    /// <summary>A match on one row of the view, from one column to another.</summary>
    private static SearchMatch At(int row, int startCol, int endCol) => new(View.Top + row, startCol, View.Top + row, endCol);

    /// <summary>A search of a 40 by 6 screen that starts at line 100 of the history, for "x".</summary>
    private static (TerminalSearch Search, SearchBarDock.View View) Screen(params string[] rows)
    {
        var t = new Terminal(40, 6, 1000);
        t.Feed(Encoding.UTF8.GetBytes(string.Join("\r\n", rows)));
        var search = new TerminalSearch();
        search.SetQuery("x", false, false);
        while (true) { search.Step(t); if (search.Complete) break; }
        return (search, new SearchBarDock.View(t.ViewTopLine, t.Rows, t.Columns));
    }

    [Test]
    [Arguments(0, 25, 27, true)]   // under the bar
    [Arguments(1, 18, 20, true)]   // its last cell reaches under the bar's left edge
    [Arguments(0, 4, 6, false)]    // left of it
    [Arguments(1, 17, 19, false)]  // ends just before it
    [Arguments(2, 25, 27, false)]  // below it
    public async Task TheTopBarCoversAMatchThatSharesCellsWithIt(int row, int startCol, int endCol, bool expected)
    {
        // Act
        bool covered = SearchBarDock.Covers(Layout.Top, in Layout, in View, At(row, startCol, endCol));

        // Assert
        await Assert.That(covered).IsEqualTo(expected);
    }

    [Test]
    public async Task AMatchThatWrapsIsCoveredWhereItsFirstRowRunsUnderTheBar()
    {
        // Arrange: from column 38 of row 1 to column 3 of row 2
        var match = new SearchMatch(View.Top + 1, 38, View.Top + 2, 3);

        // Act
        bool top = SearchBarDock.Covers(Layout.Top, in Layout, in View, match);
        bool bottom = SearchBarDock.Covers(Layout.Bottom, in Layout, in View, match);

        // Assert
        await Assert.That(top).IsTrue();
        await Assert.That(bottom).IsFalse();
    }

    [Test]
    public async Task AMatchOutOfViewIsNotCovered()
    {
        // Arrange: the row above the view
        var match = At(-1, 25, 27);

        // Act
        bool covered = SearchBarDock.Covers(Layout.Top, in Layout, in View, match);

        // Assert
        await Assert.That(covered).IsFalse();
    }

    [Test]
    public async Task TheBarLeavesTheCurrentMatchItCovers()
    {
        // Arrange
        var (search, view) = Screen("", "", "", "", "", "");

        // Act
        bool fromTop = SearchBarDock.ShouldMove(atBottom: false, in Layout, in view, new SearchMatch(view.Top, 25, view.Top, 27), search, settled: false);
        bool fromBottom = SearchBarDock.ShouldMove(atBottom: true, in Layout, in view, new SearchMatch(view.Top + 5, 25, view.Top + 5, 27), search, settled: false);

        // Assert
        await Assert.That(fromTop).IsTrue();
        await Assert.That(fromBottom).IsTrue();
    }

    [Test]
    public async Task TheBarStaysWhereItDoesNotCoverTheCurrentMatch()
    {
        // Arrange: the current match is under the bar's other place
        var (search, view) = Screen("", "", "", "", "", "");
        var current = new SearchMatch(view.Top + 5, 25, view.Top + 5, 27);

        // Act
        bool move = SearchBarDock.ShouldMove(atBottom: false, in Layout, in view, current, search, settled: true);

        // Assert
        await Assert.That(move).IsFalse();
    }

    [Test]
    public async Task TheBarStaysWhenBothPlacesCoverTheCurrentMatch()
    {
        // Arrange: one match over every row
        var (search, view) = Screen("", "", "", "", "", "");
        var current = new SearchMatch(view.Top, 0, view.Top + 5, 39);

        // Act
        bool move = SearchBarDock.ShouldMove(atBottom: false, in Layout, in view, current, search, settled: false);

        // Assert
        await Assert.That(move).IsFalse();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, true)]
    public async Task OnceTheViewHasSettledTheBarAlsoLeavesAnotherMatchItHides(bool settled, bool expected)
    {
        // Arrange: the current match in the middle, another one under the bar at the top, none at the bottom
        var (search, view) = Screen(new string(' ', 30) + "x", "", "x", "", "", "");
        var current = search.Matches[1];

        // Act
        bool move = SearchBarDock.ShouldMove(atBottom: false, in Layout, in view, current, search, settled);

        // Assert
        await Assert.That(move).IsEqualTo(expected);
    }

    [Test]
    public async Task TheBarStaysWhenTheOtherPlaceHidesAMatchToo()
    {
        // Arrange: matches under both places
        var (search, view) = Screen(new string(' ', 30) + "x", "", "x", "", "", new string(' ', 30) + "x");
        var current = search.Matches[1];

        // Act
        bool move = SearchBarDock.ShouldMove(atBottom: false, in Layout, in view, current, search, settled: true);

        // Assert
        await Assert.That(move).IsFalse();
    }

    [Test]
    public async Task ABarThatWasNeverDrawnDoesNotMove()
    {
        // Arrange
        var (search, view) = Screen("", "", "", "", "", "");
        SearchBarDock.Layout none = default;

        // Act
        bool move = SearchBarDock.ShouldMove(atBottom: false, in none, in view, new SearchMatch(view.Top, 25, view.Top, 27), search, settled: true);

        // Assert
        await Assert.That(move).IsFalse();
    }
}
