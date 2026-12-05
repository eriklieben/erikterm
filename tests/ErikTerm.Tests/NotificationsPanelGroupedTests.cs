using ErikTerm.App;
using ErikTerm.App.Native;
using ErikTerm.App.Notifications;
using ErikTerm.App.Ui;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// The Notifications panel over its groups: moving past headers, This window, folding, the detail view and switching
/// to it, and which view it opens in (Ui/NotificationsPanel.cs, Ui/NotificationsPanelDetail.cs).
/// </summary>
public class NotificationsPanelGroupedTests
{
    private const uint Here = 6, Other = 4;

    private sealed class Harness
    {
        public readonly NotificationCenter Center = new(new FakeDesktop());
        public readonly FakeNotificationPlaces Places = new();
        public readonly NotificationsPanel Panel = new();
        public readonly List<string> Jumped = [];
        public readonly List<NotificationView> Switched = [];
        private long _at = 1000;

        public Harness()
        {
            Panel.Center = Center;
            Panel.Viewer = Here;
            Panel.Places = Places;
            Panel.Jump = it => Jumped.Add(it.Who);
            Panel.ViewChanged = Switched.Add;
        }

        /// <summary>Posts from pane <paramref name="pane"/> in window <paramref name="window"/> (a live pane unless <paramref name="closed"/>).</summary>
        public void Post(int pane, string who, uint window = Here, bool closed = false, bool waiting = false, int lead = 0)
        {
            if (!closed) Places.Pane(pane, window, 1, pane, lead);
            var sender = new NotificationSender(who, waiting ? "needs permission" : "finished", lead > 0, lead, 1, pane);
            Center.Post(new NotificationRequest(pane, NotificationSource.Agent, waiting ? NotificationPriority.Waiting : NotificationPriority.Normal,
                "Claude", $"{who} finished", "body", window, Sender: sender), new NotificationContext(false, true, _at += 1000));
        }

        public void Open(NotificationView view = NotificationView.Grouped) => Panel.Open(new Theme(), 100_000, view);
        public void Key(uint key, ushort mod = 0) => Panel.HandleKey(key, mod, 100_000);
        public string? Selected => Panel.Selected?.Item?.Who ?? Panel.Selected?.Text;
    }

