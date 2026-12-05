using ErikTerm.App.Notifications;

namespace ErikTerm.Tests;

/// <summary>
/// The Notifications panel's grouping (Notifications/NotificationGroups.cs): "Needs you", this window, other windows,
/// a pane with its team under it, closed panes and windows, the All / This window / This tab ranges, and folding.
/// </summary>
public class NotificationGroupsTests
{
    private const uint Here = 6, Other = 4, Gone = 9;
    private const long Now = 1_000_000;

    private long _id;

    private NotificationItem Item(int pane, string who, uint window = Here, long at = Now, bool read = false, bool subagent = false,
        int lead = 0, bool waiting = false, bool agent = true, int tab = 1, int paneNumber = 1, string place = "~/src") => new()
    {
        Id = ++_id, PaneId = pane, WindowId = window, At = at, Read = read,
        Source = agent ? NotificationSource.Agent : NotificationSource.Program,
        Priority = waiting ? NotificationPriority.Waiting : NotificationPriority.Normal,
        App = agent ? "Claude" : "make", Title = $"{who} finished", Body = "the body",
        Who = who, Status = agent ? "finished" : "", Subagent = subagent, LeadPaneId = lead, TabNumber = tab, PaneNumber = paneNumber, Place = place,
    };

    private static NotificationGroups Groups(FakeNotificationPlaces places, NotificationRange range = NotificationRange.All) =>
        new(places) { Viewer = Here, Range = range };

    /// <summary>The lines as text: "# section", "## window", "> group", "- item", "  └ teammate".</summary>
    private static List<string> Describe(NotificationGroups g) => [.. g.Lines.Select(Describe)];

    private static string Describe(NotificationLine l) => l.Kind switch
    {
        NotificationLineKind.Section => $"# {l.Text}" + (l.Detail.Length > 0 ? $" ({l.Detail})" : "") + (l.Folded ? $" [folded {l.Hidden}]" : ""),
        NotificationLineKind.Window => $"## {l.Text} ({l.Detail})" + (l.Folded ? $" [folded {l.Hidden}]" : ""),
        NotificationLineKind.Group => $"> {l.Text} › {l.Detail}" + (l.Closed ? " [closed]" : ""),
        NotificationLineKind.Lead => $"- ({l.Text}: {l.Detail})",
        _ => (l.Sub ? "  └ " : "- ") + l.Item!.Sender + (l.Closed ? " [closed]" : "") + (l.Location.Length > 0 ? $" @ {l.Location}" : ""),
    };

