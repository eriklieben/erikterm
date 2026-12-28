using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Teammates;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>Minimized command panes (Teammates/RunPills.cs): when they hide and open, whose strip they are in, and what the user's choice does.</summary>
public partial class WindowTeammatesTests
{
    private static readonly RectI Bounds = new(0, 0, 800, 600);

    private FakePane AddRun(int id, FakePane caller, bool parked = false, bool pinned = false, LayoutTree<FakePane>? layout = null)
    {
        var pane = new FakePane(id) { Run = new RunPane { Caller = caller.Id, Argv = ["pnpm", "test"], Pinned = pinned } };
        pane.Run.Pill.Parked = parked;
        (layout ?? _window.Layout).Split(caller, pane, SplitAxis.Horizontal);
        _sut.Sync(layout ?? _window.Layout);
        return pane;
    }

    [Test]
    [Arguments(TmuxAgentPanes.Pills)]
    [Arguments(TmuxAgentPanes.Split)]
    public async Task A_minimized_run_has_a_pill_below_its_caller_whatever_tmux_agent_panes_says(TmuxAgentPanes mode)
    {
        // Arrange
        _window.Settings = new Settings { TmuxAgentPanes = mode };

        // Act
        var run = AddRun(5, _lead, parked: true);

        // Assert
        await Assert.That(run.LayoutHidden).IsTrue();
        await Assert.That(_lead.StripPanes).IsEquivalentTo([run]);
        await Assert.That(_lead.Teammates).IsEmpty();
        await Assert.That(_sut.StripHeightFor(_lead, Bounds)).IsGreaterThan(0);
    }

    [Test]
    public async Task One_on_screen_needs_no_strip()
    {
        // Act
        var run = AddRun(5, _lead);

        // Assert
        await Assert.That(_sut.StripHeightFor(_lead, Bounds)).IsEqualTo(0);
        await Assert.That(run.Run!.Pill.LeadId).IsEqualTo(_lead.Id); // so it has the minimize button
    }