    [Test]
    public async Task ItOpensOnTheFirstRowAndArrowsSkipTheHeaders()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "first");
        h.Post(2, "second", window: Other);
        h.Open();
        string? opened = h.Selected;

        // Act
        h.Key(Sdl.K_DOWN);

        // Assert
        await Assert.That(opened).IsEqualTo("first");
        await Assert.That(h.Selected).IsEqualTo("second");
    }

    [Test]
    public async Task UpFromTheFirstRowWrapsToTheLast()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "first");
        h.Post(2, "second", window: Other);
        h.Open();

        // Act
        h.Key('k');

        // Assert
        await Assert.That(h.Selected).IsEqualTo("second");
    }

    [Test]
    public async Task WListsOnlyThisWindowAndWAgainListsAll()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "mine");
        h.Post(2, "theirs", window: Other);
        h.Open();

        // Act
        h.Key('w');
        var narrowed = h.Panel.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Who).ToList();
        var range = h.Panel.Range;
        h.Key('w');

        // Assert
        await Assert.That(narrowed).IsEquivalentTo(["mine"]);
        await Assert.That(range).IsEqualTo(NotificationRange.Window);
        await Assert.That(h.Panel.Range).IsEqualTo(NotificationRange.All);
    }

    [Test]
    public async Task ClosingThisWindowMarksOnlyItsRowsRead()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "mine");
        h.Post(2, "theirs", window: Other);
        h.Open();
        h.Key('w');

        // Act
        h.Key(Sdl.K_ESCAPE);

        // Assert
        await Assert.That(h.Center.Items.Single(i => i.Who == "mine").Read).IsTrue();
        await Assert.That(h.Center.Items.Single(i => i.Who == "theirs").Read).IsFalse();
    }

    [Test]
    public async Task ClearInThisWindowKeepsOtherWindows()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "mine");
        h.Post(2, "theirs", window: Other);
        h.Open();
        h.Key('w');

        // Act
        h.Key('d', Sdl.KMOD_SHIFT);

        // Assert
        await Assert.That(h.Center.Items.Select(i => i.Who)).IsEquivalentTo(["theirs"]);
    }

    [Test]
    public async Task LeftFoldsTheSelectedRowsWindowAndRightOpensIt()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "mine");
        h.Post(2, "a", window: Other);
        h.Post(3, "b", window: Other);
        h.Open();
        h.Key(Sdl.K_DOWN); // "a", the first row of window 4

        // Act
        h.Key(Sdl.K_LEFT);
        var folded = h.Panel.Selected;
        int rowsFolded = h.Panel.Lines.Count(l => l.Item is not null);
        h.Key(Sdl.K_RIGHT);

        // Assert
        await Assert.That(folded!.Folded).IsTrue();
        await Assert.That(folded.Hidden).IsEqualTo(2);
        await Assert.That(rowsFolded).IsEqualTo(1);
        await Assert.That(h.Panel.Lines.Count(l => l.Item is not null)).IsEqualTo(3);
        await Assert.That(h.Selected).IsEqualTo("a");
    }

    [Test]
    public async Task EnterOnAFoldedWindowOpensItInsteadOfJumping()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a", window: Other);
        h.Open();
        h.Key('h');

        // Act
        h.Key(Sdl.K_RETURN);

        // Assert
        await Assert.That(h.Panel.IsOpen).IsTrue();
        await Assert.That(h.Jumped).IsEmpty();
        await Assert.That(h.Selected).IsEqualTo("a");
    }

    [Test]
    public async Task FoldingDoesNothingForNeedsYou()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "asks", waiting: true);
        h.Open();

        // Act
        h.Key(Sdl.K_LEFT);

        // Assert
        await Assert.That(h.Panel.Lines.Any(l => l.Folded)).IsFalse();
        await Assert.That(h.Selected).IsEqualTo("asks");
    }

    [Test]
    public async Task VSwitchesTheViewAndTellsTheWindow()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a");
        h.Open();

        // Act
        h.Key('v');
        var first = h.Panel.View;
        h.Key('v');

        // Assert
        await Assert.That(first).IsEqualTo(NotificationView.Detail);
        await Assert.That(h.Panel.View).IsEqualTo(NotificationView.Grouped);
        await Assert.That(h.Switched).IsEquivalentTo([NotificationView.Detail, NotificationView.Grouped], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheDetailViewAsksForTheSelectedPanesMapAndOnlyAgainLater()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a");
        h.Places.Maps[1] = new PaneMap(Here, ["Tab 1"], 0, [new MapPane(1, 0, 0, 1, 1, "pane 1 · Claude")]);
        h.Open(NotificationView.Detail);
        int opened = h.Places.MapCalls;

        // Act
        bool soon = h.Panel.Tick(100_100);
        int afterSoon = h.Places.MapCalls;
        bool later = h.Panel.Tick(101_500);

        // Assert
        await Assert.That(opened).IsEqualTo(1);
        await Assert.That(soon).IsFalse();
        await Assert.That(afterSoon).IsEqualTo(1);
        await Assert.That(later).IsTrue();
        await Assert.That(h.Places.MapCalls).IsEqualTo(2);
    }

    [Test]
    public async Task TheDetailViewWakesForThePanesLines()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a");
        h.Open(NotificationView.Detail);

        // Act
        int ms = h.Panel.WakeMs(100_000);

        // Assert
        await Assert.That(ms).IsGreaterThan(0).And.IsLessThanOrEqualTo(1000);
    }

    [Test]
    public async Task InTheDetailViewMovingTheSelectionShowsThatOne()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a");
        h.Post(2, "b");
        h.Open(NotificationView.Detail);
        int before = h.Places.MapCalls;

        // Act
        h.Key('j');

        // Assert
        await Assert.That(h.Places.MapCalls).IsEqualTo(before + 1);
        await Assert.That(h.Selected).IsEqualTo("b");
    }

    [Test]
    public async Task DismissingTheLastRowLeavesNothingSelected()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a");
        h.Open();

        // Act
        h.Key(Sdl.K_DELETE);
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_LEFT);

        // Assert
        await Assert.That(h.Panel.Selected).IsNull();
        await Assert.That(h.Center.Items).IsEmpty();
    }

    [Test]
    public async Task ANewNotificationKeepsAFoldedWindowSelected()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a", window: Other);
        h.Open();
        h.Key(Sdl.K_LEFT);

        // Act
        h.Post(2, "b");
        h.Panel.Tick(100_001);

        // Assert
        await Assert.That(h.Panel.Selected!.Folded).IsTrue();
        await Assert.That(h.Panel.Selected!.WindowId).IsEqualTo(Other);
    }

    [Test]
    public async Task WithoutPlacesEveryRowCountsAsClosed()
    {
        // Arrange
        var h = new Harness();
        h.Post(1, "a");
        h.Panel.Places = null;

        // Act
        h.Open();

        // Assert
        await Assert.That(h.Panel.Selected!.Closed).IsTrue();
    }

    [Test]
    [Arguments("", "grouped", "Grouped")]
    [Arguments("", "detail", "Detail")]
    [Arguments("Grouped", "detail", "Grouped")]
    [Arguments("Detail", "grouped", "Detail")]
    public async Task ThePanelOpensInTheLastSwitchedViewElseTheSetting(string switched, string setting, string expected)
    {
        // Arrange
        var c = new NotificationCenter(new FakeDesktop()) { PanelView = switched.Length == 0 ? null : Enum.Parse<NotificationView>(switched) };
        var settings = new Settings { NotificationsView = setting };

        // Act
        var view = WindowNotifications.PanelView(c, settings);

        // Assert
        await Assert.That(view.ToString()).IsEqualTo(expected);
    }
}