    [Test]
    public async Task AWaitingItemIsListedUnderNeedsYouWithItsPlaceAndNotAgainBelow()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1).Pane(2, Here, 2, 1);
        var g = Groups(places);

        // Act
        g.Build([Item(1, "Claude"), Item(2, "Codex", waiting: true)], Now);

        // Assert
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# Needs you", "- Codex @ this window › Tab 2 › pane 1",
            "# This window (Window 6)", "> Tab 1 › pane 1 · ~/src", "- Claude",
        }, CollectionOrdering.Matching);
        await Assert.That(g.Lines[1].Attention).IsTrue();
    }

    [Test]
    public async Task AnsweredWaitingItemsStayInTheirGroup()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var answered = Item(1, "Claude", waiting: true);
        answered.Resolved = true;
        var g = Groups(places);

        // Act
        g.Build([answered], Now);

        // Assert
        await Assert.That(Describe(g)).IsEquivalentTo(new[] { "# This window (Window 6)", "> Tab 1 › pane 1 · ~/src", "- Claude" },
            CollectionOrdering.Matching);
        await Assert.That(g.Waiting).IsEqualTo(0);
    }

    [Test]
    public async Task NeedsYouNamesAnotherWindowAndAClosedPane()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Other, 1, 2).Pane(2, Other, 3, 0);
        var g = Groups(places);

        // Act
        g.Build([Item(1, "a", waiting: true, at: Now - 1), Item(2, "b", waiting: true, at: Now - 2), Item(3, "c", waiting: true, at: Now - 3)], Now);

        // Assert: newest first; a pane number 0 is left out.
        await Assert.That(g.Lines.Where(l => l.Item is not null).Select(l => l.Location))
            .IsEquivalentTo(new[] { "Window 4 › Tab 1 › pane 2", "Window 4 › Tab 3", "pane closed" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThisWindowComesFirstThenOpenWindowsByIdThenClosedOnes()
    {
        // Arrange: window 4 open with a workspace note, window 9 gone, window 2 open.
        var places = new FakeNotificationPlaces().Pane(1, Other, 1, 1).Pane(2, Here, 1, 1).Pane(3, 2, 1, 1);
        places.Notes[Other] = "Workspace 3";
        var g = Groups(places);

        // Act
        g.Build([Item(1, "four"), Item(4, "gone", window: Gone), Item(2, "here"), Item(3, "two")], Now);

        // Assert
        await Assert.That(Describe(g).Where(s => s.StartsWith('#'))).IsEquivalentTo(new[]
        {
            "# This window (Window 6)", "# Other windows", "## Window 2 ()", "## Window 4 (Workspace 3)", "## Window 9 (closed)",
        }, CollectionOrdering.Matching);
        await Assert.That(g.Lines.Single(l => l.Text == "Window 9").Closed).IsTrue();
    }

    [Test]
    public async Task TeammatesGoUnderTheirLeadsPane()
    {
        // Arrange: lead pane 1; teammates 2 and 3 (parked, in the same tab) work for it.
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1).Pane(2, Here, 1, 2, lead: 1).Pane(3, Here, 1, 3, lead: 1);
        var g = Groups(places);

        // Act
        g.Build([Item(2, "profiles", subagent: true, lead: 1, at: Now - 5), Item(1, "Claude", at: Now - 10), Item(3, "coverage", subagent: true, lead: 1)], Now);

        // Assert: the lead first, then its teammates newest first; one pane header (the lead's).
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# This window (Window 6)", "> Tab 1 › pane 1 · ~/src", "- Claude", "  └ coverage", "  └ profiles",
        }, CollectionOrdering.Matching);
        await Assert.That(g.Lines.Single(l => l.Item?.Who == "Claude").Teammates).IsEqualTo(2);
    }

    [Test]
    public async Task ALeadWithoutNewsGetsALineAboveItsTeammates()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1).Pane(2, Here, 1, 2, lead: 1);
        var g = Groups(places);

        // Act
        g.Build([Item(2, "profiles", subagent: true, lead: 1)], Now);

        // Assert
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# This window (Window 6)", "> Tab 1 › pane 1 · ~/src", "- (Claude: no news of its own)", "  └ profiles",
        }, CollectionOrdering.Matching);
        await Assert.That(g.Lines[2].Selectable).IsFalse();
        await Assert.That(g.Lines[2].Teammates).IsEqualTo(1);
    }

    [Test]
    public async Task AClosedTeammateStaysUnderItsLiveLead()
    {
        // Arrange: teammate pane 2 has closed; it was posted with lead 1, which is still open.
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var g = Groups(places);

        // Act
        g.Build([Item(1, "Claude"), Item(2, "profiles", subagent: true, lead: 1, window: Here)], Now);

        // Assert
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# This window (Window 6)", "> Tab 1 › pane 1 · ~/src", "- Claude", "  └ profiles [closed]",
        }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task AClosedWindowKeepsItsTeamTogetherWhereItWas()
    {
        // Arrange: window 9 closed with its lead (pane 5, tab 2, pane 1) and two teammates.
        var places = new FakeNotificationPlaces();
        var g = Groups(places);

        // Act
        g.Build([
            Item(6, "perf-size", window: Gone, subagent: true, lead: 5, tab: 2, paneNumber: 2),
            Item(5, "Claude", window: Gone, tab: 2, paneNumber: 1, place: "~/bikefit", at: Now - 50),
            Item(7, "rail-scan", window: Gone, subagent: true, lead: 5, tab: 2, paneNumber: 3, at: Now - 10),
        ], Now);

        // Assert
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# Other windows", "## Window 9 (closed)", "> Tab 2 › pane 1 · ~/bikefit [closed]",
            "- Claude [closed]", "  └ perf-size [closed]", "  └ rail-scan [closed]",
        }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ClosedTeammatesWhoseLeadHadNoNewsAreNamedByTheirOwnTab()
    {
        // Arrange
        var places = new FakeNotificationPlaces();
        var g = Groups(places);

        // Act
        g.Build([Item(6, "perf-size", window: Gone, subagent: true, lead: 5, tab: 3, paneNumber: 2, place: "~/x")], Now);

        // Assert: no pane number for the lead (unknown), the lead line names the agent.
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# Other windows", "## Window 9 (closed)", "> Tab 3 › ~/x [closed]", "- (Claude: no news of its own)", "  └ perf-size [closed]",
        }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ALiveTeammateWhoseLeadIsGoneIsAGroupOfItsOwn()
    {
        // Arrange: the lead (pane 1) has closed; the live teammate no longer has a lead (LeadOf = 0).
        var places = new FakeNotificationPlaces().Pane(2, Here, 1, 2);
        var g = Groups(places);

        // Act
        g.Build([Item(2, "profiles", subagent: true, lead: 1)], Now);

        // Assert: not indented, still a subagent.
        await Assert.That(Describe(g)).IsEquivalentTo(new[] { "# This window (Window 6)", "> Tab 1 › pane 2 · ~/src", "- profiles" },
            CollectionOrdering.Matching);
        await Assert.That(NotificationGroups.Tag(g.Lines[2].Item!)).IsEqualTo("subagent");
    }

    [Test]
    public async Task ATeammateWhoseLeadVanishedJustNowIsPlacedByItsOwnPane()
    {
        // Arrange: the teammate still names lead 1, but no window has pane 1 any more.
        var places = new FakeNotificationPlaces().Pane(2, Other, 2, 1, lead: 1);
        var g = Groups(places);

        // Act
        g.Build([Item(2, "profiles", subagent: true, lead: 1, window: Here)], Now);

        // Assert: in the window its pane is in now, not the one it was posted from.
        await Assert.That(Describe(g)).IsEquivalentTo(new[] { "# Other windows", "## Window 4 ()", "> Tab 2 › pane 1 · ~/src", "- profiles" },
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task LiveGroupsGoByTabAndPaneClosedOnesAfterThemNewestFirst()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 2, 1).Pane(2, Here, 1, 2).Pane(3, Here, 1, 1);
        var g = Groups(places);

        // Act
        g.Build([
            Item(1, "t2p1", at: Now), Item(2, "t1p2", at: Now - 1), Item(3, "t1p1", at: Now - 2),
            Item(8, "old-closed", at: Now - 100), Item(9, "new-closed", at: Now - 50),
        ], Now);

        // Assert
        await Assert.That(g.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Who))
            .IsEquivalentTo(new[] { "t1p1", "t1p2", "t2p1", "new-closed", "old-closed" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task InAGroupUnreadComesFirstThenNewest()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var g = Groups(places);

        // Act
        g.Build([Item(1, "read-new", read: true, at: Now), Item(1, "unread-old", at: Now - 9), Item(1, "unread-new", at: Now - 1)], Now);

        // Assert
        await Assert.That(g.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Who))
            .IsEquivalentTo(new[] { "unread-new", "unread-old", "read-new" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThisWindowListsOnlyTheViewersWindow()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1).Pane(2, Other, 1, 1);
        var g = Groups(places, NotificationRange.Window);

        // Act
        g.Build([Item(1, "mine"), Item(2, "theirs"), Item(3, "closed here", window: Here), Item(4, "closed there", window: Other)], Now);

        // Assert
        await Assert.That(g.Items.Select(i => i.Who)).IsEquivalentTo(new[] { "mine", "closed here" });
        await Assert.That(g.Listed).IsEqualTo(2);
    }

    [Test]
    public async Task ThisTabListsTheOpenTabsPanesAndTeammatesOfItsLeads()
    {
        // Arrange: the open tab is window 6's tab 1 (id 601); pane 3 is a teammate elsewhere whose lead is here.
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1).Pane(2, Here, 2, 1).Pane(3, Here, 2, 2, lead: 1);
        var g = Groups(places, NotificationRange.Tab);
        g.TabScope = new NotificationScope(places, 601);

        // Act
        g.Build([Item(1, "lead"), Item(2, "other tab"), Item(3, "mate", subagent: true, lead: 1)], Now);

        // Assert
        await Assert.That(g.Items.Select(i => i.Who)).IsEquivalentTo(new[] { "lead", "mate" });
    }

    [Test]
    public async Task ThisTabWithoutAnOpenTabListsNothing()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var g = Groups(places, NotificationRange.Tab);

        // Act
        g.Build([Item(1, "a")], Now);

        // Assert
        await Assert.That(g.Lines).IsEmpty();
        await Assert.That(g.Listed).IsEqualTo(0);
    }

    [Test]
    public async Task AFoldedWindowKeepsOnlyItsHeaderWithACount()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1).Pane(2, Other, 1, 1).Pane(3, Other, 1, 2);
        var g = Groups(places);
        g.Folded.Add(Other);
        g.Folded.Add(Here);

        // Act
        g.Build([Item(1, "a"), Item(2, "b"), Item(3, "c")], Now);

        // Assert
        await Assert.That(Describe(g)).IsEquivalentTo(new[]
        {
            "# This window (Window 6) [folded 1]", "# Other windows", "## Window 4 () [folded 2]",
        }, CollectionOrdering.Matching);
        await Assert.That(g.Lines.Count(l => l.Selectable)).IsEqualTo(2);
        await Assert.That(g.Listed).IsEqualTo(3);
    }

    [Test]
    public async Task ItCountsWhatItListsWaitingAndUnread()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var g = Groups(places);

        // Act
        g.Build([Item(1, "a", waiting: true), Item(1, "b", read: true), Item(1, "c")], Now);

        // Assert
        await Assert.That(g.Listed).IsEqualTo(3);
        await Assert.That(g.Waiting).IsEqualTo(1);
        await Assert.That(g.Unread).IsEqualTo(2);
    }

    [Test]
    public async Task ItSaysWhenTheNextAgeChangesAndWritesTheAges()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var g = Groups(places);

        // Act
        long next = g.Build([Item(1, "a", at: Now - 90_000)], Now);

        // Assert
        await Assert.That(next).IsGreaterThan(0).And.IsLessThanOrEqualTo(60_000);
        await Assert.That(g.Lines.Single(l => l.Item is not null).Age).IsEqualTo(NotificationText.Age(90_000));
    }

    [Test]
    public async Task ABuildStartsFromScratch()
    {
        // Arrange
        var places = new FakeNotificationPlaces().Pane(1, Here, 1, 1);
        var g = Groups(places);
        g.Build([Item(1, "a"), Item(1, "b")], Now);

        // Act
        g.Build([], Now);

        // Assert
        await Assert.That(g.Lines).IsEmpty();
        await Assert.That(g.Items).IsEmpty();
    }

    [Test]
    public async Task AWindowWithoutAnIdIsNamedPlainly()
    {
        // Arrange: posted before the window had an id (tests, early startup); it isn't the viewer's.
        var g = new NotificationGroups(new FakeNotificationPlaces()) { Viewer = Here };

        // Act
        g.Build([Item(1, "a", window: 0)], Now);

        // Assert
        await Assert.That(Describe(g)[1]).IsEqualTo("## A window (closed)");
    }

    [Test]
    [Arguments(true, false, "agent")]
    [Arguments(true, true, "subagent")]
    [Arguments(false, false, "")]
    public async Task TagsSayAgentOrSubagent(bool agent, bool subagent, string tag)
    {
        // Arrange
        var it = new NotificationItem { Source = agent ? NotificationSource.Agent : NotificationSource.Program, Subagent = subagent };

        // Act
        string actual = NotificationGroups.Tag(it);

        // Assert
        await Assert.That(actual).IsEqualTo(tag);
    }
}

