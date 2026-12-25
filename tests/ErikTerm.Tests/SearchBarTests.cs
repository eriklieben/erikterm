using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>The find bar's query editing, its modes, the current match, stepping, revealing, and vim's search.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[NotInParallel(Isolation.Processes)]
public class SearchBarTests
{
    private const string Text = "foo bar\r\nbaz foo\r\nFoo end\r\n";

    private sealed class Harness : IDisposable
    {
        public readonly Pane Pane;
        public readonly SearchBar Bar = new();
        public Terminal Term => Pane.Term;

        public Harness(string text = Text, int rows = 6)
        {
            Pane = TestPanes.Spawn(40, rows, text);
            Bar.Open(Pane, null, new Theme(), Term.ViewTopLine + Term.Rows - 1, Term.Columns, 0);
        }

        public SearchKeyResult Key(uint key, ushort mod = 0) => Bar.HandleKey(key, mod, 0);
        public SearchMatch? Search(string query)
        {
            Bar.HandleText(query, 0);
            return Update();
        }
        public SearchMatch? Update()
        {
            var reveal = Bar.Update(Term, 0);
            Bar.CompleteScan(Term);
            return reveal;
        }
        /// <summary>Esc, then Ctrl+Shift+F again: with the text of a selection in the pane, or without one (null).</summary>
        public void Reopen(string? selection = null)
        {
            Bar.Close(0);
            Bar.Open(Pane, selection, new Theme(), Term.ViewTopLine + Term.Rows - 1, Term.Columns, 0);
        }
        public void Dispose() => Pane.Dispose();
    }

    [Test]
    public async Task TypingFindsEveryMatchIgnoringCase()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.Search("foo");

