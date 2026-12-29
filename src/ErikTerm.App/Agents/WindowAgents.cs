using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ipc;
using ErikTerm.App.Native;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// Coding-agent status for one window. Every <see cref="TickMs"/> each pane (all tabs) is polled: the foreground process
/// identifies the agent (re-read only when the process group changes), OSC 7501 records / notifications are
/// picked up when the terminal's signal version moved, and the agent's screen rules run only when the content
/// changed. <see cref="AgentStatusTracker"/> turns that into waiting / working / done / idle; transitions post
/// notifications (the notification bar, the desktop: NotificationCenter via Host/ProcessNotifications.cs) and flash the taskbar.
/// Drawing: tab dots (TabBar), the corner box (<see cref="AgentCornerBox"/>) and the waiting glow (<see cref="AgentGlow"/>), the overview
/// (<see cref="AgentsOverlay{TPane}"/>, which lists every window's agents via Host/ProcessPanes.cs). The taskbar flash is per
/// window; notifications are the process's (Host/ProcessNotifications.cs). Nothing here is saved with the session.
/// <para>
/// Send to Agent…: the palette lists every pane running a coding agent, in every window, teammate pills included; the
/// selection (or, without one, a prompt typed into the palette) goes there as a bracketed paste through the pane's input
/// queue, like <c>erikterm cli send-text</c>. Enter leaves it in the agent's input and jumps there to finish it;
/// Ctrl+Enter also presses Enter there and stays put.
/// </para>
/// TermWindow forwards its hook points here: tick, drawing, keys and mouse of the overview, actions and the IPC switch.
/// </summary>
internal sealed class WindowAgents<TPane>(IAgentWindow<TPane> window, IAgentProcess<TPane> process, Lock gate, WindowAgentSessions? history = null)
    where TPane : class, IAgentPane
{
    private const int TickMs = 400;
    private const int PulseFrameMs = 83;          // ~12 fps, only while a working agent is on screen
    private const ushort AnyModifier = Sdl.KMOD_SHIFT | Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI;

    private readonly TerminalScreenText _screenText = new();
    private readonly AgentsOverlay<TPane> _overlay = new();
    private readonly AgentUsageOverlay _usage = new();
    private readonly AgentUsageSettingsOverlay _profileSettings = new();
    private readonly AgentSessionTracker _sessions = new(AgentSessionLookup.ForThisMachine().Find);
    private readonly AgentModelTracker _models = new((agent, id) => AgentModelUsageCatalog.Process.ReadAsync(agent, id));
    private readonly List<TerminalNotification> _notifyScratch = [];
    private readonly GlowTexture _cornerGlow = new(AgentGlow.FillCorner);
    private readonly GlowTexture _edgeSheen = new(AgentEdgeGlow.FillSheen), _edgeWash = new(AgentEdgeGlow.FillWash);
    private long _tickAt, _pulseAt, _glowAt, _overlayRefreshAt;
    private bool _pulse, _glow, _anyAgents, _windowFocused = true, _wereEnabled = true, _boxesDrawn;
    /// <summary>The pane whose corner box the mouse is on, or -1: that box is solid even over text.</summary>
    private int _hoverBox = -1;

    private static long Now => Environment.TickCount64;

    /// <summary>Some pane runs an agent: the corner may hold a status box.</summary>
    public bool AnyAgents => _anyAgents;

    /// <summary>A pane's agent started a turn (idle, done or unknown to working): Agents/WindowAgentTurns.cs records the files.</summary>
    public Action<TPane>? TurnStarted { get; set; }

    /// <summary>The overview, the Agent Usage panel or the Agent Sessions browser is open.</summary>
    public bool OverlayOpen => _overlay.IsOpen || _usage.IsOpen || _profileSettings.IsOpen || HistoryOpen;

    private bool HistoryOpen => history?.IsOpen == true;

    public void CloseOverlay(long now)
    {
        _overlay.Close(now);
        _usage.Close(now);
        _profileSettings.Close(now);
        history?.Close(now);
    }

    public void OverlayMouseMove(float x, float y, long now)
    {
        if (HistoryOpen) history!.MouseMove(x, y, now);
        else if (_profileSettings.IsOpen) { /* clicks only */ }
        else if (_usage.IsOpen) _usage.MouseMove(x, y);
        else if (_overlay.IsOpen) _overlay.HandleMouseMove(x, y, now);
    }

    public void OverlayMouseDown(float x, float y, long now)
    {
        if (HistoryOpen) history!.MouseDown(x, y, now);
        else if (_profileSettings.IsOpen) { if (!_profileSettings.MouseDown(x, y)) CloseProfileSettings(now); }
        else if (_usage.IsOpen)
        {
            if (_usage.Click(x, y)) window.Redraw(); // By model's title: the next period
            else if (!_usage.MouseDown(x, y)) _usage.Close(now); // inside: shows that part's amounts; outside closes
        }
        else _overlay.HandleMouseDown(x, y, now);
    }

    public void DrawOverlay(DrawList dl, Theme overlayTheme, RectF area, long now)
    {
        _overlay.Draw(dl, overlayTheme, area, now);
        _usage.Draw(dl, overlayTheme, area, now);
        _profileSettings.Draw(dl, overlayTheme, area, now);
        history?.Draw(dl, overlayTheme, area, now);
    }

    /// <summary>Hook from OnTextInput: typed text while the Agent Sessions browser is open goes to its filter.</summary>
    public bool OverlayText(string text, long now)
    {
        if (_profileSettings.IsOpen) return _profileSettings.Text(text);
        if (!HistoryOpen) return false;
        history!.Text(text, now);
        return true;
    }

    // ---- Hooks ------------------------------------------------------------------------------------

    /// <summary>Hook from Tick: polls agents a few times a second and keeps badges in step with focus.</summary>
    public void Tick(long now)
    {
        if (!process.Settings.AgentStatus)
        {
            if (_wereEnabled) Disable(now);
            return;
        }
        _wereEnabled = true;
        if (_overlay.Jump is null) WireOverlay();
        if (window.IsFocused != _windowFocused) FocusChanged(now);
        process.DrainAgentFocusRequests(); // clicked notifications (Host/ProcessPanes.cs)

        if (now >= _tickAt) PollAll(now);
        if (_anyAgents) UpdateBadgeTargets(now);
        Animate(now);
        if (OverlayOpen && now >= _overlayRefreshAt)
        {
            _overlayRefreshAt = now + 500;
            if (_overlay.IsOpen) _overlay.Refresh();
            if (_usage.IsOpen) ShowUsage();
        }
    }

    private void WireOverlay()
    {
        _overlay.Source = process.AgentRows; // every window's agents (Host/ProcessPanes.cs)
        _overlay.Jump = process.JumpToAgentPane;
        _overlay.Answer = Answer;
        _overlay.Automations = process.AutomationLines; // [[automation]]s (Automations/AutomationRunner.cs)
        _overlay.OpenAutomation = process.OpenAutomation;
    }

    private void FocusChanged(long now)
    {
        _windowFocused = window.IsFocused;
        window.Focused.Agent.LastInputAt = now; // focus reports (CSI I / O) make programs redraw
        if (_windowFocused) window.FlashTaskbar(untilFocused: false);
        _tickAt = 0; // seen / unseen right away
    }

    /// <summary>The working pulse's and the waiting glow's next frames.</summary>
    private void Animate(long now)
    {
        if (_pulse && now >= _pulseAt)
        {
            _pulseAt = now + PulseFrameMs;
            window.Redraw();
        }
        if (_glow && now >= _glowAt)
        {
            _glowAt = now + AgentGlow.FrameMs; // the glow breathes at about 30 fps, only while one shows
            window.Redraw();
        }
    }

    private void PollAll(long now)
    {
        _tickAt = now + TickMs;
        window.SyncTabs();
        bool any = false, pulse = false, glow = false;
        bool breathes = window.Theme.AnimationMs > 0;
        int activeTab = window.ActiveTabIndex;
        for (int t = 0; t < window.TabCount; t++)
        {
            if (window.TabLayout(t) is not { } layout) continue;
            bool active = t == activeTab;
            var tabState = AgentState.None;
            var leaves = layout.LeafList;
            for (int i = 0; i < leaves.Count; i++)
            {
                var pane = leaves[i];
                Poll(t, pane, active, now);
                var s = pane.AgentState;
                if (AgentStateText.Urgency(s) > AgentStateText.Urgency(tabState)) tabState = s;
                any |= pane.AgentActive;
                bool inView = active && (window.Zoomed is null || pane == window.Zoomed);
                pulse |= s == AgentState.Working && (inView || window.TabBarShown);
                glow |= breathes && s == AgentState.Waiting && inView;
            }
            window.ShowTabAgentState(t, tabState);
        }
        _anyAgents = any;
        _pulse = pulse;
        _glow = glow;
    }

    /// <summary>Hook from the event loop: wake for the next poll while agents run, or the next pulse frame.</summary>
    public int WakeMs(long now)
    {
        if (!process.Settings.AgentStatus) return int.MaxValue;
        int ms = int.MaxValue;
        if (_pulse) ms = (int)Math.Max(1, _pulseAt - now);
        if (_glow) ms = (int)Math.Min(ms, Math.Max(1, _glowAt - now));
        if (_anyAgents) ms = (int)Math.Min(ms, Math.Max(1, _tickAt - now));
        return ms;
    }

    /// <summary>Hook from IsAnimating: badge fades (the working pulse is a timed wake, not animation).</summary>
    public bool IsAnimating(long now)
    {
        if (_overlay.IsAnimating(now) || _usage.IsAnimating(now) || _profileSettings.IsAnimating(now) || history?.IsAnimating(now) == true) return true;
#pragma warning disable S3267 // IsAnimating runs every frame: no LINQ iterator or closure here.
        foreach (var p in window.Layout.LeafList)
            if (p.Agent.CiAppear.IsAnimating(now)) return true; // a box with only the CI part slides in
        if (!_anyAgents) return false;
        foreach (var p in window.Layout.LeafList)
            if (p.Agent.Pill.IsAnimating(now) || p.Agent.Glow.FadingAt(now)) return true; // the glow fades in and out at the display's rate
#pragma warning restore S3267
        return false;
    }

    /// <summary>Hook from DrawOverlays, above the panes: the corner boxes of the visible panes.</summary>
    public void DrawBadges(DrawList dl, long now)
    {
        bool agents = _anyAgents && process.Settings.AgentStatus;
        if (!agents && !AnyCiBox())
        {
            if (_boxesDrawn) ForgetBoxes();
            return;
        }
        _boxesDrawn = true;
        bool hidden = BoxesHidden;
        foreach (var pane in window.VisiblePanes())
        {
            var a = pane.Agent;
            a.BoxRect = default;
            if (a.BoxFocused && !ReferenceEquals(pane, window.Focused)) a.BoxFocused = false; // the keyboard went to another pane
            bool agentBox = agents && (a.Active || a.Pill.Value(now) > 0.002f);
            if (!agentBox && (a.Ci is null || a.CiAppear.Value(now) <= 0.002f)) continue;
            var r = pane.AgentBounds(now);
            DrawBox(dl, pane, r, hidden, now);
        }
    }

    /// <summary>A pane's corner box as drawn this frame: its shape, the text box and its surface.</summary>
    private readonly record struct BoxGeometry(AgentBoxShape Shape, RectF Box, BoxSurface Surface);

    private BoxGeometry Geometry(DrawList dl, TPane pane, RectF r, bool hidden, long now)
    {
        var a = pane.Agent;
        var th = window.Theme;
        var shape = AgentCornerBox.ShapeFor(hidden, AgentCornerBox.IsExpanded(a.BoxExpanded, process.Settings.AgentStatusBox), r, th);
        var area = window.PaneArea;
        var box = AgentCornerBox.Bounds(dl, th, a, r, shape, now);
        var surface = box.W > 0 ? AgentCornerBox.Surface(box, r, in area) : default;
        return new BoxGeometry(shape, box, surface);
    }

    /// <summary>
    /// Hook from DrawPanes, before the panes: each waiting pane's glow, under the cells so the text stays on top. In
    /// the corner behind the box (agent_waiting_glow = "corner"), or all round the pane (<see cref="AgentEdgeGlow"/>).
    /// Dithered textures, drawn pixel for pixel and tinted.
    /// </summary>
    public void DrawGlows(DrawList dl, long now)
    {
        if (!_anyAgents || !process.Settings.AgentStatus) return;
        var th = window.Theme;
        bool edge = EdgeGlow, hidden = BoxesHidden;
        float low = edge ? AgentEdgeGlow.Low : AgentGlow.Low;
        var area = window.PaneArea;
        foreach (var pane in window.VisiblePanes())
        {
            var a = pane.Agent;
            var look = AgentGlow.Step(ref a.Glow, a.State == AgentState.Waiting, now, th.AnimationMs, low, wave: edge);
            if (look.Gone) continue;
            var r = pane.AgentBounds(now);
            if (edge) DrawEdgeGlow(dl, AgentEdgeGlow.DepthFor(r, AgentEdgeGlow.Outer(r, in area)), AgentEdgeGlow.Outer(r, in area, behindBars: true), in look);
            else DrawCornerGlow(dl, r, Geometry(dl, pane, r, hidden, now).Surface.Rect, AgentEdgeGlow.Outer(r, in area), look.Sheen);
        }
    }

    /// <summary>
    /// The corner glow: its texture centred on the box's current surface, pixel for pixel, clipped to what the pane
    /// owns (its half of a split's gap).
    /// </summary>
    private void DrawCornerGlow(DrawList dl, RectF r, RectF surface, RectF outer, float glow)
    {
        var th = window.Theme;
        var at = AgentGlow.Place(surface, r, th);
        nint texture = _cornerGlow.Get(dl.Renderer, (int)at.W, (int)at.H);
        dl.PushClip(outer);
        dl.Image(texture, new QuadCorners(at.X, at.Y, at.Right, at.Bottom), new QuadUv(0, 0, 1, 1), th.Danger,
            AgentGlow.CornerPeak * glow, Sdl.SCALEMODE_NEAREST);
        dl.PopClip();
    }

    private bool EdgeGlow => process.Settings.AgentWaitingGlow == ErikTerm.Config.AgentWaitingGlow.Edge;

    /// <summary>
    /// The edge glow: all round what the pane owns, behind any notification bar, the wash (built at rest for depth
    /// <paramref name="d"/>, the same with or without a bar, drawn at the spread) and the sheen over it, each a 9-slice
    /// of one texture.
    /// </summary>
    private void DrawEdgeGlow(DrawList dl, int d, RectF outer, in GlowLook look)
    {
        var th = window.Theme;
        int sheen = Math.Max(4, (int)MathF.Round(d * AgentGlow.SheenWidth));
        int ws = AgentEdgeGlow.TextureSize(d), ss = AgentEdgeGlow.TextureSize(sheen);
        AgentEdgeGlow.Draw(dl, _edgeWash.Get(dl.Renderer, ws, ws), outer, (int)MathF.Round(d * look.Spread), d,
            AgentGlow.WashColor(th), AgentGlow.WashPeak * look.Wash);
        AgentEdgeGlow.Draw(dl, _edgeSheen.Get(dl.Renderer, ss, ss), outer, sheen, sheen, th.Danger, AgentGlow.SheenPeak * look.Sheen);
    }

    /// <summary>Frees the glows' textures: the window's renderer is about to go.</summary>
    public void ReleaseTextures()
    {
        _cornerGlow.Dispose();
        _edgeSheen.Dispose();
        _edgeWash.Dispose();
    }

    /// <summary>
    /// The corner box of one pane (<paramref name="r"/>, animating), red while its agent waits and fading back with the
    /// glow behind it (<see cref="DrawGlows"/>).
    /// </summary>
    private void DrawBox(DrawList dl, TPane pane, RectF r, bool hidden, long now)
    {
        var a = pane.Agent;
        var th = window.Theme;
        var (shape, box, surface) = Geometry(dl, pane, r, hidden, now);
        if (box.W <= 0) return;
        a.BoxRect = surface.Rect; // clicks and hover take the padding part too
        bool covers;
        lock (gate)
        {
            var t = pane.Term;
            var cells = AgentCornerBox.CellsUnder(box, r, dl.Fonts.CellWidth, dl.Fonts.CellHeight, t.Columns, t.Rows);
            covers = AgentCornerBox.CoversText(t, in cells);
        }
        // Red while its agent waits (fading with the glow, DrawGlows), or while its CI failed (no glow then).
        float red = MathF.Max(a.Glow.Red, AgentCornerBox.CiShown(a) is { } ci && AgentCornerBox.CiPart(a, ci, !AgentCornerBox.AgentShown(a, now)) is { Red: true } ? 1 : 0);
        var frame = new AgentCornerBox.BoxFrame(box, surface, shape, 1, red, window.IsFocused ? RingSpinner.Clock(now, th.AnimationMs) : 0, covers);
        AgentCornerBox.Draw(dl, th, a, frame, now);
    }

    /// <summary>No box is drawn any more (agent_status off, or no agents left): none can be clicked.</summary>
    private void ForgetBoxes()
    {
        _boxesDrawn = false;
        _hoverBox = -1;
        foreach (var pane in window.VisiblePanes()) pane.Agent.BoxRect = default;
    }

    // ---- The corner box ---------------------------------------------------------------------------

    /// <summary>A visible pane has a CI part to show (WindowFeatures/WindowCi.cs), even without an agent.</summary>
    private bool AnyCiBox()
    {
#pragma warning disable S3267 // per frame: no LINQ
        foreach (var pane in window.VisiblePanes())
            if (pane.Agent.Ci is not null) return true;
#pragma warning restore S3267
        return false;
    }

    /// <summary>The boxes are hidden: by Show or Hide this session, else by agent_status_box.</summary>
    public bool BoxesHidden => AgentCornerBox.IsHidden(process.AgentBoxesHidden, process.Settings.AgentStatusBox);

    /// <summary>The visible pane whose box is at (x, y), or null.</summary>
    public TPane? BoxAt(float x, float y)
    {
        foreach (var pane in window.VisiblePanes())
            if (pane.Agent.BoxRect.W > 0 && pane.Agent.BoxRect.Contains(x, y)) return pane;
        return null;
    }

    /// <summary>Hook from OnMouseMove: true while the mouse is on a box (a button: a click folds or unfolds it).</summary>
    public bool BoxMouseMove(float x, float y)
    {
        int over = BoxAt(x, y)?.Id ?? -1;
        if (over != _hoverBox)
        {
            _hoverBox = over;
            window.Redraw();
        }
        return over >= 0;
    }

    /// <summary>
    /// ToggleAgentStatus, or a click on the box: expands or collapses the pane's box (and shows the boxes if hidden). An
    /// expanded box with a CI part takes the keyboard (<see cref="BoxKey"/>) until Esc.
    /// </summary>
    public void ToggleBox(TPane pane)
    {
        var a = pane.Agent;
        if (BoxesHidden)
        {
            process.AgentBoxesHidden = false;
            a.BoxExpanded = true;
        }
        else a.BoxExpanded = !AgentCornerBox.IsExpanded(a.BoxExpanded, process.Settings.AgentStatusBox);
        bool expanded = a.BoxExpanded == true;
        if (!expanded && a.CiSending is not null) a.SetCiSending(null);
        a.BoxFocused = expanded && AgentCornerBox.CiShown(a) is not null && ReferenceEquals(pane, window.Focused);
        if (expanded && AgentCornerBox.CiShown(a) is { } t)
        {
            t.Actions?.Seen(t);
            a.CiRow = -1;
        }
        window.Redraw();
    }

    /// <summary>
    /// Opens the pane's box with the keyboard on it (showing the boxes if hidden): for the CI part's send from the palette
    /// or a toast (WindowFeatures/WindowCi.cs), whose question shows there.
    /// </summary>
    public void ExpandBox(TPane pane)
    {
        var a = pane.Agent;
        if (BoxesHidden) process.AgentBoxesHidden = false;
        a.BoxExpanded = true;
        a.BoxFocused = AgentCornerBox.CiShown(a) is not null && ReferenceEquals(pane, window.Focused);
        if (AgentCornerBox.CiShown(a) is { } t) t.Actions?.Seen(t);
        window.Redraw();
    }

    /// <summary>
    /// A click on the box: on an expanded CI box's tab, that tab; on one of its rows, selects it (the selected one opens
    /// its log); on the models' "+2 more" or "show fewer", shows every model or the first few; elsewhere folds or unfolds the box.
    /// </summary>
    public void BoxClick(TPane pane, float x, float y)
    {
        var a = pane.Agent;
        if (a.ModelMoreRect.W > 0 && a.ModelMoreRect.Contains(x, y))
        {
            a.ModelsUnfolded = !a.ModelsUnfolded;
            a.RefreshModelText();
            window.Redraw();
            return;
        }
        if (a.BoxExpanded == true && AgentCornerBox.CiShown(a) is { } t && CiBoxClick(pane, t, x, y)) return;
        ToggleBox(pane);
    }

    /// <summary>A click on an expanded CI box's tab or row (<see cref="BoxClick"/>); false when it hit neither.</summary>
    private bool CiBoxClick(TPane pane, CiTrack t, float x, float y)
    {
        var a = pane.Agent;
        if (a.CiHits.TabAt(x, y) is >= 0 and var tab)
        {
            if (a.CiSending is not null) a.SetCiSending(null);
            SetCiTab(a, t, tab);
            a.BoxFocused = ReferenceEquals(pane, window.Focused);
            return true;
        }
        if (a.CiHits.RowAt(x, y) is >= 0 and var row)
        {
            if (row == a.CiRow && a.CiHits.RowValues[row] is { } picked) t.Actions?.OpenLog(t, picked);
            a.CiRow = row;
            a.BoxFocused = ReferenceEquals(pane, window.Focused);
            window.Redraw();
            return true;
        }
        return false;
    }

    private void SetCiTab(AgentPane a, CiTrack t, int tab)
    {
        if (AgentCornerBox.CiTab(a, t) != tab) a.CiRow = -1;
        a.CiTab = tab;
        window.Redraw();
    }

    /// <summary>
    /// Keys for the focused pane's expanded CI box while it has the keyboard: ←/→ or h/l switch tabs, 1/2 jump to one,
    /// ↑/↓ (or k/j) move through the rows, Enter opens the selected row's log (in a split, or the browser), o the browser,
    /// x stops following a merge's build, Esc collapses the box. Any other key gives the keyboard back to the pane and
    /// goes to it.
    /// </summary>
    public bool BoxKey(uint key, ushort mod)
    {
        var pane = window.Focused;
        var a = pane.Agent;
        if (!a.BoxFocused) return false;
        if (a.BoxExpanded != true || AgentCornerBox.CiShown(a) is not { } t || (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI)) != 0)
        {
            a.BoxFocused = false;
            return false;
        }
        if (a.CiSending is not null && SendKey(a, t, key))
        {
            window.Redraw();
            return Swallow();
        }
        if (!NavigateKey(a, t, key) && !ActionKey(a, t, key))
        {
            a.BoxFocused = false;
            window.Redraw();
            return false;
        }
        window.Redraw();
        return Swallow();
    }

    /// <summary>
    /// The send question (<see cref="AgentPane.CiSending"/>): Enter sends once the message is ready, Esc drops it and
    /// keeps the box. Any other key drops it too and then does what it does in the box.
    /// </summary>
    private static bool SendKey(AgentPane a, CiTrack t, uint key)
    {
        switch (key)
        {
            case Sdl.K_RETURN or Sdl.K_KP_ENTER:
                if (a.CiSending is { Stage: CiSendStage.Confirm }) t.Actions?.ConfirmSend(t, a);
                return true;
            case Sdl.K_ESCAPE:
                a.SetCiSending(null);
                return true;
            default:
                a.SetCiSending(null);
                return false;
        }
    }

    /// <summary>The row above <paramref name="row"/>, wrapping to the last; -1 when there are none.</summary>
    internal static int PreviousRow(int row, int rows)
    {
        if (rows == 0) return -1;
        return row <= 0 ? rows - 1 : row - 1;
    }

    /// <summary>Tabs and rows: ←/→ h/l, 1/2, ↑/↓ k/j.</summary>
    private bool NavigateKey(AgentPane a, CiTrack t, uint key)
    {
        int rows = a.CiHits.Count;
        switch (key)
        {
            case Sdl.K_LEFT or 'h': SetCiTab(a, t, 0); return true;
            case Sdl.K_RIGHT or 'l': SetCiTab(a, t, 1); return true;
            case '1' or '2': SetCiTab(a, t, (int)(key - '1')); return true;
            case Sdl.K_UP or 'k': a.CiRow = PreviousRow(a.CiRow, rows); return true;
            case Sdl.K_DOWN or 'j': a.CiRow = rows == 0 ? -1 : (a.CiRow + 1) % rows; return true;
            default: return false;
        }
    }

    /// <summary>
    /// Enter (the selected row's log, else the build's or the PR), o (the browser), s (the failures to the pane's agent),
    /// w (watch until merged, or stop), x (stop following), Esc.
    /// </summary>
    private static bool ActionKey(AgentPane a, CiTrack t, uint key)
    {
        int tab = AgentCornerBox.CiTab(a, t);
        var row = a.CiRow >= 0 && a.CiRow < a.CiHits.Count ? a.CiHits.RowValues[a.CiRow] : null;
        switch (key)
        {
            case Sdl.K_RETURN or Sdl.K_KP_ENTER:
                OpenRow(t, tab, row);
                return true;
            case 'o':
                t.Actions?.OpenBrowser(t, row?.Url ?? (tab == 1 ? t.Base?.Url : null) ?? t.Pr?.Url);
                return true;
            case 's':
                return SendFailures(a, t, tab, row);
            case 'w':
                if (t.Watch is not null || t.Phase == CiPhase.Open) t.Actions?.ToggleWatch(t, a);
                return true;
            case 'x':
                if (!t.Following) return true;
                t.Actions?.StopFollowing(t);
                a.BoxFocused = false;
                return true;
            case Sdl.K_ESCAPE:
                a.BoxExpanded = false;
                a.BoxFocused = false;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Enter: the row's log, else the base tab's build, else the PR in the browser.</summary>
    private static void OpenRow(CiTrack t, int tab, CiRow? row)
    {
        var target = row ?? (tab == 1 && t.Base is { } b ? new CiRow(b.Title, b.Mark, RunId: b.RunId, Url: b.Url) : null);
        if (target is not null) t.Actions?.OpenLog(t, target);
        else t.Actions?.OpenBrowser(t, t.Pr?.Url);
    }

    /// <summary>s: the tab's failures (or the selected failed row) to the pane's agent; without an agent s isn't the box's.</summary>
    private static bool SendFailures(AgentPane a, CiTrack t, int tab, CiRow? row)
    {
        if (a.Definition is null) return false;
        var failed = CiFailures.Rows(t, tab, row);
        if (failed.Count > 0) t.Actions?.SendFailures(t, a, failed, tab);
        return true;
    }

    private bool Swallow()
    {
        window.SuppressText = true;
        return true;
    }

    /// <summary>ToggleAgentStatusShown: hides or shows every pane's box, in every window, until erikterm quits.</summary>
    public void ToggleBoxesShown()
    {
        process.AgentBoxesHidden = !BoxesHidden;
        window.Redraw();
    }

    /// <summary>Hook from RefreshTabTitles: an agent's name (and the task it put in the title) instead of "claude".</summary>
    public string TabLabel(TPane pane, string label)
    {
        if (!process.Settings.AgentStatus || pane.Agent.Definition is not { } def) return label;
        return AgentPane.TitleTask(pane.Term.Title, def) is { } task ? $"{def.Name}: {task}" : def.Name;
    }

    // ---- Polling ----------------------------------------------------------------------------------

    /// <summary>A coding agent runs in a pane of the tab you see, every poll: the status line and skill offers (Agents/WindowStatusLines.cs, WindowSkills.cs).</summary>
    public Action<AgentSighting>? AgentSeen { get; set; }

    /// <summary>Numbers each start of an agent in the pane, and reports the ones in the tab you see.</summary>
    private void Sighted(AgentPane a, AgentDefinition? def, bool activeTab)
    {
        if (def?.Id != a.RunOf)
        {
            a.RunOf = def?.Id;
            if (def is not null) a.Run = OfferTurns.Process.NextRun();
        }
        if (activeTab && def is not null) AgentSeen?.Invoke(new AgentSighting(def.Id, a.State, a.Run, a.AgentInFront));
    }

    private void Poll(int tabIndex, TPane pane, bool activeTab, long now)
    {
        var a = pane.Agent;
        if (pane.Exited) // kept open (exit_behavior): what its program was still doing is over
            lock (gate) pane.Term.ClearProgramStatus(transientOnly: true);
        Identify(pane, a, now);
        var def = a.Definition;
        bool signals;
        lock (gate) signals = ReadTerminalChanges(pane.Term, a, def, now);

        if (signals && _notifyScratch.Count > 0)
        {
            foreach (var n in _notifyScratch) OnTerminalNotification(tabIndex, pane, activeTab, n, now);
            _notifyScratch.Clear();
        }

        bool seen = activeTab && pane == window.Focused && window.IsFocused;
        var obs = new AgentObservation(def is not null, a.Heuristic, a.TitleState, a.LastOutputAt, a.LastInputAt, seen);
        var transition = a.Tracker.Update(obs, now);
        if (transition is { } t) OnTransition(tabIndex, pane, t, seen, now);
        Sighted(a, def, activeTab);
        _sessions.Poll(a, transition is not null, now); // the session id for "Resume N agents", when the status line doesn't say
        if (_models.Poll(a, transition is not null, now)) ModelsChanged(a);
    }

    /// <summary>The pane's use per model or the status line's total changed: the box's lines and the ledger's per-model days follow.</summary>
    private void ModelsChanged(AgentPane a)
    {
        a.RefreshModelText();
        if (a.Models is not null && a.Definition?.Id is { } agent) process.Usage.RecordModels(a.SessionId, agent, a.ModelCostList, Now);
        window.Redraw();
    }

    /// <summary>Picks up what changed on the terminal since the last poll (under the terminal lock). True when agent signals arrived.</summary>
    private bool ReadTerminalChanges(Terminal term, AgentPane a, AgentDefinition? def, long now)
    {
        bool signals = false;
        term.ProgramStatusEnabled = true; // answer OSC 7501 probes (off while agent_status = false)
        if (term.Columns != a.Cols || term.Rows != a.Rows)
        {
            (a.Cols, a.Rows) = (term.Columns, term.Rows);
            a.LastInputAt = now; // the redraw a resize asks for isn't work
        }
        if (term.ContentVersion != a.ContentVersion)
        {
            a.ContentVersion = term.ContentVersion;
            a.LastOutputAt = now;
            if (def is not null && def.Rules.Length > 0) ClassifyScreen(term, a, def, now);
        }
        if (!ReferenceEquals(term.Title, a.Title))
        {
            a.Title = term.Title;
            a.TitleState = def is null ? AgentState.None : AgentTitle.Parse(term.Title);
        }
        if (term.AgentSignalVersion != a.SignalVersion)
        {
            a.SignalVersion = term.AgentSignalVersion;
            signals = true;
            ReadProgramStatus(term, a, now);
            term.DrainNotifications(_notifyScratch);
        }
        if (term.BellCount != a.BellCount)
        {
            // Claude Code's "terminal_bell" channel: a bell from an agent means it wants you.
            if (def is not null && a.BellCount >= 0) a.Tracker.Report(new AgentReport(AgentState.Waiting, AgentSource.Notification, now, "rang the bell"));
            a.BellCount = term.BellCount;
        }
        return signals;
    }

    private void ClassifyScreen(Terminal term, AgentPane a, AgentDefinition def, long now)
    {
        _screenText.Attach(term);
        var rule = ScreenClassifier.Classify(def.Rules, _screenText);
        a.Heuristic = rule is null ? default : new AgentReport(rule.State, AgentSource.Heuristic, now, rule.Message, rule.Kind);
    }

    /// <summary>
    /// SendAgentNewline (Shift+Enter): ESC CR to a coding agent that reads it as a newline while the kitty keyboard
    /// protocol is off (KeyEncoder.ShiftEnterForAgent); otherwise the key goes to the program as if it weren't bound.
    /// </summary>
    public void SendNewline(uint key, ushort mod)
    {
        var pane = window.Focused;
        KittyKeyboardModes kitty;
        lock (gate) kitty = pane.Term.KeyboardFlags;
        // agent_status off: Definition stays null, so identify the agent here (one /proc read per key press).
        var agent = pane.Agent.Definition ?? pane.IdentifyForeground();
        if (KeyEncoder.ShiftEnterForAgent(agent?.Id, kitty) is { } seq)
        {
            window.SendInput(pane, seq);
            if (key != 0) window.BroadcastKey(key, mod); // the other panes get the plain key (Windowing/WindowBroadcast.cs)
        }
        else if (key != 0) window.SendKey(key, mod); // Windowing/KeyInputRouter.cs
    }

    /// <summary>Which agent runs in the pane; /proc is read again only when the foreground process group changes (and briefly after).</summary>
    private void Identify(TPane pane, AgentPane a, long now)
    {
        int pgid = pane.ForegroundProcessGroup();
        if (pgid != a.Pgid) { a.Pgid = pgid; a.IdentifiedAt = now; }
        else if (now - a.IdentifiedAt > 3000) return; // settled: an exec'd wrapper or process.title change shows up within 3 s
        var def = pane.IdentifyForeground();
        a.AgentInFront = def is not null; // not just its OSC 7501 records, which also come through ssh
        if (def is null)
            lock (gate)
                foreach (var r in pane.Term.ProgramStatus) { def = AgentCatalog.ByStatusApp(r.App); if (def is not null) break; }
        if (def == a.Definition) return;
        if (a.Definition is not null && def is null)
        {
            // The agent left the foreground: its in-flight records can't be true any more.
            lock (gate) pane.Term.ClearProgramStatus(transientOnly: true);
            a.Tracker.Reset(now);
            a.Heuristic = default;
            a.Usage = null;
            AgentSessionTracker.Forget(a);
            AgentModelTracker.Forget(a);
            a.RefreshModelText();
        }
        a.Definition = def;
        a.ContentVersion = -1; // classify the screen with the new rules
        a.Title = null;
        a.PillText = "";
        window.Redraw();
    }

    /// <summary>OSC 7501 records → one report: a blocked record (any id) first, else the main record, else a working one.</summary>
    private static void ReadProgramStatus(Terminal term, AgentPane a, long now)
    {
        ProgramStatusRecord? pick = null;
        foreach (var r in term.ProgramStatus)
        {
            if (r.State == ProgramState.Blocked) { pick = r; break; }
            if (r.Id.Length == 0) pick = r;
            else if (pick is null || pick.Id.Length > 0 && r.State == ProgramState.Working) pick = r;
        }
        if (pick is null) { a.Tracker.ClearProgramStatus(); return; }
        a.Definition ??= AgentCatalog.ByStatusApp(pick.App);
        var state = pick.State switch
        {
            ProgramState.Working => AgentState.Working,
            ProgramState.Blocked => AgentState.Waiting,
            ProgramState.Done or ProgramState.Error => AgentState.Done,
            _ => AgentState.Idle,
        };
        string? msg = pick.Message;
        if (pick.State == ProgramState.Error) msg = "error" + (pick.Message is { } m ? ": " + m : "");
        a.Tracker.Report(new AgentReport(state, AgentSource.Osc7501, now, msg, pick.Kind, pick.Progress));
    }

    private void UpdateBadgeTargets(long now)
    {
        float ms = process.Settings.AnimationDurationMs * 1.6f;
        foreach (var pane in window.Layout.LeafList) UpdateBadgeTarget(pane, ms, now);
    }

    private static void UpdateBadgeTarget(TPane pane, float ms, long now)
    {
        var a = pane.Agent;
        var s = a.State;
        float pill = s == AgentState.None ? 0 : 1; // the box shows while there is an agent, idle and focused included: its amount stays in view
#pragma warning disable S1244 // Target only ever holds the 0 or 1 set here, so exact comparison is the point.
        if (a.Pill.Target != pill) a.Pill.Set(pill, now, pill > 0 ? ms * 0.8f : ms * 2.5f);
#pragma warning restore S1244
        if (s != AgentState.None) a.RefreshText();
    }

    private void Disable(long now)
    {
        _wereEnabled = false;
        _anyAgents = _pulse = _glow = false;
        for (int t = 0; t < window.TabCount; t++)
        {
            window.ClearTabAgentState(t);
            if (window.TabLayout(t) is not { } layout) continue;
            foreach (var p in layout.LeafList)
            {
                p.Agent.Tracker.Reset(now);
                p.Agent.Definition = null;
                lock (gate) { p.Term.ProgramStatusEnabled = false; p.Term.ClearProgramStatus(transientOnly: false); }
                p.Agent.Pgid = -2;
                p.Agent.Pill.Snap(0);
                p.Agent.Glow = default;
            }
        }
        CloseOverlay(now);
        window.Redraw();
    }

    // ---- Transitions & notifications --------------------------------------------------------------

    private void OnTransition(int tabIndex, TPane pane, AgentTransition t, bool seen, long now)
    {
        var a = pane.Agent;
        a.RefreshText();
        window.Redraw();
        if (AgentTurnRules.StartsTurn(t)) TurnStarted?.Invoke(pane);
        if (t.From == AgentState.Waiting && t.To != AgentState.Waiting) process.Notifications.ResolveWaiting(pane.Id); // answered
        if (seen || a.InHandoverQuiet(now) || a.Automation is not null) return; // an automation's run says it itself
        if (t.To is not (AgentState.Waiting or AgentState.Done)) return;
        if (t.From == AgentState.Waiting && t.To == AgentState.Done) return; // answered elsewhere: nothing new to say

        string who = pane.Teammate is { } tm ? $"{a.Name} ({tm.Name})" : a.Name; // an agent-team teammate (Teammates/WindowTeammates.cs)
        string status = t.To == AgentState.Waiting ? AgentStateText.Describe(t.To, t.Kind) : "finished";
        var priority = t.To == AgentState.Waiting ? NotificationPriority.Waiting : NotificationPriority.Normal;
        Deliver(tabIndex, pane, new PaneNotification(NotificationSource.Agent, priority, a.Name, $"{who} {status}", t.Message ?? "", t.To,
            pane.Teammate?.Name ?? a.Name, status), seen, now);
    }

    /// <summary>A program asked for a desktop notification (OSC 9 / 777 / 99).</summary>
    private void OnTerminalNotification(int tabIndex, TPane pane, bool activeTab, TerminalNotification n, long now)
    {
        var a = pane.Agent;
        if (process.Settings.AgentStatus && a.Definition is not null)
        {
            // An agent's notification means it wants the user; the transition notifies (with this text).
            a.Tracker.Report(new AgentReport(AgentState.Waiting, AgentSource.Notification, now, n.Body));
            return;
        }
        bool seen = activeTab && pane == window.Focused && window.IsFocused;
        string app = pane.ForegroundName ?? "";
        Deliver(tabIndex, pane, new PaneNotification(NotificationSource.Program, NotificationPriority.Normal, app, n.Title ?? "", n.Body), // untitled: the body is the title
            seen, now);
    }

    /// <summary>
    /// Everything goes through the process's NotificationCenter (Host/ProcessNotifications.cs), which records it for the bar and
    /// the panel and decides on the desktop; a toast only when the bar is off. Urgent + unfocused: the taskbar flashes.
    /// </summary>
    public void Deliver(int tabIndex, TPane pane, in PaneNotification notification, bool seen, long now)
    {
        var (source, priority, app, title, body, state, who, status) = notification;
        bool urgent = priority == NotificationPriority.Waiting;
        var request = new NotificationRequest(pane.Id, source, priority, app, title, body, window.Id, window.TabCount > 1 ? $"Tab {tabIndex + 1}" : "",
            PaneDirName(pane), state, Sender(tabIndex, pane, who, status));
        var route = process.Notifications.Post(request, new NotificationContext(seen, process.AnyWindowFocused, now));
        if (route == NotificationRoutes.None) return;
        if ((route & NotificationRoutes.Toast) != 0) // in the window you're in
            window.ToastInFocusedWindow(urgent ? ToastKind.Error : ToastKind.Success, title.Length > 0 ? title : body, title.Length > 0 && body.Length > 0 ? body : request.Place);
        if (urgent && !window.IsFocused && process.Settings.AgentUrgency) window.FlashTaskbar(untilFocused: true);
        window.Redraw();
    }

    /// <summary>Who posts and where the pane sits: the panel groups by it, also once the pane has closed.</summary>
    private NotificationSender Sender(int tabIndex, TPane pane, string who, string status)
    {
        int paneNumber = tabIndex >= 0 && tabIndex < window.TabCount ? window.TabLayout(tabIndex).LeafList.IndexOf(pane) + 1 : 0;
        return new NotificationSender(who, status, pane.Teammate is not null, pane.Teammate?.LeadId ?? 0, tabIndex + 1, paneNumber);
    }

    // ---- Navigation -------------------------------------------------------------------------------

    /// <summary>Shows <paramref name="pane"/> if it is in this window (its tab, unzoomed, focused); false when it isn't.</summary>
    public bool JumpToPane(TPane pane)
    {
        window.SyncTabs();
        for (int i = 0; i < window.TabCount; i++)
        {
            if (!window.TabLayout(i).Contains(pane)) continue;
            if (i != window.ActiveTabIndex) window.ActivateTab(i);
            if (window.Zoomed is not null && window.Zoomed != pane) window.SetZoom(null);
            window.Focus(pane);
            _tickAt = 0;
            window.Redraw();
            return true;
        }
        return false;
    }

    /// <summary>Hook from Execute: AgentsOverview.</summary>
    public void OpenOverview()
    {
        long now = Now;
        window.CloseOverlaysForAgents(now);
        _tickAt = 0;
        Tick(now);
        _overlay.Open(window.Theme, now);
        _overlayRefreshAt = now + 500;
    }

    /// <summary>Hook from Execute: AgentUsage. Its own key closes it again.</summary>
    public void OpenUsage()
    {
        long now = Now;
        if (_usage.IsOpen) { _usage.Close(now); return; }
        window.CloseOverlaysForAgents(now);
        _overlay.Close(now);
        process.Usage.RefreshIndex(DateOnly.FromDateTime(process.Usage.Clock().DateTime));
        _usage.Open(window.Theme, UsageView(), now);
        _overlayRefreshAt = now + 500;
    }

    /// <summary>
    /// New numbers for the open Agent Usage panel (about twice a second): the session files are read again now and then, and
    /// a redraw follows when what they hold changed or while it is being read ("updating" has moving dots).
    /// </summary>
    private void ShowUsage()
    {
        var book = process.Usage;
        bool updating = book.Updating;
        book.RefreshIndex(DateOnly.FromDateTime(book.Clock().DateTime));
        _usage.Show(UsageView());
        if (updating || book.Updating || book.Index?.Snapshot?.Version != _usageSeen)
        {
            _usageSeen = book.Index?.Snapshot?.Version;
            window.Redraw();
        }
    }

    private long? _usageSeen;

    /// <summary>Hook from Execute: AgentSessions. Its own key closes it again.</summary>
    public void OpenSessions()
    {
        if (history is null) return;
        long now = Now;
        if (history.IsOpen) { history.Close(now); return; }
        window.CloseOverlaysForAgents(now);
        _overlay.Close(now);
        _usage.Close(now);
        var rows = process.AgentRows();
        history.JumpToOpen = id =>
        {
            var row = process.AgentRows().FirstOrDefault(r => r.Pane.Agent.SessionId == id);
            if (row is null) return false;
            process.JumpToAgentPane(row.Pane);
            return true;
        };
        var ledger = process.Usage.Ledger;
        history.Open(window.Focused.KnownDirectory, rows.Select(r => r.Pane.Agent.SessionId).OfType<string>(), ledger.Session, now);
    }

    /// <summary>Hook from Execute: AgentUsageSettings. Its own key closes it again.</summary>
    public void OpenUsageSettings()
    {
        long now = Now;
        if (_profileSettings.IsOpen) { CloseProfileSettings(now); return; }
        OpenProfileSettings(now);
    }

    /// <summary>Agent Usage Settings over everything else: every profile seen, the ones Agent Usage colours first, in its order.</summary>
    private void OpenProfileSettings(long now)
    {
        var book = process.Usage;
        book.Profiles.Reload();
        _reopenUsage = _usage.IsOpen;
        window.CloseOverlaysForAgents(now);
        _overlay.Close(now);
        _usage.Close(now);
        history?.Close(now);
        var shown = AgentUsageOverlay.ProfilesOf(UsageView());
        var seen = book.Ledger.KnownProfiles();
        seen.UnionWith(book.Limits.Profiles());
        seen.UnionWith(book.Profiles.Configured);
        foreach (var r in process.AgentRows()) if (r.Usage is { } u) seen.Add(u.Profile);
        var rest = seen.Where(p => !shown.Contains(p)).ToList();
        rest.Sort(AgentProfile.Compare);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var rows = shown.Concat(rest).Select(p => AgentUsageSettingsOverlay.RowFor(book.Profiles, p, home)).ToList();
        _profileSettings.Changed = row =>
        {
            string? error = book.Profiles.Set(row.Profile, row.Name, row.Color);
            if (_usage.IsOpen) _usage.Show(UsageView());
            window.Redraw();
            return error;
        };
        _profileSettings.Open(window.Theme, rows, now);
        window.SuppressText = false;
        window.Redraw();
    }

    private bool _reopenUsage;

    /// <summary>Closes the settings; opened from Agent Usage, back to it (with the new names and colours).</summary>
    private void CloseProfileSettings(long now)
    {
        _profileSettings.Close(now);
        if (_reopenUsage) _usage.Open(window.Theme, UsageView(), now);
        _reopenUsage = false;
        window.Redraw();
    }

    /// <summary>What the Agent Usage panel shows: every window's agents, the days' and months' totals and the usage windows.</summary>
    private AgentUsageView UsageView()
    {
        var book = process.Usage;
        var at = book.Clock();
        var today = DateOnly.FromDateTime(at.DateTime);
        // Only as many as fit are shown: the one the panel was opened from is never left out.
        var agents = AgentRows.HereFirst(process.AgentRows(), window.Focused, window.Id).Select(r => new AgentUsageLine(r.Title, r.Where, r.Usage)).ToList();
        var ledger = book.Shown(today); // from the agents' session files where they hold everything (Agents/UsageIndexService.cs)
        // A bar per day of the month (Tab), else the last seven; each day's split by profile for whichever is shown.
        int barCount = Math.Max(7, today.Day);
        var perDay = new List<AgentUsageDay>(barCount);
        for (int i = 1 - barCount; i <= 0; i++)
        {
            var day = today.AddDays(i);
            perDay.Add(new AgentUsageDay(day, ledger.Day(day), ledger.ByProfile(day, day)));
        }
        double[] Ending(int count) => [.. perDay.Skip(perDay.Count - count).Select(d => d.Totals.CostUsd)];
        var days = Ending(7);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var profiles = new AgentUsageProfiles(perDay, ledger.ByProfile(today, today), ledger.ByProfile(today.AddDays(-6), today),
            ledger.ByProfile(monthStart, today), ledger.ByProfile(monthStart.AddMonths(-1), monthStart.AddDays(-1)));
        var limits = book.Limits.Current(at.ToUnixTimeSeconds());
        var looks = book.Profiles.Looks(limits.Select(l => l.Profile).Concat(agents.Select(a => a.Usage?.Profile))
            .Concat(perDay.SelectMany(d => d.Profiles).Concat(profiles.Month).Concat(profiles.LastMonth).Select(p => p.Profile)));
        var (automations, automationDays) = AutomationUsage(ledger, today, barCount);
        return new AgentUsageView(agents, ledger.Day(today), ledger.LastDays(today, 7), days, today,
            limits, at, ledger.MonthToDate(today), ledger.LastMonth(today),
            ModelLines(ledger, today), Ending(today.Day), profiles, looks,
            automations, automationDays, book.Profiles.AutomationCards)
        {
            Updating = book.Updating,
            WeekSessions = ledger.SessionsBetween(today.AddDays(-6), today),
            MonthSessions = ledger.SessionsBetween(monthStart, today),
            LastMonthSessions = ledger.SessionsBetween(monthStart.AddMonths(-1), monthStart.AddDays(-1)),
        };
    }

    /// <summary>
    /// Each agent's models recorded this month or in the last 7 days: what each cost today, in the last 7 days and this
    /// month, and each profile's part of it.
    /// </summary>
    private static List<AgentModelLine> ModelLines(AgentCostLedger ledger, DateOnly today)
    {
        var day = ledger.ModelsBetween(today, today);
        var week = ledger.ModelsBetween(today.AddDays(-6), today);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var month = ledger.ModelsBetween(monthStart, today);
        var dayParts = ledger.ModelsByProfile(today, today);
        var weekParts = ledger.ModelsByProfile(today.AddDays(-6), today);
        var monthParts = ledger.ModelsByProfile(monthStart, today);
        var profiles = weekParts.Keys.Union(monthParts.Keys, StringComparer.Ordinal).ToList();
        var lines = new List<AgentModelLine>(month.Count);
        foreach (string key in month.Keys.Union(week.Keys, StringComparer.Ordinal)) // the week can start in last month
            if (AgentCostLedger.SplitKey(key) is var (agent, model))
                lines.Add(new AgentModelLine(agent, model, day.GetValueOrDefault(key), week.GetValueOrDefault(key), month.GetValueOrDefault(key))
                {
                    Name = ledger.ModelName(key) ?? ModelCosts.Name(model),
                    Parts = [.. profiles.Select(p => new AgentModelPart(p.Length == 0 ? null : p, Part(dayParts, p, key), Part(weekParts, p, key), Part(monthParts, p, key)))],
                });
        return lines;

        static double Part(Dictionary<string, Dictionary<string, double>> parts, string profile, string key) =>
            parts.TryGetValue(profile, out var models) ? models.GetValueOrDefault(key) : 0;
    }

    /// <summary>
    /// Each [[automation]] that is configured or spent something this month or last, most spent this month first, with its
    /// last 14 days, and the automations' part of each of the chart's <paramref name="chartDays"/> days. Null: none at all.
    /// </summary>
    private (List<AgentUsageAutomation>? List, double[]? Days) AutomationUsage(AgentCostLedger ledger, DateOnly today, int chartDays)
    {
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var configured = process.AutomationSummaries().ToDictionary(s => s.Name, StringComparer.Ordinal);
        var month = ledger.ByAutomation(monthStart, today).ToDictionary(a => a.Name, a => a.Totals, StringComparer.Ordinal);
        var last = ledger.ByAutomation(monthStart.AddMonths(-1), monthStart.AddDays(-1)).ToDictionary(a => a.Name, a => a.Totals, StringComparer.Ordinal);
        var names = configured.Keys.Concat(month.Keys).Concat(last.Keys).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return (null, null);

        int n = AgentUsageAutomation.SparkDays;
        var perDay = new Dictionary<string, double>[n];
        for (int k = 0; k < n; k++)
            perDay[k] = ledger.ByAutomation(today.AddDays(k - n + 1), today.AddDays(k - n + 1)).ToDictionary(a => a.Name, a => a.Totals.CostUsd, StringComparer.Ordinal);
        var chart = new double[chartDays];
        for (int i = 0; i < chartDays; i++)
            chart[chartDays - 1 - i] = i < n ? perDay[n - 1 - i].Values.Sum() : ledger.ByAutomation(today.AddDays(-i), today.AddDays(-i)).Sum(a => a.Totals.CostUsd);

        var week = ledger.ByAutomation(today.AddDays(-6), today).ToDictionary(a => a.Name, a => a.Totals, StringComparer.Ordinal);
        var todays = ledger.ByAutomation(today, today).ToDictionary(a => a.Name, a => a.Totals, StringComparer.Ordinal);
        var list = names.Select(name =>
        {
            var s = configured.GetValueOrDefault(name);
            var spark = new double[n];
            for (int k = 0; k < n; k++) spark[k] = perDay[k].GetValueOrDefault(name);
            return new AgentUsageAutomation(name, spark, todays.GetValueOrDefault(name), week.GetValueOrDefault(name), month.GetValueOrDefault(name),
                last.GetValueOrDefault(name), s?.Schedule, s?.Agent, s?.Runs);
        })
            .OrderByDescending(a => a.Month.CostUsd).ThenByDescending(a => a.Week.CostUsd).ThenBy(a => a.Name, StringComparer.Ordinal).ToList();
        return (list, chart.Any(d => d > 0) ? chart : null);
    }

    /// <summary>Hook from OnKeyDown. True: the overview or the usage panel is open and took the key.</summary>
    public bool OverlayKey(uint key, ushort mod, long now)
    {
        if (!OverlayOpen) return false;
        string? action = KeyNames.Chord(key, mod) is { } chord && process.Keys.TryGetValue(chord, out var a) ? a.Name : null;
        if (HistoryOpen)
        {
            if (action == "AgentSessions") history!.Close(now);
            else history!.Key(key, mod, now);
            return true; // the browser decides whether the key's text event is wanted (its filter)
        }
        if (_profileSettings.IsOpen)
        {
            ProfileSettingsKey(key, mod, action, now);
            return true; // typing goes to a name (OverlayText)
        }
        if (_usage.IsOpen)
            UsageKey(key, mod, action, now);
        else if (action == "AgentsOverview")
            _overlay.Close(now);
        else
            _overlay.HandleKey(key, now, (mod & AnyModifier) == 0);
        window.SuppressText = true;
        return true;
    }

    /// <summary>A key for the profile settings: their own shortcut, Esc or Enter closes them.</summary>
    private void ProfileSettingsKey(uint key, ushort mod, string? action, long now)
    {
        if (action == "AgentUsageSettings" || key is Sdl.K_ESCAPE or Sdl.K_RETURN or Sdl.K_KP_ENTER) CloseProfileSettings(now);
        else _profileSettings.Key(key, mod, now);
    }

    /// <summary>A key for the usage panel: its own shortcut, Esc or Enter closes it, Tab shows the next period.</summary>
    private void UsageKey(uint key, ushort mod, string? action, long now)
    {
        if (action == "AgentUsage" || key == Sdl.K_ESCAPE || key is Sdl.K_RETURN or Sdl.K_KP_ENTER) _usage.Close(now);
        else if (key == Sdl.K_TAB && (mod & AnyModifier) == 0)
        {
            _usage.NextPeriod();
            window.Redraw();
        }
        else if (key == 's' && (mod & AnyModifier) == 0) OpenProfileSettings(now);
        else if (key == 'p' && (mod & AnyModifier) == 0)
        {
            _usage.TogglePerProfile();
            window.Redraw();
        }
        else if (key == 'c' && (mod & AnyModifier) == 0 && process.Usage is var book)
        {
            // Automations as cards or as a list, kept in preferences.json.
            if (book.Profiles.SetAutomationCards(!book.Profiles.AutomationCards) is { } error) window.Toast(ToastKind.Error, "Couldn't save the choice", error);
            _usage.Show(UsageView());
        }
        else _usage.Key(key); // the arrows pick a part to show its amounts
    }

    /// <summary>
    /// A row's answer was picked. Under the terminal lock, so nothing the agent wrote can land between the check and the
    /// write: the pane must still be waiting, in the same state, with the same prompt on its live screen. If not, nothing
    /// is sent and the user is told. What can't be excluded is the agent moving on after its last output reached us.
    /// </summary>
    private void Answer(AgentRow<TPane> row, AgentAnswer answer)
    {
        var (pane, a) = (row.Pane, row.Pane.Agent);
        string? refused;
        lock (gate)
        {
            refused = WhyStale(pane, row);
            if (refused is null)
            {
                window.SendInput(pane, answer.Keys);
                (a.AnsweredPrompt, a.AnsweredSince) = (row.Prompt!.Fingerprint, a.Tracker.Since);
            }
        }
        _overlay.Refresh();
        if (refused is null) window.Toast(ToastKind.Success, $"Answered {a.Name}: {answer.Label}");
        else window.Toast(ToastKind.Info, $"Nothing sent to {a.Name}", refused);
        window.Redraw();
    }

    /// <summary>Why a row's prompt can no longer be answered, or null when it still can (under the terminal lock).</summary>
    private string? WhyStale(TPane pane, AgentRow<TPane> row)
    {
        var a = pane.Agent;
        if (pane.Exited) return "It has exited";
        if (pane.ForegroundProcessGroup() != a.Pgid) return "It is no longer in the foreground";
        if (a.State != AgentState.Waiting || a.Tracker.Since != row.Since) return "It is no longer waiting on that question";
        return row.Prompt is { } asked && OpenPrompt(pane)?.Fingerprint == asked.Fingerprint ? null : "The question has changed";
    }

    /// <summary>This window's agents for the overview / `cli agents` (App.AgentRows merges and sorts every window's).</summary>
    public void CollectRows(List<AgentRow<TPane>> rows, bool manyWindows, long now)
    {
        window.SyncTabs();
        int activeTab = window.ActiveTabIndex;
        for (int t = 0; t < window.TabCount; t++)
        {
            foreach (var p in window.TabLayout(t).LeafList)
            {
                var a = p.Agent;
                if (!a.Active || a.State == AgentState.None) continue;
                rows.Add(BuildRow(p, t, activeTab, manyWindows, now));
            }
        }
    }

    private AgentRow<TPane> BuildRow(TPane p, int t, int activeTab, bool manyWindows, long now)
    {
        var a = p.Agent;
        string where = manyWindows ? $"Window {window.Id} · Tab {t + 1} · {PaneDirName(p)}" : $"Tab {t + 1} · {PaneDirName(p)}";
        string age = Cli.AgentCli.Duration((int)((now - a.Tracker.Since) / 1000));
        bool focused = window.IsCurrentWindow && t == activeTab && p == window.Focused;
        return new AgentRow<TPane>(p, t, window.Id, window.TabId(t), a.State, RowTitle(p), RowDetail(a), where, age, a.Usage, focused, a.Tracker.Since, OpenPrompt(p));
    }

    private static string RowTitle(TPane p)
    {
        var a = p.Agent;
        string state = AgentStateText.Describe(a.State, a.Tracker.Kind);
        if (p.Teammate is { } tm) return $"{a.Name} · {tm.Name}{(tm.Parked ? " (pill)" : "")} · {state}";
        return $"{a.Name} · {state}";
    }

    private static string RowDetail(AgentPane a)
    {
        string usage = a.UsageText;
        string detail = a.Tracker.Message ?? "";
        if (usage.Length > 0) detail = detail.Length > 0 ? $"{usage} · {detail}" : usage;
        if (a.Usage?.Model is { } model) detail = $"{model} · {detail}".TrimEnd(' ', '·');
        return detail;
    }

    /// <summary>A directory for messages and the overview: the agent's reported one, or the pane's, with $HOME as ~.</summary>
    public static string PaneDirName(TPane p)
    {
        string? cwd = p.Agent.UsageCwd ?? p.KnownDirectory;
        if (cwd is null) return p.Label ?? "";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (cwd == home) return "~";
        return cwd.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + cwd[home.Length..] : cwd;
    }

    /// <summary>Palette entries (hook from BuildCommands).</summary>
    public void AddCommands(Action<string, string, int, string, Func<bool>?> add)
    {
        const string Agents = "Agents";
        add(Agents, "Agents…", Icons.Sparkle, "AgentsOverview", () => process.Settings.AgentStatus);
        add(Agents, "Agent Usage", Icons.Graph, "AgentUsage", null);
        add(Agents, "Agent Usage Settings…", Icons.Gear, "AgentUsageSettings", null);
        if (history is not null) add(Agents, "Agent Sessions…", Icons.History, "AgentSessions", null);
        add(Agents, "Agent Status: Expand or Collapse", Icons.ChevronDown, "ToggleAgentStatus",
            () => (process.Settings.AgentStatus && window.Focused.Agent.Active) || window.Focused.Agent.Ci is { Shows: true });
        add(Agents, "Agent Status: Show or Hide", Icons.Eye, "ToggleAgentStatusShown", () => process.Settings.AgentStatus);
        add(Agents, "Set Up Agent Status Lines…", Icons.Gear, "SetUpAgentStatusLines", null);
    }

    // ---- IPC ------------------------------------------------------------------------------------

    public IpcResponse IpcSetStatus(TPane pane, IpcRequest r)
    {
        var state = AgentStateText.Parse(r.State) ?? throw new IpcException($"invalid state '{r.State}' (expected waiting, working, done, idle or clear)");
        string? msg = r.Message is { } m ? AgentSignals.Clean(m, AgentSignals.MaxMessageChars) : null;
        string? kind = r.Kind is "permission" or "question" or "auth" ? r.Kind : null;
        pane.Agent.Tracker.Report(new AgentReport(state, AgentSource.Hook, Now, msg, kind));
        if (pane.Agent.Definition is null) { pane.Agent.Pgid = -2; } // look again: hooks prove an agent runs here
        _tickAt = 0;
        return IpcResponse.Success();
    }

    public IpcResponse IpcReportUsage(TPane pane, IpcRequest r)
    {
        if (r.Usage is { } u)
        {
            pane.Agent.Usage = Cli.AgentCli.ToAgentUsage(u) with { Model = u.Model is { } model ? AgentSignals.Clean(model, 64) : null };
            pane.Agent.UsageCwd = u.Cwd is { } c && Directory.Exists(c) ? c : null;
            pane.Agent.RefreshText();
            foreach (var w in process.Usage.Report(u, Now, pane.Agent.AutomatedBy?.Name, pane.Id)) WarnLimit(pane, w);
            ModelsChanged(pane.Agent); // a Claude Code session's new total is split over its models
            window.Redraw();
        }
        if (r.ShellPrompt is { } line) line.Width = pane.Term.Columns; // the status line is wrapped to the pane
        return IpcResponse.Success();
    }

    /// <summary>
    /// A usage window crossed 80% or 95%: a notification (the bar, the panel's history, the desktop when away). The bar
    /// counts the pane you look at as read, so there it is a toast as well (95%: a red one).
    /// </summary>
    private void WarnLimit(TPane pane, UsageLimitWarning w)
    {
        var limit = w.Limit;
        string title = $"{limit.Label} usage limit at {Math.Round(limit.UsedPercent):0}%";
        if (process.Usage.Limits.ProfileCount > 1) title += $" ({process.Usage.Profiles.Look(limit.Profile).Label})"; // which subscription
        string body = limit.ResetText(process.Usage.Clock());
        int tab = 0;
        for (int t = 0; t < window.TabCount; t++)
            if (window.TabLayout(t) is { } layout && layout.Contains(pane)) tab = t;
        Deliver(tab, pane, new PaneNotification(NotificationSource.Agent, NotificationPriority.Normal, pane.Agent.Name, title, body), seen: false, Now);
        if (window.IsFocused && pane == window.Focused) window.Toast(w.Threshold >= 95 ? ToastKind.Error : ToastKind.Info, title, body);
    }

    /// <summary>
    /// A review's comments, into the agent's input like Send to Agent. Checked here, on the main thread and against the
    /// pane as it is now: the same pane may hold a shell by the time the request arrives, and Enter there would run the text.
    /// </summary>
    public IpcResponse IpcSendToAgent(TPane pane, IpcRequest r)
    {
        if (r.PaneId is null) throw new IpcException("send-to-agent needs a pane id");
        if (RunningAgent(pane) is not { } agent) throw new IpcException("That pane no longer runs a coding agent");
        var a = pane.Agent;
        if (AgentSend.AwaitsAnswer(a.Tracker.State, a.Tracker.Source, a.Heuristic.State))
            throw new IpcException($"{agent.Name} is waiting for an answer: answer it there first, then send again");
        bool bracketed;
        lock (gate) bracketed = pane.Term.BracketedPaste;
        var (payload, _) = AgentSend.Payload(r.Text ?? "", bracketed, process.Settings.PasteSanitize, r.Submit);
        if (payload.Length == 0) throw new IpcException("Nothing to send");
        window.SendInput(pane, payload);
        return IpcResponse.Success();
    }

    /// <summary>How long an agent's screen must have been still before an automation types its prompt.</summary>
    public const long PromptQuietMs = 1500;

    /// <summary>
    /// An automation may type its prompt now: the agent runs in the foreground and is idle, with its input box on screen
    /// where erikterm can tell (AgentSend.ReadyForPrompt), and has drawn its screen and then been still for <see cref="PromptQuietMs"/>.
    /// </summary>
    public bool ReadyForPrompt(TPane pane, long now)
    {
        if (RunningAgent(pane) is not { } def) return false;
        var a = pane.Agent;
        if (a.LastOutputAt <= 0) return false;
        bool screenKnowsIdle = Array.Exists(def.Rules, r => r.State == AgentState.Idle);
        return AgentSend.ReadyForPrompt(a.Tracker.State, a.Tracker.Source, a.Heuristic.State, screenKnowsIdle, now - a.LastOutputAt, PromptQuietMs);
    }

    /// <summary>An automation's prompt, typed into the agent's input box as Send to Agent does (a paste, then Enter); why not, or null.</summary>
    public string? TypePrompt(TPane pane, string prompt)
    {
        if (RunningAgent(pane) is null) return "the agent isn't running";
        bool bracketed;
        lock (gate) bracketed = pane.Term.BracketedPaste;
        var (payload, _) = AgentSend.Payload(prompt, bracketed, process.Settings.PasteSanitize, submit: true);
        if (payload.Length == 0) return "the prompt is empty";
        window.SendInput(pane, payload);
        return null;
    }

    /// <summary>The agent running in the pane right now; polling knows it only a moment late, so the foreground process decides.</summary>
    private static AgentDefinition? RunningAgent(TPane pane)
    {
        if (pane.Exited) return null;
        if (pane.IdentifyForeground() is { } live) return live;
        return pane.Agent.Definition is { } known && pane.ForegroundProcessGroup() == pane.Agent.Pgid ? known : null; // recognized by its OSC 7501 status
    }

    /// <summary>True for an estimated cost, else null so the field is left out.</summary>
    private static bool? EstimatedFlag(bool estimated) => estimated ? true : null;

    /// <summary>One `cli agents` entry for a row (Host/ProcessPanes.cs lists every window).</summary>
    public static AgentInfo ToAgentInfo(AgentRow<TPane> row, long now)
    {
        var a = row.Pane.Agent;
        return new AgentInfo
        {
            WindowId = (int)row.WindowId, PaneId = row.Pane.Id, TabId = row.TabId, TabIndex = row.TabIndex,
            Agent = a.Definition?.Id ?? "unknown", Name = a.Name,
            State = AgentStateText.Word(a.State), Kind = a.Tracker.Kind, Message = a.Tracker.Message,
            Source = a.Tracker.Source.ToString().ToLowerInvariant(),
            SecondsInState = (int)((now - a.Tracker.Since) / 1000), Progress = a.Tracker.Progress,
            Cwd = PaneDirName(row.Pane), IsFocused = row.Focused,
            Usage = a.Usage is { } u ? new UsageInfo
            {
                Model = u.Model, CostUsd = u.CostUsd, ContextPercent = u.ContextPercent, ContextTokens = u.ContextTokens,
                ContextSize = u.ContextSize, SessionId = u.SessionId,
                AiCredits = u.AiCredits, CostEstimated = EstimatedFlag(u.CostEstimated), Profile = u.Profile,
            } : null,
        };
    }

    /// <summary>Hook from ListPanes: <c>agent</c> / <c>agent_status</c> fields.</summary>
    public static (string? Agent, string? Status) PaneFields(TPane p)
    {
        if (p.Agent.Active && p.Agent.State != AgentState.None) return (p.Agent.Definition?.Id ?? "unknown", AgentStateText.Word(p.Agent.State));
        return (p.Agent.Definition?.Id, p.Agent.Definition is null ? null : "idle");
    }

    // ---- Send to Agent… -----------------------------------------------------------------------------

    /// <summary>This window's panes for the picker (App.CollectAgentPanes gathers every window's).</summary>
    public void CollectPanes(List<AgentPaneRef<TPane>> into)
    {
        window.SyncTabs();
        for (int t = 0; t < window.TabCount; t++)
        {
            foreach (var p in window.TabLayout(t).LeafList)
            {
                // agent_status off: Definition stays null, so identify the agent here.
                var agent = p.Agent.Definition ?? (process.Settings.AgentStatus ? null : p.IdentifyForeground());
                into.Add(new AgentPaneRef<TPane>(p, t, new AgentCandidate(p.Id, agent?.Name, p.Exited, window.Id, window.TabId(t))));
            }
        }
    }

    /// <summary>The panes on offer, nearest first (nothing to send to: an empty list).</summary>
    public List<AgentPaneRef<TPane>> Targets()
    {
        var all = process.CollectAgentPanes();
        var order = AgentSend.Targets(all.Select(a => a.Candidate), window.Focused.Id, window.Id, window.ActiveTabId ?? 0);
        var byId = all.ToDictionary(a => a.Candidate.PaneId);
        return order.ConvertAll(c => byId[c.PaneId]);
    }

    /// <summary>Hook from Execute: SendToAgent.</summary>
    public void OpenSend()
    {
        string? selection;
        var focused = window.Focused;
        lock (gate) selection = focused.Selection?.Text(focused.Term);
        OpenSend(selection, selection is { Length: > 0 } ? $"{selection.EnumerateRunes().Count()} characters" : "");
    }

    /// <summary>Asks for an agent and pastes <paramref name="selection"/> into its input (none: asks for a message too). <paramref name="what"/> names it.</summary>
    public void OpenSend(string? selection, string what)
    {
        var targets = Targets();
        if (targets.Count == 0)
        {
            window.Toast(ToastKind.Info, "No coding agent to send to", "Start Claude Code, Codex, … in a pane");
            return;
        }
        long now = Now;
        bool hasText = selection is { Length: > 0 };
        bool manyWindows = process.WindowCount > 1;
        var list = new List<Command>(targets.Count);
        foreach (var (pane, tabIndex, candidate) in targets)
        {
            var (p, name) = (pane, candidate.Agent!);
            string state = AgentStateText.Describe(pane.Agent.State, pane.Agent.Tracker.Kind);
            string title = pane.Teammate is { } tm ? $"{name} ({tm.Name}) · {state}" : $"{name} · {state}";
            string where = manyWindows ? $"Window {candidate.WindowId} · Tab {tabIndex + 1} · {PaneDirName(pane)}" : $"Tab {tabIndex + 1} · {PaneDirName(pane)}";
            list.Add(new Command
            {
                Id = "send-to-agent:" + pane.Id, Category = "Send to", Title = title, Detail = where, Icon = Icons.Sparkle,
                IconColor = AgentBadge.Color(window.Theme, pane.Agent.State),
                RunWith = hasText
                    ? mods => Send(p, name, selection!, submit: (mods & RunModifiers.Ctrl) != 0)
                    : _ => OpenPrompt(p, name),
            });
        }
        window.CloseMenu(now);
        window.OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = hasText ? $"Send {what} to…" : "Choose an agent…",
            Noun = targets.Count == 1 ? "agent" : "agents", Hints = hasText ? AgentPaletteHints.Picker : AgentPaletteHints.Choose,
        }, now);
    }

    /// <summary>The prompt on the pane's live screen that can still be answered from the overview, or null.</summary>
    private AgentPrompt? OpenPrompt(TPane pane)
    {
        var a = pane.Agent;
        if (a.State != AgentState.Waiting || a.Definition is not { } def) return null;
        AgentPrompt? prompt;
        lock (gate)
        {
            _screenText.Attach(pane.Term);
            prompt = AgentPrompts.Read(def, _screenText);
        }
        return prompt?.Fingerprint == a.AnsweredPrompt && a.AnsweredSince == a.Tracker.Since ? null : prompt;
    }

    /// <summary>No selection: the palette becomes a one-line prompt for that agent.</summary>
    private void OpenPrompt(TPane target, string name) => window.OpenPalette([], new CommandPalette.Options
    {
        Placeholder = $"Message for {name}…",
        Prompt = (text, mods) => Send(target, name, text, submit: (mods & RunModifiers.Ctrl) != 0),
        PromptHint = $"Enter leaves it in {name}'s input · Ctrl+Enter also sends it",
        Hints = AgentPaletteHints.Picker,
    }, Now);

    /// <summary>Into the agent's input queue as a paste, like <c>cli send-text</c>; <paramref name="submit"/> presses Enter after it.</summary>
    private void Send(TPane target, string name, string text, bool submit)
    {
        if (target.Exited) { window.Toast(ToastKind.Info, $"{name} has exited"); return; }
        bool bracketed;
        lock (gate) bracketed = target.Term.BracketedPaste;
        var (payload, removed) = AgentSend.Payload(text, bracketed, process.Settings.PasteSanitize, submit);
        if (removed > 0) window.Toast(ToastKind.Info, "Paste sanitized", $"removed {removed} control character{(removed == 1 ? "" : "s")}");
        if (payload.Length == 0) return;
        window.SendInput(target, payload);
        if (submit)
            window.ToastWithAction(ToastKind.Success, $"Sent to {name}", DescribeCount(text), "Jump", () => process.JumpToAgentPane(target));
        else
            process.JumpToAgentPane(target); // the text sits in its input box: finish it there
    }

    private static string DescribeCount(string text)
    {
        int chars = text.EnumerateRunes().Count();
        return $"{chars} character{(chars == 1 ? "" : "s")}";
    }
}

/// <summary>What a pane's notification says, before <see cref="WindowAgents{TPane}.Deliver"/> adds where it comes from.</summary>
/// <param name="App">Who sent it (the agent, the pane's program, "erikterm").</param>
/// <param name="State">The agent state it reports; None for a program's notification.</param>
/// <param name="Who">The agent's own name (a teammate's: its name in the team); "" for a program (the panel shows App).</param>
/// <param name="Status">What happened without the name ("finished"); "" for a program (the panel shows the title).</param>
internal readonly record struct PaneNotification(
    NotificationSource Source, NotificationPriority Priority, string App, string Title, string Body, AgentState State = AgentState.None,
    string Who = "", string Status = "");

/// <summary>Key hints of the Send-to-Agent palette; outside the generic class so there is one instance of each.</summary>

internal static class AgentPaletteHints
{
    public static readonly (string[] Keys, string Label)[] Picker = [(["↵"], "paste, go there"), (["ctrl", "↵"], "paste + send")];
    public static readonly (string[] Keys, string Label)[] Choose = [(["↵"], "choose")];
}
