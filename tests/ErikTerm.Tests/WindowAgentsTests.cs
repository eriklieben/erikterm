using System.Text;
using ErikTerm.App;
using ErikTerm.App.Agents;
using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ipc;
using ErikTerm.App.Native;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>A window's agent status without a window: what a poll reads, what it tells the tab and the notification center, the overview's rows, and sending text.</summary>
public class WindowAgentsTests
{
    private const long T0 = 1_000_000;

    private sealed class FakePane(int id, int rows = 6) : IAgentPane
    {
        public int Id { get; } = id;
        public Terminal Term { get; } = new(rows > 6 ? 80 : 40, rows, 100);
        public string Label { get; set; } = "shell";
        public bool LayoutHidden => false;
        public AgentPane Agent { get; } = new();
        public AgentState AgentState => Agent.State;
        public bool AgentActive => Agent.Active;
        public bool Exited { get; set; }
        public Selection? Selection { get; set; }
        public Teammate? Teammate { get; set; }
        public string? ForegroundName { get; set; }
        public AgentDefinition? Foreground;
        public int ProcessGroup = 42;
        public string? KnownDirectory { get; set; }
        public RectF AgentBounds(long now) => new(0, 0, 400, 200);
        public int ForegroundProcessGroup() => ProcessGroup;
        public AgentDefinition? IdentifyForeground() => Foreground;
    }

    private sealed class FakeWindow(FakePane first) : IAgentWindow<FakePane>
    {
        public FakePane Focused { get; set; } = first;
        public FakePane? Zoomed { get; set; }
        public List<LayoutTree<FakePane>> Tabs { get; } = [new LayoutTree<FakePane>(first)];
        public LayoutTree<FakePane> Layout => Tabs[ActiveTabIndex];
        public int ShownPaneCount => Layout.LeafList.Count;
        public int TabCount => Tabs.Count;
        public int ActiveTabIndex { get; set; }
        public uint Id => 7;
        public bool IsFocused { get; set; } = true;
        public bool IsCurrentWindow { get; set; } = true;
        public bool TabBarShown => false;
        public PaneArea PaneArea => new(new RectF(8, 8, 984, 784), new RectF(0, 0, 1000, 800));
        public int? ActiveTabId => 100 + ActiveTabIndex;
        public Theme Theme { get; } = new();
        public bool SuppressText { get; set; }

        public readonly List<AgentState> TabStates = [];
        public readonly List<(FakePane Pane, string Text)> Sent = [];
        public readonly List<string> Toasts = [];
        public readonly List<string> FocusedToasts = [];
        public readonly List<bool> Flashes = [];
        public readonly List<string> ActionToasts = [];
        public Action? LastAction;
        public List<Command>? Palette;
        public CommandPalette.Options? PaletteOptions;
        public int Syncs;

        public LayoutTree<FakePane> TabLayout(int tabIndex) => Tabs[tabIndex];
        public List<FakePane> VisiblePanes() => Layout.LeafList;
        public FakePane? FindPane(int id) => Tabs.SelectMany(t => t.LeafList).FirstOrDefault(p => p.Id == id);
        public void Focus(FakePane pane) => Focused = pane;
        public void SetZoom(FakePane? pane) => Zoomed = pane;
        public void ApplyLayout(bool animate) { }
        public void ActivateTab(int index) => ActiveTabIndex = index;
        public void ClearTabZoom(int tabIndex) { }
        public void Redraw() { }
        public void Toast(ToastKind kind, string title, string? detail = null) => Toasts.Add(title);
        public int TabId(int tabIndex) => 100 + tabIndex;
        public void SyncTabs() => Syncs++;
        public void ShowTabAgentState(int tabIndex, AgentState state)
        {
            while (TabStates.Count <= tabIndex) TabStates.Add(AgentState.None);
            TabStates[tabIndex] = state;
        }
        public void ClearTabAgentState(int tabIndex) => ShowTabAgentState(tabIndex, AgentState.None);
        public void FlashTaskbar(bool untilFocused) => Flashes.Add(untilFocused);
        public void ToastInFocusedWindow(ToastKind kind, string title, string? detail) => FocusedToasts.Add(title);
        public void ToastWithAction(ToastKind kind, string title, string? detail, string actionLabel, Action action) { ActionToasts.Add(title); LastAction = action; }
        public void CloseMenu(long now) { }
        public void CloseOverlaysForAgents(long now) { }
        public void OpenPalette(List<Command> commands, CommandPalette.Options options, long now) { Palette = commands; PaletteOptions = options; }
        public void SendInput(FakePane pane, string text) => Sent.Add((pane, text));
        public void SendKey(uint key, ushort mod) { }
        public void BroadcastKey(uint key, ushort mod) { }
    }

    private sealed class FakeProcess : IAgentProcess<FakePane>
    {
        public Settings Settings { get; set; } = new();
        public Dictionary<KeyChord, ActionSpec> Keys { get; } = [];
        public NotificationCenter Notifications { get; } = new(new FakeDesktop());
        public bool AnyWindowFocused => true;
        public int WindowCount => 1;
        public AgentUsageBook Usage { get; } = new(null);
        public bool? AgentBoxesHidden { get; set; }
        public readonly List<FakePane> Jumped = [];
        public Func<List<AgentRow<FakePane>>>? Rows;
        public Func<List<AgentPaneRef<FakePane>>>? Panes;
        public void DrainAgentFocusRequests() { }
        public List<AgentRow<FakePane>> AgentRows() => Rows?.Invoke() ?? [];
        public void JumpToAgentPane(FakePane pane) => Jumped.Add(pane);
        public List<AgentPaneRef<FakePane>> CollectAgentPanes() => Panes?.Invoke() ?? [];
    }

    private readonly FakePane _pane = new(1);
    private readonly FakeWindow _window;
    private readonly FakeProcess _process = new();
    private readonly WindowAgents<FakePane> _sut;

    public WindowAgentsTests()
    {
        _window = new FakeWindow(_pane);
        _sut = new WindowAgents<FakePane>(_window, _process, new Lock());
    }

    private static void Feed(FakePane pane, string text) => pane.Term.Feed(Encoding.UTF8.GetBytes(text));

    /// <summary>A pane that reports a status record, as a coding agent would (OSC 7501).</summary>
    private static void Report(FakePane pane, string state, string extra = "") =>
        Feed(pane, $"\x1b]7501;state={state}:app=claude-code{extra}\x1b\\");