        // Assert
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(3);
        await Assert.That(h.Bar.Query).IsEqualTo("foo");
    }

    [Test]
    public async Task TheCurrentMatchIsTheLastOneAboveTheCursor()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.Search("foo");

        // Assert: the anchor is the bottom of the screen, so the newest match.
        await Assert.That(h.Bar.Current).IsEqualTo(h.Bar.Engine.Matches[^1]);
    }

    [Test]
    public async Task AltCMakesItCaseSensitive()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");

        // Act
        var result = h.Key('c', Sdl.KMOD_LALT);
        h.Update();

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.Handled);
        await Assert.That(h.Bar.Engine.CaseSensitive).IsTrue();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(2);
    }

    [Test]
    public async Task AltRTurnsOnRegex()
    {
        // Arrange
        using var h = new Harness();
        h.Search("ba[rz]");

        // Act
        h.Key('r', Sdl.KMOD_LALT);
        h.Update();

        // Assert
        await Assert.That(h.Bar.Engine.UseRegex).IsTrue();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(2);
    }

    [Test]
    public async Task AnotherAltKeyIsNotHandled()
    {
        // Arrange
        using var h = new Harness();

        // Act
        var result = h.Key('x', Sdl.KMOD_LALT);

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.NotHandled);
    }

    [Test]
    public async Task CtrlRCyclesInsensitiveCaseSensitiveRegex()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");
        var modes = new List<(bool Case, bool Regex)>();

        // Act
        for (int i = 0; i < 3; i++)
        {
            h.Key('r', Sdl.KMOD_CTRL);
            h.Update();
            modes.Add((h.Bar.Engine.CaseSensitive, h.Bar.Engine.UseRegex));
        }

        // Assert
        await Assert.That(modes).IsEquivalentTo([(true, false), (true, true), (false, false)], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(Sdl.K_ESCAPE, (ushort)0, "Close")]
    [Arguments(Sdl.K_RETURN, (ushort)0, "Previous")]
    [Arguments(Sdl.K_KP_ENTER, Sdl.KMOD_SHIFT, "Next")]
    [Arguments(Sdl.K_UP, (ushort)0, "Previous")]
    [Arguments(Sdl.K_DOWN, (ushort)0, "Next")]
    [Arguments((uint)'n', Sdl.KMOD_CTRL, "Next")]
    [Arguments((uint)'p', Sdl.KMOD_CTRL, "Previous")]
    [Arguments((uint)'x', Sdl.KMOD_CTRL, "NotHandled")]
    [Arguments((uint)'n', (ushort)(Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT), "NotHandled")]
    [Arguments((uint)'a', (ushort)0, "NotHandled")]
    public async Task KeysSayWhatTheWindowShouldDo(uint key, ushort mod, string expected)
    {
        // Arrange
        using var h = new Harness();

        // Act
        var result = h.Key(key, mod);

        // Assert
        await Assert.That(result.ToString()).IsEqualTo(expected);
    }

    [Test]
    public async Task AClosedBarHandlesNoKeysAndNoText()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.Close(0);

        // Act
        var result = h.Key(Sdl.K_ESCAPE);
        h.Bar.HandleText("x", 0);

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.NotHandled);
        await Assert.That(h.Bar.Query).IsEqualTo("");
        await Assert.That(h.Bar.IsActive).IsFalse();
    }

    [Test]
    public async Task BackspaceDeletesOneCharacter()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foox", 0);

        // Act
        h.Key(Sdl.K_BACKSPACE);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("foo");
    }

    [Test]
    public async Task BackspaceTakesASurrogatePairWhole()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("a\U0001F600", 0);

        // Act
        h.Key(Sdl.K_BACKSPACE);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("a");
    }

    [Test]
    public async Task CtrlBackspaceDeletesTheLastWord()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foo bar  ", 0);

        // Act
        h.Key(Sdl.K_BACKSPACE, Sdl.KMOD_CTRL);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("foo ");
    }

    [Test]
    public async Task CtrlBackspaceOnOneWordEmptiesTheQuery()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foo", 0);

        // Act
        h.Key(Sdl.K_BACKSPACE, Sdl.KMOD_CTRL);
        h.Key(Sdl.K_BACKSPACE);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("");
    }

    [Test]
    public async Task CtrlUClearsTheQuery()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foo", 0);

        // Act
        var result = h.Key('u', Sdl.KMOD_CTRL);

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.Handled);
        await Assert.That(h.Bar.Query).IsEqualTo("");
    }

    [Test]
    public async Task TypingAfterOpeningAgainReplacesTheLastSearch()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");
        h.Reopen();

        // Act
        h.Search("bar");

        // Assert: not "foobar".
        await Assert.That(h.Bar.Query).IsEqualTo("bar");
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task OpeningAgainKeepsTheLastSearchSoEnterRepeatsIt()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");

        // Act
        h.Reopen();
        h.Update();
        var enter = h.Key(Sdl.K_RETURN);
        var older = h.Bar.Step(-1, 0);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("foo");
        await Assert.That(h.Bar.QuerySelected).IsTrue();
        await Assert.That(enter).IsEqualTo(SearchKeyResult.Previous);
        await Assert.That(older).IsEqualTo(h.Bar.Engine.Matches[1]);
    }

    [Test]
    public async Task ASelectionHandedInIsReplacedByTypingToo()
    {
        // Arrange
        using var h = new Harness();
        h.Reopen(selection: "baz");

        // Act
        h.Bar.HandleText("end", 0);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("end");
    }

    [Test]
    public async Task PastingAfterOpeningAgainReplacesTheLastSearch()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");
        h.Reopen();

        // Act
        h.Bar.Paste("bar", 0);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("bar");
    }

    [Test]
    [Arguments((ushort)0)]
    [Arguments(Sdl.KMOD_CTRL)]
    public async Task BackspaceAfterOpeningAgainDeletesTheWholeSearch(ushort mod)
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo bar");
        h.Reopen();

        // Act
        h.Key(Sdl.K_BACKSPACE, mod);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("");
        await Assert.That(h.Bar.QuerySelected).IsFalse();
    }

    [Test]
    [Arguments(Sdl.K_RIGHT)]
    [Arguments(Sdl.K_END)]
    public async Task RightOrEndAfterOpeningAgainKeepsTheTextToAddToIt(uint key)
    {
        // Arrange
        using var h = new Harness();
        h.Search("fo");
        h.Reopen();

        // Act
        var result = h.Key(key);
        h.Bar.HandleText("o", 0);

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.Handled);
        await Assert.That(h.Bar.Query).IsEqualTo("foo");
    }

    [Test]
    public async Task WhatWasTypedSinceOpeningIsNotSelected()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.Bar.HandleText("fo", 0);
        h.Bar.HandleText("o", 0);

        // Assert
        await Assert.That(h.Bar.QuerySelected).IsFalse();
        await Assert.That(h.Bar.Query).IsEqualTo("foo");
    }

    [Test]
    public async Task PastedLineBreaksBecomeSpaces()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.Bar.Paste("foo\r\nbar", 0);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("foo bar");
    }

    [Test]
    public async Task StepGoesToAnOlderMatch()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");

        // Act
        var older = h.Bar.Step(-1, 0);

        // Assert
        await Assert.That(older).IsEqualTo(h.Bar.Engine.Matches[1]);
        await Assert.That(h.Bar.Current).IsEqualTo(older);
    }

    [Test]
    public async Task StepPastTheNewestWrapsToTheOldest()
    {
        // Arrange: the newest match is current.
        using var h = new Harness();
        h.Search("foo");

        // Act
        var wrapped = h.Bar.Step(1, 0);

        // Assert
        await Assert.That(wrapped).IsEqualTo(h.Bar.Engine.Matches[0]);
    }

    [Test]
    public async Task StepWithoutMatchesReturnsNothing()
    {
        // Arrange
        using var h = new Harness();
        h.Search("nothing like it");

        // Act
        var step = h.Bar.Step(1, 0);

        // Assert
        await Assert.That(step).IsNull();
        await Assert.That(h.Bar.Current).IsNull();
    }

    [Test]
    public async Task AMatchOffScreenIsRevealedOnce()
    {
        // Arrange: the only match scrolled off the top of a three-row screen.
        string text = "needle\r\n" + string.Concat(Enumerable.Range(0, 20).Select(i => $"line {i}\r\n"));
        using var h = new Harness(text, rows: 3);

        // Act
        h.Bar.HandleText("needle", 0);
        SearchMatch? first = null;
        for (int i = 0; i < 10 && first is null; i++) first = h.Bar.Update(h.Term, 0);
        var again = h.Bar.Update(h.Term, 0);

        // Assert
        await Assert.That(first).IsNotNull();
        await Assert.That(first!.Value.StartCol).IsEqualTo(0);
        await Assert.That(again).IsNull();
    }

    [Test]
    public async Task AMatchOnScreenIsNotRevealed()
    {
        // Arrange
        using var h = new Harness();

        // Act
        var reveal = h.Search("end");

        // Assert
        await Assert.That(reveal).IsNull();
        await Assert.That(h.Bar.Current).IsNotNull();
    }

    [Test]
    public async Task OpenAtShowsTheGivenMatchAtOnce()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.Close(0);
        var match = new SearchMatch(0, 0, 0, 2);

        // Act
        h.Bar.OpenAt(h.Pane, "foo", caseSensitive: true, regex: false, match, new Theme(), 0);

        // Assert
        await Assert.That(h.Bar.Current).IsEqualTo(match);
        await Assert.That(h.Bar.Query).IsEqualTo("foo");
        await Assert.That(h.Bar.Engine.CaseSensitive).IsTrue();
    }

    [Test]
    public async Task OpenAtKeepsItsMatchWhileTheScanCatchesUp()
    {
        // Arrange
        using var h = new Harness();
        var match = new SearchMatch(0, 0, 0, 2);
        h.Bar.OpenAt(h.Pane, "foo", caseSensitive: false, regex: false, match, new Theme(), 0);

        // Act
        h.Update();
        h.Bar.Update(h.Term, 0);

        // Assert: the outside pick is a real match here, so it stays current.
        await Assert.That(h.Bar.Current).IsEqualTo(match);
    }

    [Test]
    public async Task AReflowForgetsTheCurrentMatchUntilTheNextUpdate()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");

        // Act
        h.Bar.OnReflow();
        var before = h.Bar.Current;
        h.Update();

        // Assert
        await Assert.That(before).IsNull();
        await Assert.That(h.Bar.Current).IsNotNull();
    }

    [Test]
    public async Task DetachingItsPaneClosesTheBar()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.Bar.Detach(h.Pane);

        // Assert
        await Assert.That(h.Bar.Pane).IsNull();
        await Assert.That(h.Bar.IsOpen).IsFalse();
        await Assert.That(h.Bar.IsVisible(0)).IsFalse();
    }

    [Test]
    public async Task DetachingAnotherPaneChangesNothing()
    {
        // Arrange
        using var h = new Harness();
        using var other = TestPanes.Spawn();

        // Act
        h.Bar.Detach(other);

        // Assert
        await Assert.That(h.Bar.Pane).IsSameReferenceAs(h.Pane);
        await Assert.That(h.Bar.IsOpen).IsTrue();
    }

    [Test]
    public async Task VimSearchHidesTheBarAndHighlightsItsPattern()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.Bar.BeginVim(h.Pane, "Foo", new Theme(), 0);
        h.Bar.Update(h.Term, 0);
        h.Bar.CompleteScan(h.Term);

        // Assert: smartcase, an upper-case letter makes it case-sensitive.
        await Assert.That(h.Bar.IsOpen).IsFalse();
        await Assert.That(h.Bar.IsVim).IsTrue();
        await Assert.That(h.Bar.IsActive).IsTrue();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task VimSearchKeepsTheBarsQuery()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("bar", 0);

        // Act
        h.Bar.BeginVim(h.Pane, "foo", new Theme(), 0);
        h.Bar.EndVim(0);

        // Assert
        await Assert.That(h.Bar.Query).IsEqualTo("bar");
        await Assert.That(h.Bar.IsVim).IsFalse();
    }

    [Test]
    public async Task AVimPatternErrorIsReportedOnlyInVim()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.BeginVim(h.Pane, "foo(", new Theme(), 0);

        // Act
        h.Bar.Update(h.Term, 0);
        string? during = h.Bar.VimError;
        h.Bar.EndVim(0);

        // Assert
        await Assert.That(during).IsNotNull();
        await Assert.That(h.Bar.VimError).IsNull();
    }

    [Test]
    public async Task VimSetsItsOwnCurrentMatch()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.BeginVim(h.Pane, "foo", new Theme(), 0);
        h.Bar.CompleteScan(h.Term);
        var match = h.Bar.Engine.Matches[1];

        // Act
        h.Bar.SetCurrent(match, 0);
        h.Bar.Update(h.Term, 0);

        // Assert
        await Assert.That(h.Bar.Current).IsEqualTo(match);
    }

    [Test]
    public async Task SettingNoCurrentMatchClearsIt()
    {
        // Arrange
        using var h = new Harness();
        h.Search("foo");

        // Act
        h.Bar.SetCurrent(null, 0);

        // Assert
        await Assert.That(h.Bar.Current).IsNull();
    }

    [Test]
    public async Task UpdateDoesNothingWhileInactive()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foo", 0);
        h.Bar.Close(0);

        // Act
        var reveal = h.Bar.Update(h.Term, 0);
        h.Bar.CompleteScan(h.Term);

        // Assert
        await Assert.That(reveal).IsNull();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments(0L, 600)]
    [Arguments(100L, 500)]
    [Arguments(700L, 360)]
    public async Task TheCaretBlinksOnAFixedRhythm(long now, int expected)
    {
        // Arrange
        using var h = new Harness();

        // Act
        int ms = h.Bar.MsUntilCaretChange(now);

        // Assert
        await Assert.That(ms).IsEqualTo(expected);
    }

    [Test]
    public async Task AClosedBarNeedsNoCaretWake()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.Close(0);

        // Act
        int ms = h.Bar.MsUntilCaretChange(100);

        // Assert
        await Assert.That(ms).IsEqualTo(int.MaxValue);
    }

    [Test]
    public async Task ThePointerIsOnlyOverTheBarWhereItWasDrawn()
    {
        // Arrange: nothing drawn yet.
        using var h = new Harness();

        // Act
        bool over = h.Bar.HandleMouseMove(5, 5);
        var click = h.Bar.HandleMouseDown(5, 5, 0);

        // Assert
        await Assert.That(over).IsFalse();
        await Assert.That(click).IsNull();
        await Assert.That(h.Bar.Contains(5, 5)).IsFalse();
    }

    // ---- Where the bar sits ---------------------------------------------------------------------------

    /// <summary>Cells of 10 by 20 pixels; the bar over all of rows 0 and 1 at the top, or of rows 4 and 5 at the bottom.</summary>
    private static readonly ErikTerm.Ui.SearchBarDock.Layout Layout =
        new(new ErikTerm.Ui.RectF(0, 0, 400, 40), new ErikTerm.Ui.RectF(0, 80, 400, 40), 0, 0, 10, 20);

    [Test]
    public async Task TheBarMovesToTheBottomWhenTheCurrentMatchIsUnderIt()
    {
        // Arrange: the only match is in the first row of a pane with no history above it, so no scrolling can free it
        using var h = new Harness();
        h.Bar.SetLayout(in Layout);

        // Act
        h.Search("bar");

        // Assert
        await Assert.That(h.Bar.Current!.Value.StartLine).IsEqualTo(h.Term.FirstLine);
        await Assert.That(h.Bar.AtBottom).IsTrue();
    }

    [Test]
    public async Task TheBarStaysAtTheTopOverRowsWithoutTheCurrentMatch()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.SetLayout(in Layout);

        // Act: "end" is in the third row
        h.Search("end");

        // Assert
        await Assert.That(h.Bar.AtBottom).IsFalse();
    }

    [Test]
    public async Task TheBarComesBackUpWhenTheCurrentMatchIsUnderItAtTheBottom()
    {
        // Arrange: a match in the first row and one in the last; the bar went down for the first
        using var h = new Harness("top hit\r\n\r\n\r\n\r\n\r\nlow hit");
        h.Bar.SetLayout(in Layout);
        h.Search("top");
        bool wentDown = h.Bar.AtBottom;
        h.Key('u', Sdl.KMOD_CTRL);

        // Act
        h.Search("low");

        // Assert
        await Assert.That(wentDown).IsTrue();
        await Assert.That(h.Bar.AtBottom).IsFalse();
    }

    [Test]
    public async Task SteppingToAMatchUnderTheBarMovesIt()
    {
        // Arrange: three matches, the newest (third row) is current
        using var h = new Harness();
        h.Bar.SetLayout(in Layout);
        h.Search("foo");
        bool before = h.Bar.AtBottom;

        // Act: one older, in the second row
        h.Bar.Step(-1, 0);
        h.Update();

        // Assert
        await Assert.That(before).IsFalse();
        await Assert.That(h.Bar.AtBottom).IsTrue();
    }

    [Test]
    public async Task AMomentAfterTypingTheBarAlsoLeavesAnotherMatchItHides()
    {
        // Arrange: the current match is the newest, in the third row; an older one sits under the bar in the first
        using var h = new Harness("hit one\r\n\r\nhit two\r\n");
        h.Bar.SetLayout(in Layout);
        h.Bar.HandleText("hit", 0);
        h.Bar.Update(h.Term, 0);
        h.Bar.CompleteScan(h.Term);

        // Act
        h.Bar.Update(h.Term, 100);
        bool whileTyping = h.Bar.AtBottom;
        h.Bar.Update(h.Term, 400);

        // Assert
        await Assert.That(h.Bar.Current!.Value.StartLine).IsEqualTo(h.Term.FirstLine + 2);
        await Assert.That(whileTyping).IsFalse();
        await Assert.That(h.Bar.AtBottom).IsTrue();
    }

    [Test]
    public async Task OnceTheViewSettlesOnAMatchTheBarAlsoLeavesAnotherOneItHides()
    {
        // Arrange: as above, still within the moment after typing
        using var h = new Harness("hit one\r\n\r\nhit two\r\n");
        h.Bar.SetLayout(in Layout);
        h.Bar.HandleText("hit", 0);
        h.Bar.Update(h.Term, 0);
        h.Bar.CompleteScan(h.Term);
        h.Bar.Update(h.Term, 0);
        bool before = h.Bar.AtBottom;

        // Act: the scroll to a match has ended (WindowSearch says so)
        h.Bar.ViewSettled();
        h.Bar.Update(h.Term, 0);

        // Assert
        await Assert.That(before).IsFalse();
        await Assert.That(h.Bar.AtBottom).IsTrue();
    }

    [Test]
    public async Task OpenedAgainWithTheLastSearchTheBarLeavesAMatchItHidesAfterAMoment()
    {
        // Arrange: searched, closed and opened again, which puts the bar back at the top over the older match
        using var h = new Harness("hit one\r\n\r\nhit two\r\n");
        h.Bar.SetLayout(in Layout);
        h.Search("hit");
        h.Reopen();

        // Act
        h.Bar.Update(h.Term, 0);
        bool atOnce = h.Bar.AtBottom;
        h.Bar.Update(h.Term, 400);

        // Assert
        await Assert.That(atOnce).IsFalse();
        await Assert.That(h.Bar.AtBottom).IsTrue();
    }

    [Test]
    public async Task TheCaretWakeComesSoonerWhileTypingRests()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foo", 0);
        h.Bar.Update(h.Term, 0);

        // Act
        int ms = h.Bar.MsUntilCaretChange(100);

        // Assert: 300 ms until the bar looks at what it hides, before the caret's 500
        await Assert.That(ms).IsEqualTo(300);
    }

    [Test]
    public async Task OpeningTheBarAgainPutsItBackAtTheTop()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.SetLayout(in Layout);
        h.Search("bar");

        // Act
        h.Reopen();

        // Assert
        await Assert.That(h.Bar.AtBottom).IsFalse();
    }

    // ---- Limited to one command (SearchInCommand) -----------------------------------------------------

    private const string A = "\e]133;A\e\\", B = "\e]133;B\e\\", C = "\e]133;C\e\\", D = "\e]133;D;0\e\\";

    /// <summary>Two commands that each printed "needle", and a prompt: "one" on lines 0 to 2, "two" on lines 3 to 5.</summary>
    private const string TwoCommands = $"{A}$ {B}one\r\n{C}alpha\r\nneedle 1\r\n{D}{A}$ {B}two\r\n{C}needle 2\r\nneedle 3\r\n{D}{A}$ {B}";

    /// <summary>The bar opened in the first command of <see cref="TwoCommands"/>.</summary>
    private static Harness InFirstCommand()
    {
        var h = new Harness(TwoCommands, rows: 12);
        h.Bar.Close(0);
        var block = h.Term.CommandAt(h.Term.FirstLine + 1)!.Value;
        h.Bar.OpenIn(h.Pane, new SearchScope(block.PromptLine, block.OutputEnd, Follows: false), null, new Theme(), h.Term.ViewTopLine + h.Term.Rows - 1, h.Term.Columns, 0);
        return h;
    }

    [Test]
    public async Task OpenedInACommandOnlyThatCommandIsSearched()
    {
        // Arrange
        using var h = InFirstCommand();

        // Act
        h.Search("needle");

        // Assert
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(1);
        await Assert.That(h.Bar.Current!.Value.StartLine).IsEqualTo(h.Term.FirstLine + 2);
        await Assert.That(h.Bar.Scope).IsEqualTo(new SearchScope(h.Term.FirstLine, h.Term.FirstLine + 2, false));
    }

    [Test]
    public async Task TheCommandLineItselfIsSearchedToo()
    {
        // Arrange
        using var h = InFirstCommand();

        // Act
        h.Search("one");

        // Assert
        await Assert.That(h.Bar.Engine.Matches).IsEquivalentTo([new SearchMatch(h.Term.FirstLine, 2, h.Term.FirstLine, 4)]);
    }

    [Test]
    public async Task AltLWidensTheSearchToThePaneAndLimitsItAgain()
    {
        // Arrange
        using var h = InFirstCommand();
        h.Search("needle");

        // Act
        var result = h.Key('l', Sdl.KMOD_LALT);
        h.Update();
        int widened = h.Bar.Engine.Matches.Count;
        bool limitedWhileWide = h.Bar.Scope is not null;
        h.Key('l', Sdl.KMOD_LALT);
        h.Update();

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.Handled);
        await Assert.That(widened).IsEqualTo(3);
        await Assert.That(limitedWhileWide).IsFalse();
        await Assert.That(h.Bar.HasScope).IsTrue();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AltLIsNotTheBarsKeyWithoutACommand()
    {
        // Arrange: opened the usual way
        using var h = new Harness(TwoCommands, rows: 12);

        // Act
        var result = h.Key('l', Sdl.KMOD_LALT);

        // Assert
        await Assert.That(result).IsEqualTo(SearchKeyResult.NotHandled);
    }

    [Test]
    public async Task OpeningTheBarTheUsualWaySearchesThePaneAgain()
    {
        // Arrange
        using var h = InFirstCommand();
        h.Search("needle");

        // Act
        h.Reopen();
        h.Update();

        // Assert
        await Assert.That(h.Bar.HasScope).IsFalse();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(3);
    }

    [Test]
    public async Task ACommandThatStillRunsIsSearchedAsItPrintsUntilTheNextPrompt()
    {
        // Arrange: opened in a command that hasn't ended
        using var h = new Harness($"{A}$ {B}make\r\n{C}needle 1\r\n", rows: 12);
        h.Bar.Close(0);
        h.Bar.OpenIn(h.Pane, new SearchScope(h.Term.FirstLine, h.Term.FirstLine + 1, Follows: true), null, new Theme(), h.Term.ViewTopLine + h.Term.Rows - 1, h.Term.Columns, 0);
        h.Search("needle");
        int first = h.Bar.Engine.Matches.Count;

        // Act: more output, then the command ends and another one prints the word too
        h.Term.Feed(System.Text.Encoding.UTF8.GetBytes("needle 2\r\n"));
        h.Update();
        int grown = h.Bar.Engine.Matches.Count;
        h.Term.Feed(System.Text.Encoding.UTF8.GetBytes($"{D}{A}$ {B}echo needle\r\n{C}needle 3\r\n{D}{A}$ {B}"));
        h.Update();

        // Assert
        await Assert.That(first).IsEqualTo(1);
        await Assert.That(grown).IsEqualTo(2);
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(2);
        await Assert.That(h.Bar.Scope).IsEqualTo(new SearchScope(h.Term.FirstLine, h.Term.FirstLine + 2, false));
    }

    [Test]
    public async Task AReflowDropsTheLimitWithItsOldLineNumbers()
    {
        // Arrange
        using var h = InFirstCommand();
        h.Search("needle");

        // Act
        h.Bar.OnReflow();
        h.Update();

        // Assert
        await Assert.That(h.Bar.HasScope).IsFalse();
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(3);
    }

    [Test]
    public async Task VimsSearchIsNotLimitedToTheCommand()
    {
        // Arrange
        using var h = InFirstCommand();
        h.Search("needle");

        // Act
        h.Bar.BeginVim(h.Pane, "needle", new Theme(), 0);
        h.Bar.Update(h.Term, 0);
        h.Bar.CompleteScan(h.Term);

        // Assert
        await Assert.That(h.Bar.Engine.Matches.Count).IsEqualTo(3);
    }

    [Test]
    public async Task OnlyTheOpenBarsPaneShowsWhatIsSearched()
    {
        // Arrange
        using var h = InFirstCommand();
        using var other = TestPanes.Spawn();

        // Act
        var here = h.Bar.ScopeIn(h.Pane);
        var elsewhere = h.Bar.ScopeIn(other);
        h.Bar.Close(0);

        // Assert
        await Assert.That(here).IsNotNull();
        await Assert.That(elsewhere).IsNull();
        await Assert.That(h.Bar.ScopeIn(h.Pane)).IsNull();
    }

    [Test]
    public async Task ToggleCaseAndRegexFlipTheModes()
    {
        // Arrange
        using var h = new Harness();
        h.Bar.HandleText("foo", 0);

        // Act
        h.Bar.ToggleCase(0);
        h.Bar.ToggleRegex(0);
        h.Update();

        // Assert
        await Assert.That(h.Bar.Engine.CaseSensitive).IsTrue();
        await Assert.That(h.Bar.Engine.UseRegex).IsTrue();
    }
}