/// <summary>Who a notification is from and what happened, as the panel shows it (Notifications/NotificationModel.cs).</summary>
public class NotificationSenderTests
{
    [Test]
    [Arguments("profiles", "Claude", "profiles")]
    [Arguments("", "make", "make")]
    [Arguments("", "", "erikterm")]
    public async Task TheSenderIsWhoElseTheAppElseErikterm(string who, string app, string expected)
    {
        // Arrange
        var it = new NotificationItem { Who = who, App = app };

        // Act
        string sender = it.Sender;

        // Assert
        await Assert.That(sender).IsEqualTo(expected);
    }

    [Test]
    [Arguments("finished", "Claude finished", "finished")]
    [Arguments("", "Tests failed", "Tests failed")]
    public async Task WhatIsTheStatusElseTheTitle(string status, string title, string expected)
    {
        // Arrange
        var it = new NotificationItem { Status = status, Title = title };

        // Act
        string what = it.What;

        // Assert
        await Assert.That(what).IsEqualTo(expected);
    }

    [Test]
    public async Task TheCenterKeepsTheSenderCleaned()
    {
        // Arrange
        var c = new NotificationCenter(new FakeDesktop());
        var sender = new NotificationSender("prof\u001biles", "fin\nished", Subagent: true, LeadPaneId: 7, TabNumber: 2, PaneNumber: 3);

        // Act
        c.Post(new NotificationRequest(4, NotificationSource.Agent, NotificationPriority.Normal, "Claude", "Claude (profiles) finished", "", Sender: sender),
            new NotificationContext(false, true, 1000));

        // Assert
        var it = c.Items.Single();
        await Assert.That(it.Who).IsEqualTo(NotificationText.Clean("prof\u001biles", NotificationText.MaxApp));
        await Assert.That(it.Status).DoesNotContain("\n");
        await Assert.That(it.Subagent).IsTrue();
        await Assert.That((it.LeadPaneId, it.TabNumber, it.PaneNumber)).IsEqualTo((7, 2, 3));
        await Assert.That(it.IsAgent).IsTrue();
    }
}