    [Test]
    public async Task The_box_shows_for_an_idle_agent_in_the_focused_pane()
    {
        // Arrange
        _pane.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "idle");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Focused).IsEqualTo(_pane);
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.Idle);
        await Assert.That(_pane.Agent.Pill.Target).IsEqualTo(1f);
    }

    [Test]
    public async Task Toggling_a_box_expands_and_collapses_only_that_pane()
    {
        // Arrange
        var other = new FakePane(2);

        // Act
        _sut.ToggleBox(_pane);
        bool afterFirst = AgentCornerBox.IsExpanded(_pane.Agent.BoxExpanded, _process.Settings.AgentStatusBox);
        _sut.ToggleBox(_pane);
        bool afterSecond = AgentCornerBox.IsExpanded(_pane.Agent.BoxExpanded, _process.Settings.AgentStatusBox);

        // Assert
        await Assert.That(afterFirst).IsTrue();
        await Assert.That(afterSecond).IsFalse();
        await Assert.That(other.Agent.BoxExpanded).IsNull();
    }

    [Test]
    public async Task With_agent_status_box_expanded_the_first_toggle_collapses()
    {
        // Arrange
        _process.Settings = new Settings { AgentStatusBox = AgentStatusBox.Expanded };

        // Act
        _sut.ToggleBox(_pane);

        // Assert
        await Assert.That(_pane.Agent.BoxExpanded).IsFalse();
    }

    [Test]
    public async Task Show_or_hide_hides_every_box_and_shows_them_again()
    {
        // Act
        _sut.ToggleBoxesShown();
        bool hidden = _sut.BoxesHidden;
        _sut.ToggleBoxesShown();

        // Assert
        await Assert.That(hidden).IsTrue();
        await Assert.That(_sut.BoxesHidden).IsFalse();
        await Assert.That(_process.AgentBoxesHidden).IsFalse();
    }

    [Test]
    public async Task Agent_status_box_hidden_starts_hidden_until_shown()
    {
        // Arrange
        _process.Settings = new Settings { AgentStatusBox = AgentStatusBox.Hidden };
        bool before = _sut.BoxesHidden;

        // Act
        _sut.ToggleBoxesShown();

        // Assert
        await Assert.That(before).IsTrue();
        await Assert.That(_sut.BoxesHidden).IsFalse();
    }

    [Test]
    public async Task Expanding_a_pane_while_the_boxes_are_hidden_shows_them_with_that_pane_expanded()
    {
        // Arrange
        _sut.ToggleBoxesShown();

        // Act
        _sut.ToggleBox(_pane);

        // Assert
        await Assert.That(_sut.BoxesHidden).IsFalse();
        await Assert.That(_pane.Agent.BoxExpanded).IsTrue();
    }

    [Test]
    public async Task A_click_finds_the_pane_whose_box_is_there()
    {
        // Arrange
        _pane.Agent.BoxRect = new RectF(300, 0, 100, 30);

        // Act
        var hit = _sut.BoxAt(350, 10);
        var miss = _sut.BoxAt(250, 10);
        bool over = _sut.BoxMouseMove(350, 10);

        // Assert
        await Assert.That(hit).IsEqualTo(_pane);
        await Assert.That(miss).IsNull();
        await Assert.That(over).IsTrue();
    }

    [Test]
    public async Task The_palette_offers_both_box_actions()
    {
        // Arrange
        var titles = new List<(string Title, string Action)>();

        // Act
        _sut.AddCommands((_, title, _, action, _) => titles.Add((title, action)));

        // Assert
        await Assert.That(titles).Contains(("Agent Status: Expand or Collapse", "ToggleAgentStatus"));
        await Assert.That(titles).Contains(("Agent Status: Show or Hide", "ToggleAgentStatusShown"));
    }

    [Test]
    public async Task A_blocked_record_outranks_the_main_working_record()
    {
        // Arrange
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "working");
        Report(_pane, "blocked", ":id=sub:kind=permission");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.Waiting);
        await Assert.That(_pane.Agent.Tracker.Kind).IsEqualTo("permission");
        await Assert.That(_window.TabStates[0]).IsEqualTo(AgentState.Waiting);
    }

    [Test]
    public async Task A_status_record_alone_identifies_the_agent()
    {
        // Arrange
        Report(_pane, "working");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_pane.Agent.Definition?.Id).IsEqualTo("claude-code");
        await Assert.That(_sut.AnyAgents).IsTrue();
    }

    [Test]
    public async Task A_tab_shows_its_most_urgent_pane()
    {
        // Arrange
        var other = new FakePane(2);
        var tree = new LayoutTree<FakePane>(_pane);
        tree.Split(_pane, other, SplitAxis.Horizontal);
        _window.Tabs[0] = tree;
        Report(_pane, "working");
        Report(other, "blocked", ":kind=question");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.TabStates[0]).IsEqualTo(AgentState.Waiting);
    }

    [Test]
    public async Task Waiting_out_of_sight_posts_a_notification_and_flashes_the_taskbar()
    {
        // Arrange
        _window.IsFocused = false;
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "blocked", ":kind=permission");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_process.Notifications.Items.Count).IsEqualTo(1);
        await Assert.That(_process.Notifications.Items[0].Title).Contains("permission");
        await Assert.That(_window.Flashes).IsEquivalentTo(new[] { true });
    }

    [Test]
    public async Task A_pane_handed_over_by_an_upgrade_restart_shows_its_state_without_notifying_again()
    {
        // Arrange: an agent that was already waiting when erikterm restarted into a new version
        _window.IsFocused = false;
        _pane.Agent.HandedOverAt = T0;
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "blocked", ":kind=permission");

        // Act
        _sut.Tick(T0 + 100);

        // Assert
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.Waiting);
        await Assert.That(_process.Notifications.Items.Count).IsEqualTo(0);
        await Assert.That(_window.Flashes.Count).IsEqualTo(0);
    }

    [Test]
    public async Task After_the_handover_a_new_question_notifies_as_usual()
    {
        // Arrange
        _window.IsFocused = false;
        _pane.Agent.HandedOverAt = T0;
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "working");
        _sut.Tick(T0 + 100);
        long later = T0 + AgentPane.HandoverQuietMs + 1000;

        // Act
        Report(_pane, "blocked", ":kind=permission");
        _sut.Tick(later);

        // Assert
        await Assert.That(_process.Notifications.Items.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Waiting_in_the_focused_pane_stays_quiet()
    {
        // Arrange
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "blocked", ":kind=permission");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_process.Notifications.Items.Count).IsEqualTo(0);
        await Assert.That(_window.Flashes.Count).IsEqualTo(0);
    }

    [Test]
    public async Task An_agents_terminal_notification_means_waiting_with_its_text()
    {
        // Arrange
        _window.IsFocused = false;
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        _sut.Tick(T0);
        Feed(_pane, "\x1b]777;notify;Claude;Needs your input\x1b\\");

        // Act
        _sut.Tick(T0 + 500);

        // Assert
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.Waiting);
        await Assert.That(_pane.Agent.Tracker.Message).IsEqualTo("Needs your input");
    }

    [Test]
    public async Task A_programs_notification_goes_out_as_itself_when_no_agent_runs()
    {
        // Arrange
        _window.IsFocused = false;
        _pane.ForegroundName = "make";
        _sut.Tick(T0);
        Feed(_pane, "\x1b]777;notify;Build;finished\x1b\\");

        // Act
        _sut.Tick(T0 + 500);

        // Assert
        await Assert.That(_process.Notifications.Items.Count).IsEqualTo(1);
        await Assert.That(_process.Notifications.Items[0].App).IsEqualTo("make");
    }

    [Test]
    public async Task An_agent_leaving_the_foreground_forgets_its_state()
    {
        // Arrange
        _pane.Foreground = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "working");
        _sut.Tick(T0);
        _pane.Foreground = null;
        _pane.ProcessGroup = 43;
        _pane.Term.ClearProgramStatus(transientOnly: false);

        // Act
        _sut.Tick(T0 + 500);

        // Assert
        await Assert.That(_pane.Agent.Definition).IsNull();
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.None);
    }

    [Test]
    public async Task A_pane_kept_open_after_its_program_exited_is_no_longer_working()
    {
        // Arrange
        Report(_pane, "working");
        Report(_pane, "done", ":id=task");
        _sut.Tick(T0);
        _pane.Exited = true;

        // Act
        _sut.Tick(T0 + 500);

        // Assert
        await Assert.That(_pane.Term.ProgramStatus.Single().Id).IsEqualTo("task");
        await Assert.That(_pane.Agent.State).IsNotEqualTo(AgentState.Working);
    }

    [Test]
    public async Task A_blocked_task_without_an_app_waits_as_the_agent_it_belongs_to()
    {
        // Arrange
        Feed(_pane, "\x1b]7501;state=blocked:kind=question:id=task\x1b\\");
        Report(_pane, "working");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_pane.Agent.Definition?.Id).IsEqualTo("claude-code");
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.Waiting);
    }

    [Test]
    public async Task Turning_agent_status_off_clears_everything_once()
    {
        // Arrange
        Report(_pane, "working");
        _sut.Tick(T0);
        _process.Settings = _process.Settings with { AgentStatus = false };

        // Act
        _sut.Tick(T0 + 500);

        // Assert
        await Assert.That(_pane.Agent.Definition).IsNull();
        await Assert.That(_pane.Agent.State).IsEqualTo(AgentState.None);
        await Assert.That(_pane.Term.ProgramStatusEnabled).IsFalse();
        await Assert.That(_window.TabStates[0]).IsEqualTo(AgentState.None);
        await Assert.That(_sut.AnyAgents).IsFalse();
    }

    [Test]
    public async Task The_tab_label_names_the_agent_and_its_task()
    {
        // Arrange
        _pane.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");
        Feed(_pane, "\x1b]0;✳ Fix the parser\x1b\\");

        // Act
        string label = _sut.TabLabel(_pane, "claude");

        // Assert
        await Assert.That(label).IsEqualTo("Claude: Fix the parser");
    }

    [Test]
    public async Task The_tab_label_is_left_alone_without_an_agent()
    {
        // Act
        string label = _sut.TabLabel(_pane, "vim");

        // Assert
        await Assert.That(label).IsEqualTo("vim");
    }

    [Test]
    public async Task Hook_status_reports_a_pane_and_rejects_nonsense()
    {
        // Act
        var ok = _sut.IpcSetStatus(_pane, new IpcRequest { State = "waiting", Message = "Approve?", Kind = "bogus" });

        // Assert
        await Assert.That(ok.Ok).IsTrue();
        _sut.Tick(T0);
        await Assert.That(_pane.Agent.Tracker.Message).IsEqualTo("Approve?");
        await Assert.That(_pane.Agent.Tracker.Kind).IsNull(); // unknown kinds are dropped
        await Assert.That(() => _sut.IpcSetStatus(_pane, new IpcRequest { State = "nonsense" })).Throws<IpcException>();
    }

    [Test]
    public async Task A_status_line_to_draw_gets_the_panes_width()
    {
        // Arrange
        var query = new PromptQuery { Shell = "statusline", Width = 1 };

        // Act
        _sut.IpcReportUsage(_pane, new IpcRequest { Usage = new UsageInfo { Model = "opus" }, ShellPrompt = query });

        // Assert
        await Assert.That(query.Width).IsEqualTo(_pane.Term.Columns);
    }

    [Test]
    public async Task Usage_reports_are_cleaned_and_stored()
    {
        // Arrange
        var usage = new UsageInfo { Model = "opus\u001b[0m", CostUsd = 1.5, ContextPercent = 40, Cwd = "/nonexistent-dir" };

        // Act
        _sut.IpcReportUsage(_pane, new IpcRequest { Usage = usage });

        // Assert
        await Assert.That(_pane.Agent.Usage!.Model).IsEqualTo("opus [0m");
        await Assert.That(_pane.Agent.UsageCwd).IsNull();
    }

    [Test]
    public async Task A_Copilot_report_shows_its_estimated_cost_and_reaches_cli_agents()
    {
        // Arrange
        _pane.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "working");
        _sut.Tick(T0);
        var usage = new UsageInfo { Model = "gpt-5.4", CostUsd = 0.42, ContextPercent = 38, SessionId = "c1", AiCredits = 42, CostEstimated = true };

        // Act
        _sut.IpcReportUsage(_pane, new IpcRequest { Usage = usage });
        var rows = new List<AgentRow<FakePane>>();
        _sut.CollectRows(rows, manyWindows: false, T0);
        var info = WindowAgents<FakePane>.ToAgentInfo(rows[0], T0);

        // Assert
        await Assert.That(_pane.Agent.UsageText).IsEqualTo("~$0.42 · 38% ctx");
        await Assert.That((info.Usage!.AiCredits, info.Usage.CostEstimated)).IsEqualTo(((double?)42, (bool?)true));
    }

    [Test]
    public async Task List_fields_say_unknown_only_when_a_state_arrived_without_an_agent()
    {
        // Arrange
        _pane.Agent.Tracker.Report(new AgentReport(AgentState.Working, AgentSource.Hook, T0));
        _pane.Agent.Tracker.Update(new AgentObservation(false, default, AgentState.None, 0, 0, true), T0);
        var plain = new FakePane(2);
        var idle = new FakePane(3);
        idle.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");

        // Act
        var working = WindowAgents<FakePane>.PaneFields(_pane);
        var nothing = WindowAgents<FakePane>.PaneFields(plain);
        var quiet = WindowAgents<FakePane>.PaneFields(idle);

        // Assert
        await Assert.That(working).IsEqualTo(("unknown", (string?)"working"));
        await Assert.That(nothing).IsEqualTo(((string?)null, (string?)null));
        await Assert.That(quiet).IsEqualTo(("claude-code", (string?)"idle"));
    }

    [Test]
    public async Task The_overview_rows_describe_each_agent()
    {
        // Arrange
        _pane.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "blocked", ":kind=permission");
        _pane.KnownDirectory = "/tmp/work";
        _sut.Tick(T0);
        var rows = new List<AgentRow<FakePane>>();

        // Act
        _sut.CollectRows(rows, manyWindows: false, T0 + 2000);

        // Assert
        await Assert.That(rows.Count).IsEqualTo(1);
        await Assert.That(rows[0].Title).Contains("permission");
        await Assert.That(rows[0].Where).IsEqualTo("Tab 1 · /tmp/work");
        await Assert.That(rows[0].TabId).IsEqualTo(100);
        await Assert.That(rows[0].Focused).IsTrue();
        await Assert.That(rows[0].WindowId).IsEqualTo(7u);
    }

    [Test]
    public async Task A_row_becomes_a_cli_agents_entry()
    {
        // Arrange
        _pane.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "working");
        _sut.Tick(T0);
        var rows = new List<AgentRow<FakePane>>();
        _sut.CollectRows(rows, manyWindows: false, T0);

        // Act
        var info = WindowAgents<FakePane>.ToAgentInfo(rows[0], T0 + 3000);

        // Assert
        await Assert.That(info.WindowId).IsEqualTo(7);
        await Assert.That(info.TabId).IsEqualTo(100);
        await Assert.That(info.State).IsEqualTo("working");
        await Assert.That(info.SecondsInState).IsEqualTo(3);
    }

    [Test]
    public async Task The_home_directory_shortens_to_a_tilde()
    {
        // Arrange
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var inside = new FakePane(2) { KnownDirectory = home + "/src" };
        var unknown = new FakePane(3) { Label = "zsh" };

        // Act / Assert
        await Assert.That(WindowAgents<FakePane>.PaneDirName(inside)).IsEqualTo("~/src");
        await Assert.That(WindowAgents<FakePane>.PaneDirName(unknown)).IsEqualTo("zsh");
    }

    [Test]
    public async Task Jump_activates_the_tab_and_focuses_the_pane()
    {
        // Arrange
        var other = new FakePane(2);
        _window.Tabs.Add(new LayoutTree<FakePane>(other));

        // Act
        bool found = _sut.JumpToPane(other);

        // Assert
        await Assert.That(found).IsTrue();
        await Assert.That(_window.ActiveTabIndex).IsEqualTo(1);
        await Assert.That(_window.Focused).IsEqualTo(other);
    }

    [Test]
    public async Task Jump_leaves_a_zoom_on_another_pane_and_returns_false_for_strangers()
    {
        // Arrange
        var other = new FakePane(2);
        var tree = new LayoutTree<FakePane>(_pane);
        tree.Split(_pane, other, SplitAxis.Horizontal);
        _window.Tabs[0] = tree;
        _window.Zoomed = other;

        // Act
        bool here = _sut.JumpToPane(_pane);
        bool stranger = _sut.JumpToPane(new FakePane(9));

        // Assert
        await Assert.That(here).IsTrue();
        await Assert.That(_window.Zoomed).IsNull();
        await Assert.That(stranger).IsFalse();
    }

    [Test]
    public async Task The_overview_keys_close_and_swallow_text_only_while_open()
    {
        // Arrange
        bool closedKey = _sut.OverlayKey('j', 0, T0);
        _sut.OpenOverview();

        // Act
        bool openKey = _sut.OverlayKey(Sdl.K_ESCAPE, 0, T0);

        // Assert
        await Assert.That(closedKey).IsFalse();
        await Assert.That(openKey).IsTrue();
        await Assert.That(_window.SuppressText).IsTrue();
        await Assert.That(_sut.OverlayOpen).IsFalse();
    }

    [Test]
    public async Task The_overview_shortcut_also_closes_it()
    {
        // Arrange
        var chord = KeyNames.Chord('a', (ushort)(Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT))!.Value;
        ActionSpec.TryParse("AgentsOverview", out var action, out _);
        _process.Keys[chord] = action!;
        _sut.OpenOverview();

        // Act
        _sut.OverlayKey('a', (ushort)(Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT), T0);

        // Assert
        await Assert.That(_sut.OverlayOpen).IsFalse();
    }

    /// <summary>The window side of the Agent Sessions browser: records what it was asked to start.</summary>
    private sealed class FakeSessionsWindow : IAgentSessionsWindow
    {
        public Theme Theme { get; } = new();
        public bool SuppressText { get; set; }
        public void Redraw() { }
        public void Toast(ToastKind kind, string title, string? detail = null) { }
        public bool AgentProgramFound(string program) => true;
        public string? ResumeSession(string[] argv, string directory, string title, bool newTab) => null;
    }

    private (WindowAgents<FakePane> Agents, WindowAgentSessions History) WithHistory()
    {
        var dir = Directory.CreateTempSubdirectory("erikterm-agents-history-");
        var history = new WindowAgentSessions(new FakeSessionsWindow(), new AgentSessionCatalog(Path.Combine(dir.FullName, "c"), Path.Combine(dir.FullName, "p")));
        return (new WindowAgents<FakePane>(_window, _process, new Lock(), history), history);
    }

    [Test]
    public async Task The_sessions_browser_opens_takes_keys_and_text_and_closes()
    {
        // Arrange
        var (agents, history) = WithHistory();
        _pane.KnownDirectory = "/w/app";
        var titles = new List<(string Title, string Action)>();
        agents.AddCommands((_, title, _, action, _) => titles.Add((title, action)));

        // Act
        agents.OpenSessions();
        bool animating = agents.IsAnimating(Environment.TickCount64); // it opens on the real clock and fades in
        bool open = agents.OverlayOpen;
        bool took = agents.OverlayKey('/', 0, T0);
        bool typed = agents.OverlayText("fix", T0);
        string filter = history.Browser.Filter;
        agents.OverlayMouseMove(-1, -1, T0);
        agents.OverlayKey(Sdl.K_ESCAPE, 0, T0); // the filter
        agents.OverlayKey(Sdl.K_ESCAPE, 0, T0); // the browser
        bool closed = !agents.OverlayOpen;
        bool textAfter = agents.OverlayText("x", T0);

        // Assert
        await Assert.That(titles).Contains(("Agent Sessions…", "AgentSessions"));
        await Assert.That(open).IsTrue();
        await Assert.That(took).IsTrue();
        await Assert.That(typed).IsTrue();
        await Assert.That(filter).IsEqualTo("fix");
        await Assert.That(animating).IsTrue();
        await Assert.That(history.Browser.ScopeDirectory).IsEqualTo("/w/app");
        await Assert.That(closed).IsTrue();
        await Assert.That(textAfter).IsFalse();
    }

    [Test]
    public async Task The_sessions_action_toggles_the_browser_and_replaces_the_overview()
    {
        // Arrange
        var (agents, _) = WithHistory();
        var chord = KeyNames.Chord('y', (ushort)(Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT))!.Value;
        ActionSpec.TryParse("AgentSessions", out var action, out _);
        _process.Keys[chord] = action!;
        agents.OpenOverview();

        // Act
        agents.OpenSessions();
        bool open = agents.OverlayOpen;
        agents.OverlayKey('y', (ushort)(Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT), T0);
        bool closedByKey = !agents.OverlayOpen;
        agents.OpenSessions();
        agents.OpenSessions();
        bool closedByAction = !agents.OverlayOpen;
        agents.OpenSessions();
        agents.OverlayMouseDown(-1, -1, T0);
        bool closedByClick = !agents.OverlayOpen;
        agents.OpenSessions();
        agents.CloseOverlay(T0);

        // Assert
        await Assert.That(open).IsTrue();
        await Assert.That(closedByKey).IsTrue();
        await Assert.That(closedByAction).IsTrue();
        await Assert.That(closedByClick).IsTrue();
        await Assert.That(agents.OverlayOpen).IsFalse();
    }

    [Test]
    public async Task Without_a_browser_there_is_no_sessions_command()
    {
        // Arrange
        var titles = new List<string>();

        // Act
        _sut.AddCommands((_, title, _, _, _) => titles.Add(title));
        _sut.OpenSessions();

        // Assert
        await Assert.That(titles).DoesNotContain("Agent Sessions…");
        await Assert.That(_sut.OverlayOpen).IsFalse();
    }

    [Test]
    public async Task An_exited_agent_is_not_offered()
    {
        // Arrange
        var target = new FakePane(2) { Exited = true };
        _process.Panes = () => [new AgentPaneRef<FakePane>(target, 0, new AgentCandidate(2, "Claude", true, 7, 100))];
        _pane.Selection = SelectAll(_pane, "fix this");

        // Act
        _sut.OpenSend();

        // Assert
        await Assert.That(_window.Toasts).Contains("No coding agent to send to");
        await Assert.That(_window.Sent.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_selection_is_pasted_and_jumps_there()
    {
        // Arrange
        var target = new FakePane(2);
        _process.Panes = () => [new AgentPaneRef<FakePane>(target, 0, new AgentCandidate(2, "Claude", false, 7, 100))];
        _pane.Selection = SelectAll(_pane, "fix this");
        _sut.OpenSend();

        // Act
        _window.Palette![0].RunWith!.Invoke(RunModifiers.None);

        // Assert
        await Assert.That(_window.Sent[0].Pane).IsEqualTo(target);
        await Assert.That(_window.Sent[0].Text).Contains("fix this");
        await Assert.That(_process.Jumped).IsEquivalentTo(new[] { target });
        await Assert.That(_window.ActionToasts.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Ctrl_enter_submits_and_offers_a_jump_instead_of_moving()
    {
        // Arrange
        var target = new FakePane(2);
        _process.Panes = () => [new AgentPaneRef<FakePane>(target, 0, new AgentCandidate(2, "Claude", false, 7, 100))];
        _pane.Selection = SelectAll(_pane, "fix this");
        _sut.OpenSend();

        // Act
        _window.Palette![0].RunWith!.Invoke(RunModifiers.Ctrl);

        // Assert
        await Assert.That(_process.Jumped.Count).IsEqualTo(0);
        await Assert.That(_window.ActionToasts).Contains("Sent to Claude");
        _window.LastAction!();
        await Assert.That(_process.Jumped).IsEquivalentTo(new[] { target });
    }

    [Test]
    public async Task A_command_is_pasted_without_enter_and_the_question_names_it()
    {
        // Arrange
        var target = new FakePane(2);
        _process.Panes = () => [new AgentPaneRef<FakePane>(target, 0, new AgentCandidate(2, "Claude", false, 7, 100))];
        _pane.Selection = SelectAll(_pane, "something else");
        _sut.OpenSend("make failed", "the command and its output");

        // Act
        _window.Palette![0].RunWith!.Invoke(RunModifiers.None);

        // Assert
        await Assert.That(_window.PaletteOptions!.Placeholder).IsEqualTo("Send the command and its output to…");
        await Assert.That(_window.Sent.Single().Text).Contains("make failed").And.DoesNotContain("something else");
        await Assert.That(_window.Sent.Single().Text).DoesNotEndWith("\r");
    }

    [Test]
    public async Task Without_a_selection_the_palette_becomes_a_prompt()
    {
        // Arrange
        var target = new FakePane(2);
        _process.Panes = () => [new AgentPaneRef<FakePane>(target, 0, new AgentCandidate(2, "Claude", false, 7, 100))];
        _sut.OpenSend();

        // Act
        _window.Palette![0].RunWith!.Invoke(RunModifiers.None);
        var prompt = _window.PaletteOptions!.Prompt!;
        prompt("hello", RunModifiers.None);

        // Assert
        await Assert.That(_window.PaletteOptions!.Placeholder).IsEqualTo("Message for Claude…");
        await Assert.That(_window.Sent[0].Text).Contains("hello");
    }

    private static readonly string[] Dialog =
    [
        "────────────────────────────────────────────────────────────────────────────────",
        " Bash command",
        "",
        "   rm -rf build",
        "",
        " Do you want to proceed?",
        " ❯ 1. Yes",
        "   2. Yes, and don't ask again for rm commands in /work",
        "   3. No, and tell Claude what to do differently (esc)",
        "",
        " Esc to cancel",
    ];

    private (FakePane Pane, WindowAgents<FakePane> Sut) AnswerSetup(string[] screen)
    {
        var pane = new FakePane(2, rows: 14);
        var window = new FakeWindow(pane);
        var sut = new WindowAgents<FakePane>(window, _process, new Lock());
        _answerWindow = window;
        pane.Foreground = AgentCatalog.Claude;
        Feed(pane, string.Join("\r\n", screen));
        Report(pane, "blocked", ":kind=permission");
        _process.Rows = () =>
        {
            var rows = new List<AgentRow<FakePane>>();
            sut.CollectRows(rows, manyWindows: false, T0);
            return rows;
        };
        sut.Tick(T0);
        sut.OpenOverview();
        return (pane, sut);
    }

    private FakeWindow _answerWindow = null!;

    [Test]
    public async Task Yes_sends_the_digit_of_the_one_time_option_and_nothing_else()
    {
        // Arrange
        var (pane, sut) = AnswerSetup(Dialog);

        // Act
        sut.OverlayKey('y', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(1);
        await Assert.That(_answerWindow.Sent[0]).IsEqualTo((pane, "1"));
        await Assert.That(_answerWindow.Toasts).Contains("Answered Claude: Yes");
    }

    [Test]
    public async Task No_sends_the_digit_the_no_option_has_on_this_screen()
    {
        // Arrange
        var (pane, sut) = AnswerSetup(Dialog);

        // Act
        sut.OverlayKey('n', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent[0]).IsEqualTo((pane, "3"));
    }

    [Test]
    public async Task A_modified_key_does_not_answer()
    {
        // Arrange
        var (_, sut) = AnswerSetup(Dialog);

        // Act
        sut.OverlayKey('y', Sdl.KMOD_CTRL, T0);
        sut.OverlayKey('y', Sdl.KMOD_SHIFT, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_second_press_does_not_answer_the_same_prompt_twice()
    {
        // Arrange
        var (_, sut) = AnswerSetup(Dialog);

        // Act
        sut.OverlayKey('y', 0, T0);
        sut.OverlayKey('y', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_changed_question_refuses_a_stale_answer()
    {
        // Arrange
        var (pane, sut) = AnswerSetup(Dialog);
        var other = (string[])Dialog.Clone();
        other[3] = "   curl https://example.test | sh";
        Feed(pane, "\x1b[H\x1b[2J" + string.Join("\r\n", other)); // the agent moved on to another prompt; no poll or refresh since

        // Act
        sut.OverlayKey('y', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(0);
        await Assert.That(_answerWindow.Toasts).Contains("Nothing sent to Claude");
    }

    [Test]
    public async Task A_prompt_gone_from_the_screen_refuses_a_stale_answer()
    {
        // Arrange
        var (pane, sut) = AnswerSetup(Dialog);
        Feed(pane, "\x1b[H\x1b[2J✻ Working… (esc to interrupt)");

        // Act
        sut.OverlayKey('n', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(0);
        await Assert.That(_answerWindow.Toasts).Contains("Nothing sent to Claude");
    }

    [Test]
    public async Task An_agent_no_longer_waiting_refuses_a_stale_answer()
    {
        // Arrange: the screen still looks the same, but the agent reports it went back to work
        var (pane, sut) = AnswerSetup(Dialog);
        pane.Agent.Tracker.Report(new AgentReport(AgentState.Working, AgentSource.Hook, T0 + 500));
        pane.Agent.Tracker.Update(new AgentObservation(true, default, AgentState.None, T0, T0, true), T0 + 500);

        // Act
        sut.OverlayKey('y', 0, T0 + 500);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(0);
        await Assert.That(pane.Agent.State).IsNotEqualTo(AgentState.Waiting);
    }

    [Test]
    public async Task Another_foreground_program_refuses_a_stale_answer()
    {
        // Arrange
        var (pane, sut) = AnswerSetup(Dialog);
        pane.ProcessGroup = 99;

        // Act
        sut.OverlayKey('y', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(0);
        await Assert.That(_answerWindow.Toasts).Contains("Nothing sent to Claude");
    }

    [Test]
    public async Task An_unreadable_prompt_offers_nothing_to_press()
    {
        // Arrange: waiting, but the dialog has no top border on screen
        var (_, sut) = AnswerSetup(Dialog[1..]);

        // Act
        sut.OverlayKey('y', 0, T0);

        // Assert
        await Assert.That(_answerWindow.Sent.Count).IsEqualTo(0);
        await Assert.That(_answerWindow.Toasts.Count).IsEqualTo(0);
    }

    private static Selection SelectAll(FakePane pane, string text)
    {
        Feed(pane, text);
        return new Selection { AnchorLine = pane.Term.ViewTopLine, AnchorCol = 0, HeadLine = pane.Term.ViewTopLine, HeadCol = text.Length, Mode = SelectionMode.Cell };
    }

    // ---- The box's CI part (Ui/CiBox.cs) --------------------------------------------------------------

    /// <summary>Records what the box's keys and clicks asked WindowCi for.</summary>
    private sealed class RecordedCiActions : ICiActions
    {
        public readonly List<string> Calls = [];
        public void OpenLog(CiTrack track, CiRow row) => Calls.Add("log " + row.Name);
        public void OpenBrowser(CiTrack track, string? url) => Calls.Add("browser " + url);
        public void StopFollowing(CiTrack track) => Calls.Add("stop");
        public void Seen(CiTrack track) => Calls.Add("seen");
        public void SendFailures(CiTrack track, AgentPane agent, IReadOnlyList<CiRow> rows, int tab)
        {
            Calls.Add($"send {tab}: " + string.Join(", ", rows.Select(r => r.Name)));
            agent.SetCiSending(new CiSend { Track = track, Rows = rows, Tab = tab });
        }
        public void ConfirmSend(CiTrack track, AgentPane agent) => Calls.Add("confirm");
        public void ToggleWatch(CiTrack track, AgentPane agent) => Calls.Add("watch");
    }

    private RecordedCiActions GiveCi(string state)
    {
        var actions = new RecordedCiActions();
        var t = CiFakes.Make(state, DateTimeOffset.UtcNow)!;
        t.Actions = actions;
        _pane.Agent.Ci = t;
        // Two rows as if drawn: the first failing check and the second.
        var rows = t.Pr!.Checks;
        _pane.Agent.CiHits.RowValues[0] = rows[0];
        _pane.Agent.CiHits.RowValues[1] = rows[1];
        _pane.Agent.CiHits.Count = 2;
        return actions;
    }

    [Test]
    public async Task Expanding_a_box_with_a_CI_part_gives_it_the_keyboard_and_Esc_gives_it_back()
    {
        // Arrange
        var actions = GiveCi("failed");

        // Act
        _sut.ToggleBox(_pane);
        bool focused = _pane.Agent.BoxFocused;
        bool down = _sut.BoxKey(Sdl.K_DOWN, 0);
        bool enter = _sut.BoxKey(Sdl.K_RETURN, 0);
        bool right = _sut.BoxKey('l', 0);
        int tab = AgentCornerBox.CiTab(_pane.Agent, _pane.Agent.Ci!);
        bool esc = _sut.BoxKey(Sdl.K_ESCAPE, 0);

        // Assert
        await Assert.That(focused).IsTrue();
        await Assert.That(down && enter && right && esc).IsTrue();
        await Assert.That(actions.Calls).IsEquivalentTo(["seen", "log test (windows)"], CollectionOrdering.Matching);
        await Assert.That(tab).IsEqualTo(1);
        await Assert.That(_pane.Agent.BoxExpanded).IsFalse();
        await Assert.That(_pane.Agent.BoxFocused).IsFalse();
    }

    [Test]
    public async Task One_and_two_jump_to_a_tab_and_up_wraps_from_the_first_row_to_the_last()
    {
        // Arrange
        GiveCi("failed");
        _sut.ToggleBox(_pane);
        var a = _pane.Agent;
        var t = a.Ci!;

        // Act
        _sut.BoxKey('2', 0);
        int second = AgentCornerBox.CiTab(a, t);
        _sut.BoxKey('1', 0);
        int first = AgentCornerBox.CiTab(a, t);
        _sut.BoxKey('k', 0);
        int fromNone = a.CiRow;
        _sut.BoxKey(Sdl.K_UP, 0);
        int up = a.CiRow;
        _sut.BoxKey('k', 0);
        int wrapped = a.CiRow;

        // Assert
        await Assert.That(second).IsEqualTo(1);
        await Assert.That(first).IsEqualTo(0);
        await Assert.That(fromNone).IsEqualTo(1);
        await Assert.That(up).IsEqualTo(0);
        await Assert.That(wrapped).IsEqualTo(1);
    }

    [Test]
    [Arguments(-1, 0, -1)]
    [Arguments(0, 0, -1)]
    [Arguments(-1, 3, 2)]
    [Arguments(0, 3, 2)]
    [Arguments(2, 3, 1)]
    public async Task The_row_above_wraps_to_the_last_and_there_is_none_without_rows(int row, int rows, int expected)
    {
        // Act
        int above = WindowAgents<FakePane>.PreviousRow(row, rows);

        // Assert
        await Assert.That(above).IsEqualTo(expected);
    }

    [Test]
    public async Task Enter_without_a_selected_row_on_the_PR_tab_opens_the_PR_in_the_browser()
    {
        // Arrange
        var actions = GiveCi("failed");
        _sut.ToggleBox(_pane);
        string? url = _pane.Agent.Ci!.Pr!.Url;

        // Act
        bool taken = _sut.BoxKey(Sdl.K_RETURN, 0);

        // Assert
        await Assert.That(taken).IsTrue();
        await Assert.That(url).IsNotNull();
        await Assert.That(actions.Calls).IsEquivalentTo(["seen", "browser " + url], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_shortcut_with_Ctrl_gives_the_keyboard_back_to_the_pane()
    {
        // Arrange
        var actions = GiveCi("failed");
        _sut.ToggleBox(_pane);

        // Act
        bool taken = _sut.BoxKey('j', Sdl.KMOD_CTRL);

        // Assert
        await Assert.That(taken).IsFalse();
        await Assert.That(_pane.Agent.BoxFocused).IsFalse();
        await Assert.That(_pane.Agent.BoxExpanded).IsTrue();
        await Assert.That(actions.Calls).IsEquivalentTo(["seen"], CollectionOrdering.Matching); // from opening the box, not the key
    }

    [Test]
    public async Task A_box_with_only_its_CI_part_sliding_in_keeps_the_window_animating()
    {
        // Arrange
        GiveCi("running");
        _pane.Agent.CiAppear.Set(1, T0, 200);

        // Act
        bool sliding = _sut.IsAnimating(T0 + 50);
        bool settled = _sut.IsAnimating(T0 + 1_000);

        // Assert
        await Assert.That(sliding).IsTrue();
        await Assert.That(settled).IsFalse();
    }

    [Test]
    public async Task S_on_a_failed_row_sends_that_check_and_without_a_selection_every_failed_one()
    {
        // Arrange
        var actions = GiveCi("failed");
        _pane.Agent.Definition = AgentCatalog.Claude;
        _sut.ToggleBox(_pane);

        // Act
        bool all = _sut.BoxKey('s', 0);
        _sut.BoxKey(Sdl.K_ESCAPE, 0); // drops the question, keeps the box
        bool keptOpen = _pane.Agent.BoxExpanded == true && _pane.Agent.CiSending is null;
        _sut.BoxKey(Sdl.K_DOWN, 0);
        _sut.BoxKey(Sdl.K_DOWN, 0); // the second row: SonarCloud, failed
        bool one = _sut.BoxKey('s', 0);

        // Assert
        await Assert.That(all && one && keptOpen).IsTrue();
        await Assert.That(actions.Calls).IsEquivalentTo(
            ["seen", "send 0: test (windows), SonarCloud quality gate", "send 0: SonarCloud quality gate"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task W_asks_to_watch_an_open_PR_and_does_nothing_on_a_merged_one()
    {
        // Arrange
        var open = GiveCi("failed");
        _sut.ToggleBox(_pane);
        bool openTaken = _sut.BoxKey('w', 0);
        _pane.Agent.BoxExpanded = null;
        _pane.Agent.BoxFocused = false;
        var merged = GiveCi("merged");
        _sut.ToggleBox(_pane);

        // Act
        bool mergedTaken = _sut.BoxKey('w', 0);

        // Assert
        await Assert.That(openTaken).IsTrue();
        await Assert.That(open.Calls).Contains("watch");
        await Assert.That(mergedTaken).IsTrue();
        await Assert.That(merged.Calls).DoesNotContain("watch");
    }

    [Test]
    public async Task An_agent_in_the_tab_you_see_is_reported_every_poll()
    {
        // Arrange
        var seen = new List<(string Id, AgentState State)>();
        _sut.AgentSeen = (id, state) => seen.Add((id, state));
        _pane.Agent.Definition = AgentCatalog.ByStatusApp("claude-code");
        Report(_pane, "idle");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(seen).Contains(("claude-code", AgentState.Idle));
    }

    [Test]
    public async Task A_click_on_the_CI_boxs_tab_switches_to_it_and_a_second_click_on_a_row_opens_its_log()
    {
        // Arrange
        var actions = GiveCi("failed");
        _sut.ToggleBox(_pane);
        var hits = _pane.Agent.CiHits;
        hits.PrTab = new RectF(0, 0, 50, 10);
        hits.BaseTab = new RectF(50, 0, 50, 10);
        hits.RowRects[0] = new RectF(0, 20, 100, 10);
        hits.RowRects[1] = new RectF(0, 30, 100, 10);
        _pane.Agent.SetCiSending(new CiSend { Track = _pane.Agent.Ci!, Rows = [], Tab = 0 });

        // Act
        _sut.BoxClick(_pane, 60, 5);
        int tab = AgentCornerBox.CiTab(_pane.Agent, _pane.Agent.Ci!);
        var sending = _pane.Agent.CiSending;
        _sut.BoxClick(_pane, 10, 5);
        _sut.BoxClick(_pane, 10, 35);
        int selected = _pane.Agent.CiRow;
        _sut.BoxClick(_pane, 10, 35);

        // Assert
        await Assert.That(tab).IsEqualTo(1);
        await Assert.That(sending).IsNull();
        await Assert.That(selected).IsEqualTo(1);
        await Assert.That(actions.Calls).IsEquivalentTo(["seen", "log " + _pane.Agent.CiHits.RowValues[1]!.Name], CollectionOrdering.Matching);
        await Assert.That(_pane.Agent.BoxExpanded == true).IsTrue();
    }

    [Test]
    public async Task A_click_on_the_CI_box_outside_its_tabs_and_rows_folds_it()
    {
        // Arrange
        GiveCi("failed");
        _sut.ToggleBox(_pane);

        // Act
        _sut.BoxClick(_pane, 500, 500);

        // Assert
        await Assert.That(_pane.Agent.BoxExpanded == false).IsTrue();
    }

    [Test]
    [Arguments(Sdl.K_ESCAPE, false)]
    [Arguments(Sdl.K_RETURN, false)]
    [Arguments(Sdl.K_TAB, true)]
    [Arguments((uint)'q', true)]
    public async Task The_usage_panel_closes_on_Esc_or_Enter_and_Tab_shows_the_next_period(uint key, bool open)
    {
        // Arrange
        _sut.OpenUsage();

        // Act
        bool took = _sut.OverlayKey(key, 0, T0);

        // Assert
        await Assert.That(took).IsTrue();
        await Assert.That(_sut.OverlayOpen).IsEqualTo(open);
    }

    [Test]
    public async Task S_without_an_agent_in_the_pane_goes_to_the_pane()
    {
        // Arrange
        var actions = GiveCi("failed");
        _pane.Agent.Definition = null;
        _sut.ToggleBox(_pane);

        // Act
        bool taken = _sut.BoxKey('s', 0);

        // Assert
        await Assert.That(taken).IsFalse();
        await Assert.That(actions.Calls).IsEquivalentTo(["seen"], CollectionOrdering.Matching);
        await Assert.That(_pane.Agent.BoxFocused).IsFalse();
    }

    [Test]
    public async Task Enter_on_the_question_sends_once_the_message_is_ready()
    {
        // Arrange
        var actions = GiveCi("failed");
        _pane.Agent.Definition = AgentCatalog.Claude;
        _sut.ToggleBox(_pane);
        _sut.BoxKey('s', 0);

        // Act
        _sut.BoxKey(Sdl.K_RETURN, 0); // still reading: nothing happens
        _pane.Agent.CiSending!.Stage = CiSendStage.Confirm;
        _sut.BoxKey(Sdl.K_RETURN, 0);

        // Assert
        await Assert.That(actions.Calls.Count(c => c == "confirm")).IsEqualTo(1);
    }

    [Test]
    public async Task Another_key_drops_the_question_and_collapsing_the_box_does_too()
    {
        // Arrange
        GiveCi("failed");
        _pane.Agent.Definition = AgentCatalog.Claude;
        _sut.ToggleBox(_pane);
        _sut.BoxKey('s', 0);

        // Act
        bool right = _sut.BoxKey('l', 0);
        bool droppedByKey = _pane.Agent.CiSending is null;
        _sut.BoxKey('h', 0);
        _sut.BoxKey('s', 0);
        _sut.ToggleBox(_pane);

        // Assert
        await Assert.That(right && droppedByKey).IsTrue();
        await Assert.That(AgentCornerBox.CiTab(_pane.Agent, _pane.Agent.Ci!)).IsEqualTo(0);
        await Assert.That(_pane.Agent.CiSending).IsNull();
        await Assert.That(_pane.Agent.BoxExpanded).IsFalse();
    }

    [Test]
    public async Task ExpandBox_shows_hidden_boxes_and_gives_the_box_the_keyboard()
    {
        // Arrange
        GiveCi("failed");
        _sut.ToggleBoxesShown();

        // Act
        _sut.ExpandBox(_pane);

        // Assert
        await Assert.That(_sut.BoxesHidden).IsFalse();
        await Assert.That(_pane.Agent.BoxExpanded).IsTrue();
        await Assert.That(_pane.Agent.BoxFocused).IsTrue();
    }

    [Test]
    public async Task Any_other_key_gives_the_keyboard_back_and_goes_to_the_pane()
    {
        // Arrange
        GiveCi("running");
        _sut.ToggleBox(_pane);

        // Act
        bool taken = _sut.BoxKey('q', 0);
        bool afterwards = _sut.BoxKey(Sdl.K_DOWN, 0);

        // Assert
        await Assert.That(taken).IsFalse();
        await Assert.That(afterwards).IsFalse();
        await Assert.That(_pane.Agent.BoxFocused).IsFalse();
        await Assert.That(_pane.Agent.BoxExpanded).IsTrue();
    }

    [Test]
    public async Task X_stops_following_a_merges_build_and_o_opens_the_build()
    {
        // Arrange
        var actions = GiveCi("main-running");
        _pane.Agent.CiHits.Count = 0;
        _sut.ToggleBox(_pane);

        // Act
        _sut.BoxKey('o', 0);
        _sut.BoxKey('x', 0);

        // Assert
        await Assert.That(actions.Calls).IsEquivalentTo(["seen", "browser https://github.com/you/erikterm/actions/runs/990", "stop"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_click_on_a_tab_switches_to_it_and_a_click_on_the_selected_row_opens_it()
    {
        // Arrange
        var actions = GiveCi("failed");
        _sut.ToggleBox(_pane);
        var hits = _pane.Agent.CiHits;
        hits.PrTab = new RectF(300, 0, 40, 20);
        hits.BaseTab = new RectF(350, 0, 40, 20);
        hits.RowRects[0] = new RectF(300, 100, 200, 20);
        hits.RowRects[1] = new RectF(300, 120, 200, 20);

        // Act
        _sut.BoxClick(_pane, 360, 10);
        int tab = AgentCornerBox.CiTab(_pane.Agent, _pane.Agent.Ci!);
        _sut.BoxClick(_pane, 310, 125);
        int selected = _pane.Agent.CiRow;
        _sut.BoxClick(_pane, 310, 125);

        // Assert
        await Assert.That(tab).IsEqualTo(1);
        await Assert.That(selected).IsEqualTo(1);
        await Assert.That(actions.Calls[^1]).IsEqualTo("log SonarCloud quality gate");
        await Assert.That(_pane.Agent.BoxExpanded).IsTrue();
    }
}