/// <summary>The detail view's pieces that don't draw: wrapping the body, and which pane its map marks.</summary>
public class NotificationsPanelDetailTests
{
    private static float Measure(string s) => s.Length; // one unit per character

    [Test]
    public async Task ShortTextIsOneRow()
    {
        // Arrange / Act
        var rows = NotificationsPanelDetail.Wrap("all good", Measure, 20, 3);

        // Assert
        await Assert.That(rows).IsEquivalentTo(["all good"]);
    }

    [Test]
    public async Task LongTextWrapsAtWords()
    {
        // Arrange / Act
        var rows = NotificationsPanelDetail.Wrap("one two three four", Measure, 9, 3);

        // Assert
        await Assert.That(rows).IsEquivalentTo(["one two", "three", "four"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TooMuchTextEndsInAnEllipsis()
    {
        // Arrange / Act
        var rows = NotificationsPanelDetail.Wrap("aa bb cc dd ee ff", Measure, 5, 2);

        // Assert
        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[1]).EndsWith("…");
        await Assert.That(rows[1].Length).IsLessThanOrEqualTo(5);
    }

    [Test]
    public async Task AWordLongerThanARowIsCut()
    {
        // Arrange / Act
        var rows = NotificationsPanelDetail.Wrap("abcdefghij", Measure, 4, 3);

        // Assert
        await Assert.That(rows).IsEquivalentTo(["abc…"]);
    }

    [Test]
    public async Task EmptyTextHasNoRows()
    {
        // Arrange / Act
        var rows = NotificationsPanelDetail.Wrap("   ", Measure, 4, 3);

        // Assert
        await Assert.That(rows).IsEmpty();
    }

    [Test]
    public async Task TheMapMarksThePaneItself()
    {
        // Arrange
        var map = new PaneMap(1, ["Tab 1"], 0, [new MapPane(1, 0, 0, 0.5f, 1, "pane 1"), new MapPane(2, 0.5f, 0, 0.5f, 1, "pane 2")]);
        var it = new NotificationItem { PaneId = 2, LeadPaneId = 1 };

        // Act
        var marked = NotificationsPanelMap.Marked(map, it);

        // Assert
        await Assert.That(marked).IsEqualTo((2, "here"));
    }

    [Test]
    public async Task AParkedTeammateMarksItsLeadsPane()
    {
        // Arrange: pane 3 is a pill (not in the layout); its lead is pane 1.
        var map = new PaneMap(1, ["Tab 1"], 0, [new MapPane(1, 0, 0, 1, 1, "pane 1")]);
        var it = new NotificationItem { PaneId = 3, LeadPaneId = 1, Subagent = true };

        // Act
        var marked = NotificationsPanelMap.Marked(map, it);

        // Assert
        await Assert.That(marked).IsEqualTo((1, "its pill is here"));
    }

    [Test]
    public async Task APaneMissingFromTheMapWithoutALeadMarksNothing()
    {
        // Arrange
        var map = new PaneMap(1, ["Tab 1"], 0, [new MapPane(1, 0, 0, 1, 1, "pane 1")]);
        var it = new NotificationItem { PaneId = 3 };

        // Act
        var marked = NotificationsPanelMap.Marked(map, it);

        // Assert
        await Assert.That(marked.PaneId).IsEqualTo(0);
    }

    [Test]
    public async Task SyncAsksForTheMapOnSelectionAndOnceASecond()
    {
        // Arrange
        var places = new FakeNotificationPlaces();
        var detail = new NotificationsPanelDetail();
        var it = new NotificationItem { PaneId = 1 };

        // Act
        bool first = detail.Sync(places, it, 0);
        bool again = detail.Sync(places, it, 10);
        bool later = detail.Sync(places, it, 1000);
        bool none = detail.Sync(places, null, 1020);

        // Assert: the same item within the second isn't asked again; nothing selected → no refresh pending.
        await Assert.That((first, again, later, none)).IsEqualTo((true, false, true, true));
        await Assert.That(places.MapCalls).IsEqualTo(2);
        await Assert.That(detail.RefreshAt).IsEqualTo(long.MaxValue);
    }

    [Test]
    public async Task AReadableMapTakesTheWholeArea()
    {
        // Arrange
        var area = new ErikTerm.Ui.RectF(0, 0, 600, 300);

        // Act
        var plan = NotificationsPanelMap.PlanFor(area, readable: true, alone: false, gap: 10);

        // Assert
        await Assert.That(plan.Zoomed).IsFalse();
        await Assert.That(plan.Layout).IsEqualTo(area);
    }

    [Test]
    public async Task AnUnreadablePaneIsZoomedBesideTheLayout()
    {
        // Arrange
        var area = new ErikTerm.Ui.RectF(0, 0, 600, 300);

        // Act
        var plan = NotificationsPanelMap.PlanFor(area, readable: false, alone: false, gap: 10);

        // Assert: the layout keeps about a third on the left, the zoomed pane the rest.
        await Assert.That(plan.Zoomed).IsTrue();
        await Assert.That(plan.Layout.W).IsEqualTo(216f);
        await Assert.That(plan.Zoom.X).IsEqualTo(226f);
        await Assert.That(plan.Zoom.Right).IsEqualTo(600f);
    }

    [Test]
    public async Task ATabsOnlyPaneIsZoomedAlone()
    {
        // Arrange
        var area = new ErikTerm.Ui.RectF(0, 0, 600, 300);

        // Act
        var plan = NotificationsPanelMap.PlanFor(area, readable: false, alone: true, gap: 10);

        // Assert: no layout, the pane takes the whole map.
        await Assert.That(plan.Layout.W).IsEqualTo(0f);
        await Assert.That(plan.Zoom).IsEqualTo(area);
    }
}

/// <summary>A pane's screen copied for the detail view's map (Notifications/PaneShot.cs).</summary>
public class PaneShotTests
{
    private static ErikTerm.Core.Terminal Term(string text, int cols = 20, int rows = 4)
    {
        var t = new ErikTerm.Core.Terminal(cols, rows);
        t.Feed(System.Text.Encoding.UTF8.GetBytes(text));
        return t;
    }

    [Test]
    public async Task ItKeepsThePrintedCharactersWhereTheyAre()
    {
        // Arrange
        var t = Term("ab\r\n c");

        // Act
        var shot = PaneShot.Take(t);

        // Assert
        await Assert.That(shot.Glyphs.Select(g => (g.Row, g.Col, (char)g.Rune))).IsEquivalentTo([(0, 0, 'a'), (0, 1, 'b'), (1, 1, 'c')]);
        await Assert.That((shot.Cols, shot.Rows, shot.UsedRows)).IsEqualTo((20, 4, 2));
    }

    [Test]
    public async Task ColorsAreResolvedThroughThePalette()
    {
        // Arrange: red text (palette 1), then bold.
        var t = Term("\e[31mr\e[1mb");

        // Act
        var shot = PaneShot.Take(t);

        // Assert
        await Assert.That(shot.Glyphs[0].Rgb).IsEqualTo(t.Palette.ResolveForeground(ErikTerm.Core.TermColor.Indexed(1), bold: false));
        await Assert.That(shot.Glyphs[1].Bold).IsTrue();
    }

    [Test]
    public async Task ABackgroundRunIsOneFill()
    {
        // Arrange: three cells on a blue background, then the default again.
        var t = Term("x\e[44m   \e[0my");

        // Act
        var shot = PaneShot.Take(t);

        // Assert
        await Assert.That(shot.Fills.Count).IsEqualTo(1);
        await Assert.That((shot.Fills[0].Row, shot.Fills[0].Col, shot.Fills[0].Length)).IsEqualTo((0, 1, 3));
        await Assert.That(shot.Fills[0].Rgb).IsEqualTo(t.Palette.ResolveBackground(ErikTerm.Core.TermColor.Indexed(4)));
    }

    [Test]
    public async Task ABackgroundToTheEndOfTheRowIsFilledToTheEdge()
    {
        // Arrange: a background that runs to the last cell
        var t = Term("\e[3;1H\e[41m" + new string(' ', 20), cols: 20);

        // Act
        var shot = PaneShot.Take(t);

        // Assert: the run closes at the row's end, and its row counts as used.
        await Assert.That((shot.Fills[^1].Row, shot.Fills[^1].Col, shot.Fills[^1].Length)).IsEqualTo((2, 0, 20));
        await Assert.That(shot.UsedRows).IsEqualTo(3);
    }

    [Test]
    public async Task InverseSwapsTheColorsAndDimFadesTheText()
    {
        // Arrange
        var t = Term("\e[7mi\e[0m\e[2md");
        var pal = t.Palette;

        // Act
        var shot = PaneShot.Take(t);

        // Assert: the inverse cell's text is the background, on a fill of the text color; dim is halfway.
        await Assert.That(shot.Glyphs[0].Rgb).IsEqualTo(pal.Background);
        await Assert.That(shot.Fills[0].Rgb).IsEqualTo(pal.Foreground);
        await Assert.That(shot.Glyphs[1].Rgb).IsEqualTo(ErikTerm.App.Rendering.Colors.Mix(pal.Foreground, pal.Background, 0.5f));
    }

    [Test]
    public async Task AWideCharacterIsOneGlyph()
    {
        // Arrange
        var t = Term("世x");

        // Act
        var shot = PaneShot.Take(t);

        // Assert: the trail cell has no glyph of its own.
        await Assert.That(shot.Glyphs.Select(g => g.Col)).IsEquivalentTo([0, 2]);
    }

    [Test]
    public async Task AnEmptyScreenHasNothing()
    {
        // Arrange / Act
        var shot = PaneShot.Take(Term(""));

        // Assert
        await Assert.That((shot.Glyphs.Count, shot.Fills.Count, shot.UsedRows)).IsEqualTo((0, 0, 0));
    }
}

/// <summary>notifications_view: which view the Notifications panel opens in.</summary>
public class NotificationsViewSettingTests
{
    [Test]
    public async Task ItDefaultsToGrouped()
    {
        // Act
        var r = SettingsLoader.Parse("");

        // Assert
        await Assert.That(r.Settings.NotificationsView).IsEqualTo("grouped");
    }

    [Test]
    public async Task DetailParses()
    {
        // Act
        var r = SettingsLoader.Parse("notifications_view = \"detail\"");

        // Assert
        await Assert.That(r.Settings.NotificationsView).IsEqualTo("detail");
        await Assert.That(r.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task AnUnknownViewIsReportedAndKeepsTheDefault()
    {
        // Act
        var r = SettingsLoader.Parse("notifications_view = \"compact\"");

        // Assert
        await Assert.That(r.Diagnostics).Contains(d => d.Contains("expected \"grouped\" or \"detail\"", StringComparison.Ordinal));
        await Assert.That(r.Settings.NotificationsView).IsEqualTo("grouped");
    }

    [Test]
    public async Task ItIsOnTheSettingsPage()
    {
        // Act
        var entry = SettingsCatalog.All.SingleOrDefault(e => e.Key == "notifications_view");

        // Assert
        await Assert.That(SettingsLoader.KnownKeys).Contains("notifications_view");
        await Assert.That(entry).IsNotNull();
    }
}