/// <summary>A line's texts, built once for drawing (Notifications/NotificationGroups.cs).</summary>
public class NotificationLineTests
{
    [Test]
    public async Task TheSummaryIsWhatHappenedThenTheBody()
    {
        // Arrange
        var line = new NotificationLine { Item = new NotificationItem { Status = "finished", Body = "Reading the docs" } };

        // Act / Assert
        await Assert.That(line.Summary).IsEqualTo("finished · Reading the docs");
    }

    [Test]
    public async Task WithoutABodyTheSummaryIsWhatHappened()
    {
        // Arrange
        var line = new NotificationLine { Item = new NotificationItem { Title = "Tests failed" } };

        // Act / Assert
        await Assert.That(line.Summary).IsEqualTo("Tests failed");
    }

    [Test]
    public async Task AHeaderHasNoSummaryOrCount()
    {
        // Arrange
        var line = new NotificationLine { Kind = NotificationLineKind.Window, Hidden = 4 };

        // Act / Assert
        await Assert.That(line.Summary).IsEqualTo("");
        await Assert.That(line.CountText).IsEqualTo("");
        await Assert.That(line.FoldedText).IsEqualTo("4 folded");
    }

    [Test]
    public async Task ARepeatShowsItsCount()
    {
        // Arrange
        var line = new NotificationLine { Item = new NotificationItem { Count = 3 } };

        // Act / Assert
        await Assert.That(line.CountText).IsEqualTo("×3");
    }
}