    [Test]
    public async Task Teammates_and_runs_share_the_strip_teammates_first()
    {
        // Arrange
        var run = AddRun(5, _lead, parked: true);

        // Act
        var mate = ParkedTeammate();

        // Assert
        await Assert.That(_lead.StripPanes).IsEquivalentTo([mate, run], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(_lead.Teammates).IsEquivalentTo([mate]);
    }

    [Test]
    public async Task Minimizing_gives_the_focus_to_the_caller_and_the_choice_holds_until_one_is_opened()
    {
        // Arrange
        var run = AddRun(5, _lead);
        _window.Focused = run;

        // Act
        bool done = _sut.Runs.Minimize(run);
        bool nextIsPill = _sut.Runs.StartsMinimized(_window.Layout, _lead, _lead, null, placed: true);
        _sut.Runs.Open(run);
        bool afterOpening = _lead.RunsMinimized;

        // Assert
        await Assert.That(done).IsTrue();
        await Assert.That(_window.FocusCalls[0]).IsEqualTo(_lead);
        await Assert.That(nextIsPill).IsTrue();
        await Assert.That((run.LayoutHidden, afterOpening)).IsEqualTo((false, false));
        await Assert.That(_window.Focused).IsEqualTo(run);
    }

    [Test]
    public async Task Minimizing_a_zoomed_one_leaves_the_zoom()
    {
        // Arrange
        var run = AddRun(5, _lead);
        (_window.Zoomed, _window.Focused) = (run, run);

        // Act
        _sut.Runs.Minimize(run);

        // Assert
        await Assert.That(_window.Zoomed).IsNull();
    }

    [Test]
    public async Task Opening_a_pill_minimizes_the_one_shown_but_not_one_the_user_kept()
    {
        // Arrange
        var shown = AddRun(5, _lead);
        var kept = AddRun(6, _lead, pinned: true);
        var pill = AddRun(7, _lead, parked: true);

        // Act
        _sut.Runs.Open(pill);

        // Assert
        await Assert.That((shown.LayoutHidden, kept.LayoutHidden, pill.LayoutHidden)).IsEqualTo((true, false, false));
    }

    [Test]
    public async Task A_kept_one_can_be_minimized_without_changing_where_the_next_run_goes()
    {
        // Arrange
        var kept = AddRun(6, _lead, pinned: true);

        // Act
        _sut.Runs.Minimize(kept);

        // Assert
        await Assert.That(kept.LayoutHidden).IsTrue();
        await Assert.That(_sut.Runs.StartsMinimized(_window.Layout, _lead, _lead, null, placed: false)).IsFalse();
    }

    [Test]
    public async Task Without_a_caller_in_the_tab_it_cannot_be_minimized()
    {
        // Arrange: started from outside erikterm.
        var run = new FakePane(5) { Run = new RunPane { Argv = ["top"] } };
        _window.Layout.Split(_lead, run, SplitAxis.Horizontal);
        _sut.Sync(_window.Layout);

        // Act
        bool done = _sut.Runs.Minimize(run);

        // Assert
        await Assert.That((done, run.LayoutHidden, run.Run.Pill.LeadId)).IsEqualTo((false, false, 0));
    }

    [Test]
    public async Task A_parked_teammates_runs_are_hidden_with_it_and_are_in_its_own_strip()
    {
        // Arrange
        var mate = ParkedTeammate();
        bool starts = _sut.Runs.StartsMinimized(_window.Layout, mate, _lead, null, placed: true);

        // Act
        var run = AddRun(5, mate);
        var failed = AddRun(6, mate);
        (failed.Held, failed.ExitCode) = (true, 1);
        var shownWhileParked = RunPills<FakePane>.ToShowOn(mate);
        _sut.Open(mate);
        _sut.Sync(_window.Layout);

        // Assert
        await Assert.That(starts).IsTrue();
        await Assert.That((run.LayoutHidden, failed.LayoutHidden, mate.LayoutHidden)).IsEqualTo((true, true, false));
        await Assert.That(shownWhileParked).IsEqualTo(failed); // the failure before what still runs
        await Assert.That(mate.StripPanes.Count).IsEqualTo(2);
        await Assert.That(RunPills<FakePane>.ToShowOn(mate)).IsNull(); // its own strip has them now
        await Assert.That(_lead.StripPanes).IsEquivalentTo([mate]);
    }

    [Test]
    public async Task Parking_a_teammate_takes_the_focus_from_its_run()
    {
        // Arrange: click on its pill parks it.
        var mate = ParkedTeammate();
        mate.Teammate!.Parked = false;
        _lead.StripPx = 31;
        var run = AddRun(5, mate);
        _window.Focused = run;
        mate.Teammate.PillRect = new RectF(10, 575, 80, 19);

        // Act
        _sut.MouseDown(ErikTerm.App.Native.Sdl.BUTTON_LEFT, 20, 580);
        _sut.Sync(_window.Layout);

        // Assert
        await Assert.That((mate.LayoutHidden, run.LayoutHidden)).IsEqualTo((true, true));
        await Assert.That(_window.Focused).IsEqualTo(_lead);
    }

    [Test]
    public async Task Opening_the_run_of_a_parked_teammate_opens_the_teammate_first()
    {
        // Arrange
        var mate = ParkedTeammate();
        var run = AddRun(5, mate);

        // Act
        _sut.Runs.Open(run);

        // Assert
        await Assert.That(_window.FocusCalls).IsEquivalentTo([mate, run], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task When_the_lead_closes_the_teammate_opens_and_its_run_stays_in_its_strip()
    {
        // Arrange
        var mate = ParkedTeammate();
        var run = AddRun(5, mate);

        // Act
        _window.Layout.Remove(_lead);
        _sut.Sync(_window.Layout);

        // Assert
        await Assert.That((mate.LayoutHidden, run.LayoutHidden)).IsEqualTo((false, true));
        await Assert.That(mate.StripPanes).IsEquivalentTo([run]);
    }

    [Test]
    [Arguments(false, false)] // still running: opens, the user sees how it ends
    [Arguments(true, true)]   // ended: it closes with its caller (Windowing/RunPaneFlow.cs), without showing first
    public async Task When_the_caller_closes(bool ended, bool staysHidden)
    {
        // Arrange
        var other = new FakePane(9);
        _window.Layout.Split(_lead, other, SplitAxis.Vertical);
        var run = AddRun(5, _lead, parked: true);
        (run.Held, run.ExitCode) = (ended, ended ? 1 : null);

        // Act
        _window.Layout.Remove(_lead);
        _sut.Sync(_window.Layout);

        // Assert
        await Assert.That(run.LayoutHidden).IsEqualTo(staysHidden);
    }

    [Test]
    public async Task A_tab_never_has_only_hidden_panes()
    {
        // Arrange
        var run = AddRun(5, _lead, parked: true);
        (run.Held, run.ExitCode) = (true, 1);

        // Act
        _window.Layout.Remove(_lead);
        _sut.Sync(_window.Layout);

        // Assert
        await Assert.That(run.LayoutHidden).IsFalse();
    }

    [Test]
    public async Task A_caller_too_low_for_a_strip_keeps_its_rows_and_the_action_still_opens_the_run()
    {
        // Arrange
        var run = AddRun(5, _lead, parked: true);

        // Act
        int strip = _sut.StripHeightFor(_lead, new RectI(0, 0, 800, 60));
        _sut.Runs.Toggle();

        // Assert
        await Assert.That(strip).IsEqualTo(0);
        await Assert.That(run.LayoutHidden).IsFalse();
    }

    [Test]
    public async Task The_action_minimizes_the_one_shown_and_opens_a_failed_one_first()
    {
        // Arrange
        var shown = AddRun(5, _lead);
        var failed = AddRun(6, _lead, parked: true);
        (failed.Held, failed.ExitCode) = (true, 2);
        AddRun(7, _lead, parked: true);

        // Act
        _sut.Runs.Toggle();
        bool minimized = shown.LayoutHidden;
        _sut.Sync(_window.Layout);
        _sut.Runs.Toggle();

        // Assert
        await Assert.That(minimized).IsTrue();
        await Assert.That(failed.LayoutHidden).IsFalse();
    }

    [Test]
    public async Task The_action_says_so_when_there_is_nothing_to_do()
    {
        // Act
        _sut.Runs.Toggle();

        // Assert
        await Assert.That(_window.Toasts).IsEquivalentTo(["No command pane here"]);
    }

    [Test]
    public async Task The_palette_lists_each_command_pane_and_nothing_without_one()
    {
        // Arrange
        var none = new List<Command>();
        _sut.Runs.AddCommands(none);
        AddRun(5, _lead);
        AddRun(6, _lead, parked: true);
        var commands = new List<Command>();

        // Act
        _sut.Runs.AddCommands(commands);

        // Assert
        await Assert.That(none).IsEmpty();
        await Assert.That(commands.Select(c => c.Title)).IsEquivalentTo(
            ["Open command pane: pnpm test  (12s)", "Minimize command pane: pnpm test  (12s)", "Minimize or Open Command Pane"]);
    }

    [Test]
    public async Task Six_teammates_with_a_run_each_keep_their_sizes()
    {
        // Arrange
        var mates = Enumerable.Range(10, 6).Select(id => ParkedTeammate(id)).ToList();
        _sut.SizeParked(_window.Layout, Bounds, background: false);
        var before = mates.ConvertAll(m => m.Target);

        // Act
        var runs = mates.ConvertAll(m => AddRun(m.Id + 100, m));
        _sut.SizeParked(_window.Layout, Bounds, background: false);

        // Assert: nothing on screen but the lead, the teammates' tmux sizes as they were, and each run a real size.
        await Assert.That(_window.VisiblePanes()).IsEquivalentTo([_lead]);
        await Assert.That(mates.ConvertAll(m => m.Target)).IsEquivalentTo(before, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        foreach (var run in runs) await Assert.That((run.LayoutHidden, run.Target.W > 100, run.Target.H)).IsEqualTo((true, true, 600));
        await Assert.That(_lead.StripPanes.Count).IsEqualTo(6);
    }

    [Test]
    public async Task Four_runs_of_one_caller_show_one_and_the_pills_have_the_size_they_open_at()
    {
        // Arrange
        var shown = AddRun(5, _lead);
        var pills = new[] { 6, 7, 8 }.Select(id => AddRun(id, _lead, parked: true)).ToList();

        // Act
        _sut.SizeParked(_window.Layout, Bounds, background: false);
        var size = pills[1].Target;
        _sut.Runs.Open(pills[1]);
        var rects = new List<(FakePane Pane, RectI Rect)>();
        _window.Layout.Layout(Bounds, 2, rects);

        // Assert
        await Assert.That(_lead.StripPanes).IsEquivalentTo(pills, TUnit.Assertions.Enums.CollectionOrdering.Matching); // the oldest first
        await Assert.That(_window.VisiblePanes()).IsEquivalentTo([_lead, pills[1]]);
        await Assert.That(shown.LayoutHidden).IsTrue();
        await Assert.That(rects.Single(r => r.Pane == pills[1]).Rect).IsEqualTo(size);
    }

    [Test]
    public async Task Layouts_and_resizes_ignore_what_is_minimized()
    {
        // Arrange: lead | run (hidden), and another pane beside them.
        var other = new FakePane(9);
        _window.Layout.Split(_lead, other, SplitAxis.Horizontal);
        var run = AddRun(5, _lead, parked: true);
        var layout = _window.Layout;
        var rects = new List<(FakePane Pane, RectI Rect)>();

        // Act
        LayoutPresets.Apply(layout, LayoutPreset.EvenHorizontal);
        layout.Layout(Bounds, 2, rects);
        int even = rects[0].Rect.W;
        LayoutPresets.Resize(layout, _lead, SplitAxis.Horizontal, 200, Bounds, 2, 40);
        layout.Layout(Bounds, 2, rects);
        int resized = rects[0].Rect.W;
        layout.Rotate(clockwise: true);

        // Assert
        await Assert.That((even, resized)).IsEqualTo((399, 200));
        await Assert.That(layout.LeafList).IsEquivalentTo([other, _lead, run], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_label_says_how_it_stands()
    {
        // Arrange
        var pill = new RunPill();
        string Label(RunLabel run)
        {
            pill.RefreshLabel(run);
            return pill.Label;
        }

        // Act
        string running = Label(new RunLabel("pnpm test", false, null, 12_400, null)), same = Label(new RunLabel("pnpm test", false, null, 12_900, null));
        string failed = Label(new RunLabel("pnpm test", true, 1, 13_000, null)), done = Label(new RunLabel("pnpm test", true, 0, 13_000, 4));

        // Assert
        await Assert.That(running).IsEqualTo("pnpm test · 12s");
        await Assert.That(ReferenceEquals(running, same)).IsTrue();
        await Assert.That((failed, done)).IsEqualTo(("pnpm test · exit 1", "pnpm test · exit 0"));
    }
}
