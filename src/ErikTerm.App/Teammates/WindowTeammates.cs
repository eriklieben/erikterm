using ErikTerm.App.Ipc;
using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Tmux;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Teammates;

/// <summary>
/// Agent-team teammates as pills (tmux_agent_panes = "pills"). A coding agent opens a tmux split per teammate
/// (Tmux/TmuxTeammates.cs has the commands); erikterm puts the pane in the layout tree where the agent asked, but
/// parked: it takes no room (<see cref="ILayoutLeaf"/>), keeps running at the size it would have as that split (so
/// list-panes, capture-pane, send-keys, resize-pane … all answer as tmux would), and shows as a pill in a strip along
/// the bottom of its lead's pane — the lead's grid gives up those pixels and gets a real resize. Clicking a pill (or its
/// palette entry, or ToggleAgentPane(n)) opens the teammate as a split beside the lead; its own strip has its pill again,
/// whose ✕ parks it. The strip also has the pills of the pane's minimized command panes (<see cref="Runs"/>), with any
/// tmux_agent_panes. kill-pane / the teammate exiting removes the pill. A teammate whose lead is gone (closed, moved to
/// another tab) opens as an ordinary split. Teammates aren't saved with the session.
/// <para>
/// Tabs are named by index, as in <see cref="IWindowPanes{TPane}"/>. TermWindow forwards its hook points here: layout,
/// the tmux requests, the pills' drawing and mouse, actions and the palette.
/// </para>
/// </summary>
internal sealed class WindowTeammates<TPane>(ITeammateWindow<TPane> window) where TPane : class, ITeammatePane<TPane>
{
    private readonly List<(TPane Pane, RectI Rect)> _parkedRects = [];
    private readonly List<TPane> _pillOrder = []; // scratch: a strip's pills, opened first, when they don't all fit
    private PanePill? _hoverPill;
    // The hovered pill's pane, its lead and strip, and when the pointer got there: the tooltip shows after TooltipDelayMs.
    private TPane? _hoverPane, _hoverLead;
    private long _hoverAt;
    private RectF _hoverStrip;
    // The "+N" buttons drawn last frame (one per strip that overflows), and the one under the pointer.
    private readonly List<(TPane Lead, RectF Rect)> _moreButtons = [];
    // Strips that overflow (drawn last frame), and how far each lead's strip is scrolled (the first pill shown, by lead id).
    private readonly List<(TPane Lead, RectF Strip, int Count)> _overflowing = [];
    private readonly Dictionary<int, int> _stripFirst = [];
    private TPane? _hoverMore;

    private static long Now => Environment.TickCount64;

    /// <summary>The command panes of `erikterm cli run`: which are pills, opening and minimizing them.</summary>
    public RunPills<TPane> Runs { get; } = new(window);

    /// <summary>The tab a pill's pane can have for as long as the user looks at it.</summary>
    public TemporaryTab<TPane> Temporary { get; } = new(window);

    private bool Pills => window.Settings.TmuxAgentPanes == TmuxAgentPanes.Pills;

    // ==== Layout ===============================================================================

    // Cached delegates: Sync runs on every layout change.
    private static readonly Func<TPane, int> TeamPaneId = p => p.Id;
    private static readonly Func<TPane, Teammate?> PaneTeammate = p => p.Teammate;
    private static readonly Func<TPane, List<TPane>> PaneTeammates = p => p.Teammates;
    private static readonly Func<TPane, bool> PaneOpen = p => !p.LayoutHidden;
    private static readonly Func<TPane, bool> PaneWaiting = p =>
        p.Agent.State == AgentState.Waiting || RunPills<TPane>.HasFailed(p) || (RunPills<TPane>.ToShowOn(p) is { } run && RunPills<TPane>.HasFailed(run));

    private static PanePill? PillOf(TPane pane) => (PanePill?)pane.Teammate ?? pane.Run?.Pill;

    /// <summary>
    /// Rebuilds each lead's teammate list (layout order) for one tab. A teammate without its lead in the tab is an
    /// orphan and opens; with tmux_agent_panes = "split" every teammate shows. Runs before laying the tab out.
    /// </summary>
    public void Sync(LayoutTree<TPane> layout)
    {
        TeamRoster.Sync(layout.LeafList, TeamPaneId, PaneTeammate, PaneTeammates, Pills);
        foreach (var p in layout.LeafList)
        {
            p.StripPanes.Clear();
            p.StripPanes.AddRange(p.Teammates);
        }
        Runs.Sync(layout);
        Temporary.AfterSync(layout);
    }

    /// <summary>Height of the strip at the bottom of a pane, which holds the pills of all its teammates, opened ones too, and of its minimized command panes.</summary>
    public int StripHeightFor(TPane pane, RectI r)
    {
        if (pane.StripPanes.Count == 0) return 0;
        int h = (int)MathF.Round(window.Theme.S(31));
        return h * 3 > r.H ? 0 : h; // a tiny pane keeps its rows
    }

    /// <summary>Parked panes: where they would be if they were shown (the layout with nothing hidden) — their reported tmux geometry and their PTY size.</summary>
    public void SizeParked(LayoutTree<TPane> layout, RectI bounds, bool background)
    {
        bool any = false;
        foreach (var p in layout.LeafList) any |= p.LayoutHidden;
        if (!any) return;
        layout.Layout(bounds, window.LayoutGap, _parkedRects, includeHidden: true);
        foreach (var (pane, r) in _parkedRects)
            if (pane.LayoutHidden) SizeHidden(pane, r);
        Runs.SizeMinimized(layout, bounds, SizeHidden);
        _parkedRects.Clear();

        void SizeHidden(TPane pane, RectI rect)
        {
            var r = window.PlacePane(pane, rect);
            pane.Target = r;
            pane.Rect.Snap(r);
            if (window.SizeTerminal(pane, r, 0)) window.ParkedResized(pane, background);
        }
    }

    // ==== tmux requests ========================================================================

    /// <summary>
    /// Hook from IpcSplitPane: an agent opening a teammate's pane. It goes into the tree where asked, parked; nothing
    /// moves on screen and the focus stays. Null when it should be an ordinary split.
    /// </summary>
    public IpcResponse? AddSplit(IpcRequest r, int tabIndex, TPane target, SplitAxis axis, bool newFirst, double ratio)
    {
        if (!r.Tmux || !r.Teammate || !Pills) return null;
        var (first, _, second) = LayoutTree<TPane>.SplitRect(target.Target, axis, ratio, window.LayoutGap);
        var area = newFirst ? first : second;
        var pane = window.SpawnTeammate(r.Argv, r.Cwd ?? target.StartDirectory(window.Settings.DefaultCwd), area);
        pane.CreatedByTmux = true;
        var layout = window.TabLayout(tabIndex);
        pane.Teammate = new Teammate { LeadId = LeadFor(layout, target, r.CallerPaneId) };
        if (r.Argv is { } argv) ApplyArgs(pane, argv);
        layout.Split(target, pane, axis, newFirst, ratio);
        pane.Rect.Snap(area);
        pane.Focus.Snap(0);
        if (tabIndex == window.ActiveTabIndex) window.ApplyLayout(animate: true); // the lead's strip appears
        else window.ResizeBackgroundTabs();
        return new IpcResponse { Ok = true, PaneId = pane.Id };
    }

    /// <summary>The lead of a teammate split off <paramref name="target"/>: the calling pane (the agent's $TMUX_PANE), else the target's lead, else the target.</summary>
    private static int LeadFor(LayoutTree<TPane> layout, TPane target, int? callerId)
    {
        if (callerId is { } id)
            foreach (var p in layout.LeafList)
                if (p.Id == id && p.Teammate is null) return id;
        return target.Teammate is { LeadId: > 0 } t ? t.LeadId : target.Id;
    }

    /// <summary>
    /// Hook from IpcRespawnPane (before the new program starts): respawn-pane is where the agent starts the teammate. Its
    /// command line confirms a parked pane (name, team, color); a pane the split didn't flag is parked now; a flagged pane
    /// that gets something else after all opens.
    /// </summary>
    public void OnRespawn(IpcRequest r, int tabIndex, TPane pane, string[] argv)
    {
        var args = TmuxTeammates.Parse(argv);
        if (pane.Teammate is { } t)
        {
            if (args is not null) ApplyArgs(pane, argv);
            else if (!t.Confirmed)
            {
                pane.Teammate = null; // a placeholder `cat` pane after all — not a teammate
                AfterChange(tabIndex, animate: true);
            }
            return;
        }
        if (args is null || !r.Teammate || !pane.CreatedByTmux || !Pills) return;
        var layout = window.TabLayout(tabIndex);
        pane.Teammate = new Teammate { LeadId = LeadFor(layout, pane, r.CallerPaneId) };
        if (pane.Teammate.LeadId == pane.Id) { pane.Teammate = null; return; } // nobody to park it under
        ApplyArgs(pane, argv);
        bool active = tabIndex == window.ActiveTabIndex;
        if (active && window.Focused == pane && FirstShownExcept(layout, pane) is { } other) window.Focus(other);
        else if (!active && window.TabFocused(tabIndex) == pane && FirstShownExcept(layout, pane) is { } other2) window.SetTabFocused(tabIndex, other2);
        if (active && window.Zoomed == pane) window.SetZoom(null);
        AfterChange(tabIndex, animate: true);
    }

    private static TPane? FirstShownExcept(LayoutTree<TPane> layout, TPane except)
    {
        foreach (var p in layout.LeafList) if (p != except && !p.LayoutHidden) return p;
        return null;
    }

    private static void ApplyArgs(TPane pane, IReadOnlyList<string> argv)
    {
        if (pane.Teammate is not { } t || TmuxTeammates.Parse(argv) is not { } a) return;
        t.Confirmed = true;
        t.Name = a.Name;
        t.Team = a.Team ?? t.Team;
        t.AgentId = a.AgentId ?? t.AgentId;
        t.Color ??= a.Color;
    }

    /// <summary>set-pane-title (select-pane -T): names a teammate until its command line does.</summary>
    public void OnPaneTitle(TPane pane)
    {
        if (pane.Teammate is { Confirmed: false } t && pane.TmuxTitle is { Length: > 0 } title)
            t.Name = title.Length > 40 ? title[..40] : title;
    }

    /// <summary>set-pane-color: the color the agent gives a teammate (set-option -p pane-border-style fg=…).</summary>
    public IpcResponse IpcSetColor(TPane pane, IpcRequest r)
    {
        if (pane.Teammate is { } t && !string.IsNullOrEmpty(r.Color)) t.Color = r.Color.Length > 32 ? r.Color[..32] : r.Color;
        window.Redraw();
        return IpcResponse.Success();
    }

    private void AfterChange(int tabIndex, bool animate)
    {
        if (tabIndex == window.ActiveTabIndex) window.ApplyLayout(animate);
        else window.ResizeBackgroundTabs();
        window.Redraw();
    }

    /// <summary>
    /// select-layout from a lead with teammates arranges only the lead and its teammates (the smallest subtree with
    /// all of them), so the panes around it stay where they are. Null: apply it to the whole tab.
    /// </summary>
    public LayoutTree<TPane>.Node? TeamSubtree(LayoutTree<TPane> layout)
    {
        if (!Pills) return null;
        TPane? lead = null;
        foreach (var p in layout.LeafList)
            if (p.Teammates.Count > 0) { lead = p; break; }
        if (lead is null) return null;
        var members = new List<TPane>(lead.Teammates.Count + 1) { lead };
        members.AddRange(lead.Teammates);
        var node = layout.CommonAncestor(members);
        return node is null || ReferenceEquals(node, layout.Root) ? null : node;
    }

    // ==== Open / park ==========================================================================

    /// <summary>Shows a parked teammate as a split beside its lead (it grows out of its pill) and focuses it.</summary>
    public void Open(TPane pane)
    {
        if (pane.LayoutAside) { Runs.Open(pane); return; }
        if (pane.Teammate is not { Parked: true } t || !window.Layout.Contains(pane)) return;
        // Agents give teammates 70% of the width (tmux -l 70%, resize-pane -x 30% on the lead): next to the lead, a fair
        // half is nicer. Only the split between the two moves.
        if (window.FindPane(t.LeadId) is { } lead && window.Layout.CommonAncestor([lead, pane]) is { IsLeaf: false } split)
        {
            bool leadFirst = window.Layout.Find(lead) is { } ln && IsUnder(ln, split.First!);
            if (leadFirst ? split.Ratio < 0.5 : split.Ratio > 0.5) split.Ratio = 0.5;
        }
        RunPills<TPane>.Reveal(window, pane, t);
        window.Focus(pane);

        static bool IsUnder(LayoutTree<TPane>.Node n, LayoutTree<TPane>.Node ancestor)
        {
            for (var x = n; x is not null; x = x.Parent) if (ReferenceEquals(x, ancestor)) return true;
            return false;
        }
    }

    /// <summary>Hides an opened teammate again (it keeps running); the focus goes back to its lead.</summary>
    private void Park(TPane pane)
    {
        if (pane.Teammate is not { Parked: false, LeadId: > 0 } t || !Pills || !window.Layout.Contains(pane)) return;
        t.Parked = true;
        t.Hover.Snap(0);
        // Its command panes hide with it (RunPills.Sync), so the focus and the zoom leave them too.
        if (window.Zoomed is { } zoomed && HidesWith(zoomed, pane)) window.DropZoom(Now);
        if (HidesWith(window.Focused, pane)) window.Focus(window.FindPane(t.LeadId) is { } lead && window.Layout.Contains(lead) ? lead : TeamRoster.FirstShown(window.Layout) ?? pane);
        window.ApplyLayout(animate: true);
    }

    private static bool HidesWith(TPane shown, TPane teammate) =>
        ReferenceEquals(shown, teammate) || (shown.Run is { Pinned: false } run && run.Caller == teammate.Id);

    private void Toggle(TPane pane)
    {
        if (pane.Run is not null) Runs.ToggleOne(pane);
        else if (pane.LayoutHidden) Open(pane);
        else Park(pane);
    }

    /// <summary>The lead whose teammates the keyboard and palette act on: the focused pane's (or the focused teammate's) lead, else the tab's first.</summary>
    public TPane? CurrentLead()
    {
        var focused = window.Focused;
        if (focused.Teammates.Count > 0) return focused;
        var layout = window.Layout;
        if (focused.Teammate is { LeadId: > 0 } t && window.FindPane(t.LeadId) is { } lead && layout.Contains(lead)) return lead;
        foreach (var p in layout.LeafList) if (p.Teammates.Count > 0) return p;
        return null;
    }

    private const string ToggleAgentPaneAction = "ToggleAgentPane";

    /// <summary>ToggleAgentPane(n): opens or parks the lead's n-th teammate (1-based); without n, parks the focused teammate or opens the first.</summary>
    /// <summary>The argument ActionDispatcher passes for ShowTeammates (the list instead of one teammate).</summary>
    public const string ListArg = "list";

    public void RunToggleAction(string arg)
    {
        if (CurrentLead() is not { } lead)
        {
            window.Toast(ToastKind.Info, "No agent-team teammates here", "Claude Code's teammates show as pills below its pane");
            return;
        }
        if (arg == ListArg)
        {
            // ShowTeammates: every teammate in a menu at the lead's strip, for the arrow keys and Enter.
            var r = lead.Target;
            OpenTeamMenu(lead, lead.Teammates, r.X + window.Theme.S(8), r.Bottom - lead.StripPx);
            return;
        }
        if (int.TryParse(arg, out int n))
        {
            if (n >= 1 && n <= lead.Teammates.Count) Toggle(lead.Teammates[n - 1]);
            return;
        }
        var focused = window.Focused;
        if (focused.Teammate is { Parked: false, LeadId: > 0 }) Park(focused);
        else Toggle(lead.Teammates[0]);
    }

    /// <summary>Palette entries (hook from BuildCommands): one per teammate of the current lead.</summary>
    public void AddCommands(List<Command> list)
    {
        Runs.AddCommands(list);
        Temporary.AddCommands(list, window.KeepTemporaryTab);
        if (CurrentLead() is not { } lead) return;
        for (int i = 0; i < lead.Teammates.Count; i++)
        {
            var p = lead.Teammates[i];
            var t = p.Teammate!;
            string state = p.Agent.State == AgentState.None ? "" : $"  ({AgentStateText.Describe(p.Agent.State, p.Agent.Tracker.Kind)})";
            list.Add(new Command
            {
                Id = $"teammate:{p.Id}", Category = "Agents",
                Title = (t.Parked ? "Open teammate: " : "Park teammate: ") + t.Name + state,
                Icon = t.Parked ? Icons.SplitRight : Icons.Close,
                Shortcut = ToggleKeys(i),
                Run = () => { if (window.Layout.Contains(p)) Toggle(p); },
            });
        }
        list.Add(new Command
        {
            Id = "teammates", Category = "Agents", Title = "Show Teammates…", Icon = Icons.Eye,
            Shortcut = window.ShortcutFor(new ActionSpec("ShowTeammates", null)),
            Run = () => RunToggleAction(ListArg),
        });
    }

    // ==== Drawing ==============================================================================

    private uint TeammateColor(Teammate t)
    {
        var s = window.Scheme;
        Span<uint> ansi = stackalloc uint[16];
        for (int i = 0; i < 8; i++) { ansi[i] = s.Ansi[i]; ansi[i + 8] = s.Brights[i]; }
        return TmuxTeammates.ColorValue(t.Color, ansi) ?? window.Theme.Accent;
    }

    /// <summary>Hook from DrawOverlays: the strips of the visible panes that have pills.</summary>
    public void DrawStrips(DrawList dl, long now)
    {
        _moreButtons.Clear();
        _overflowing.Clear();
        _hoverLead = null; // found again below, unless the hovered pill's pane is gone
        var th = window.Theme;
        foreach (var pane in window.VisiblePanes())
        {
            if (pane.StripPx <= 0) continue;
            var pr = pane.Rect.Value(now);
            float h = MathF.Min(pane.StripPx, pr.H);
            var strip = new RectF(pr.X, pr.Bottom - h, pr.W, h);
            float a = pane.Appear.Value(now);
            dl.Rect(strip, th.PanelBg, 0.55f * a);
            dl.Rect(strip with { H = MathF.Max(1, MathF.Round(th.S(1))) }, th.Split, 0.35f * a);
            dl.PushClip(strip);
            float room = strip.W - th.S(12), full = PillsWidth(dl, pane, compact: false);
            float compact = full > room ? PillsWidth(dl, pane, compact: true) : full;
            var fit = PillFit.Choose(full, compact, room);
            float width = fit.Compact ? compact : full;
            var pills = pane.StripPanes;
            int first = 0;
            if (fit.Overflow) // some end up behind "+N": the opened ones first (their ✕ stays in reach), then the waiting ones
            {
                TeamRoster.OverflowOrder(pills, PaneOpen, PaneWaiting, _pillOrder);
                pills = _pillOrder;
                _overflowing.Add((pane, strip, pills.Count));
                first = StripScroll.Clamp(_stripFirst.GetValueOrDefault(pane.Id), pills.Count); // the wheel scrolls it
            }
            else _stripFirst.Remove(pane.Id);
            float x = strip.X + th.S(6) + MathF.Max(0, room - width); // right-aligned
            DrawPills(dl, pane, pills, first, x, new PillRow(strip, fit.Compact, a, now));
            _pillOrder.Clear();
            dl.PopClip();
            if (_hoverPane is { } hp && pane.StripPanes.Contains(hp)) _hoverLead = pane;
        }
        DrawTooltip(dl, now);
    }

    /// <summary>How long the pointer rests on a pill before its tooltip shows, and how long the tooltip takes to fade in.</summary>
    public const int TooltipDelayMs = 450, TooltipFadeMs = 120;

    /// <summary>The hovered pill's tooltip, above it: the full name, state, cost and context, and what a click does (with its shortcut).</summary>
    private void DrawTooltip(DrawList dl, long now)
    {
        if (_hoverPill is not { PillRect.W: > 0 } t || _hoverPane is not { } pane || _hoverLead is not { } lead || now - _hoverAt < TooltipDelayMs) return;
        var th = window.Theme;
        float a = Math.Clamp((now - _hoverAt - TooltipDelayMs) / (float)TooltipFadeMs, 0, 1);
        var tip = TipFor(pane, t, lead, now);
        if (t is RunPill timed) timed.TimeOnScreen |= pane.Run!.Todo is null && (pane.Run.CloseAt is not null || !pane.Held);

        float px = PillPx, pad = th.S(10), gap = th.S(4);
        var m = dl.MetricsFor(px);
        float lineH = MathF.Round(m.Height * 1.35f);
        float w = MathF.Max(dl.Measure(tip.Title, px, FontStyle.Bold), MathF.Max(tip.Detail is null ? 0 : dl.Measure(tip.Detail, px), dl.Measure(tip.Hint, px)));
        int lines = tip.Detail is null ? 2 : 3;
        float pw = MathF.Round(w + pad * 2), ph = MathF.Round(lineH * (lines - 1) + m.Height + pad * 2);
        var pill = t.PillRect;
        float x = MathF.Round(pill.X + pill.W / 2 - pw / 2);
        x = Math.Clamp(x, _hoverStrip.X + th.S(4), MathF.Max(_hoverStrip.X + th.S(4), _hoverStrip.Right - pw - th.S(4)));
        float y = MathF.Round(pill.Y - ph - gap); // above the pill: the strip is at the bottom of its pane
        var panel = new RectF(x, y, pw, ph);
        Widgets.FloatingPanel(dl, th, panel, th.S(8), a);
        float b = y + pad + m.Ascender;
        dl.Text(tip.Title, x + pad, b, px, Colors.Mix(th.PanelFg, PillColor(pane), 0.55f), a, FontStyle.Bold);
        if (tip.Detail is { } detail)
        {
            b += lineH;
            dl.Text(detail, x + pad, b, px, PaneWaiting(pane) ? th.Danger : th.PanelFg, a);
        }
        dl.Text(tip.Hint, x + pad, b + lineH, px, th.Muted, a);
    }

    private static string NextOf(TodoView view)
    {
        if (view.WaitsOn is { } page) return "Waits for your answers: " + page.Title;
        if (view.List.Current is not { } step) return "Finished";
        return step.State == TodoState.NeedsYou ? "Needs you: " + step.Text : step.Text;
    }

    private TeammateTooltip TipFor(TPane pane, PanePill pill, TPane lead, long now)
    {
        if (pane.Run?.Todo is { } todo) return new TeammateTooltip(pill.Name, NextOf(todo), "Click to show");
        if (pane.Run is { } run) return new TeammateTooltip(pill.Name, RunLabel.Of(pane, run, now).States()[0], "Click to open");
        int index = lead.Teammates.IndexOf(pane);
        string[] keys = index < 0 ? [] : ToggleKeys(index);
        var state = pane.Agent.State;
        var tip = TeammateTooltip.For(pill.Name, state == AgentState.None ? null : AgentStateText.Describe(state, pane.Agent.Tracker.Kind),
            pane.Agent.UsageText, pill.Parked, keys.Length > 0 ? string.Join("+", keys) : null, now - pane.Agent.Tracker.Since);
        if (RunPills<TPane>.ToShowOn(pane) is not { Run: { } itsRun } shown) return tip;
        string text = $"{itsRun.Command} · {(shown.Held ? RunLabel.Of(shown, itsRun, now).States()[^1] : "running")}";
        return tip with { Detail = tip.Detail is { } detail ? $"{detail} · {text}" : text };
    }

    /// <param name="first">The first pill shown (the strip scrolled with the wheel); the ones before it are hidden as well.</param>
    private void DrawPills(DrawList dl, TPane lead, List<TPane> list, int first, float x, PillRow row)
    {
        int shown = first;
        while (shown < list.Count && DrawPill(dl, list[shown], ref x, row)) shown++;
        var (strip, _, alpha, _) = row;
        // Hidden: the ones scrolled past (before first) and the ones that didn't fit (from shown on).
        int hidden = first + list.Count - shown;
        bool waiting = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (i >= first && i < shown) continue;
            PillOf(list[i])!.PillRect = default;
            waiting |= PaneWaiting(list[i]);
        }
        if (hidden > 0) DrawMore(dl, lead, hidden, waiting, x, strip, alpha);
    }

    /// <summary>Hook from the wheel (before the panes get it): over a strip that overflows, scrolls its pills one per notch.</summary>
    public bool HandleWheel(int notches, float x, float y)
    {
        foreach (var (lead, strip, count) in _overflowing)
        {
            if (!strip.Contains(x, y)) continue;
            if (notches == 0) return true; // a trackpad still adding up to a notch
            int first = StripScroll.Clamp(_stripFirst.GetValueOrDefault(lead.Id) - notches, count);
            _stripFirst[lead.Id] = first;
            window.Redraw();
            return true;
        }
        return false;
    }

    /// <summary>"+N" for the pills that don't fit: a button that lists them; red when one of them waits for the user or failed.</summary>
    private void DrawMore(DrawList dl, TPane lead, int hidden, bool waiting, float x, RectF strip, float alpha)
    {
        var th = window.Theme;
        float px = PillPx;
        string label = TeammateMorePills.Label(hidden);
        float h = MathF.Min(MathF.Round(th.S(19)), MathF.Round(strip.H - th.S(7)));
        float w = MathF.Round(dl.Measure(label, px) + th.S(14));
        var r = new RectF(MathF.Round(x), MathF.Round(strip.Y + MathF.Min(th.S(8), MathF.Max(0, strip.H - h))), w, h);
        _moreButtons.Add((lead, r));
        bool hover = ReferenceEquals(_hoverMore, lead);
        uint fg = hover ? th.PanelFg : th.Muted;
        if (waiting) fg = th.Danger;
        if (hover || waiting) dl.Panel(r, h / 2, Colors.Mix(th.PanelBg, fg, hover ? 0.18f : 0.10f), 0.96f * alpha, Colors.Mix(th.PanelBg, fg, 0.6f), alpha);
        dl.Text(label, r.X + th.S(7), Widgets.Baseline(dl, px, r.Y, h), px, fg, alpha);
    }

    /// <summary>The "+N" button under (x, y): its lead.</summary>
    private TPane? MoreAt(float x, float y)
    {
        foreach (var (lead, r) in _moreButtons)
            if (r.Contains(x, y)) return lead;
        return null;
    }

    /// <summary>Clicking "+N": a menu of the panes without a pill on screen; picking one opens it (or parks an opened one).</summary>
    private void OpenMoreMenu(TPane lead, float x, float y) => OpenTeamMenu(lead, TeamRoster.WithoutPill(lead.StripPanes, PaneHasPill), x, y);

    /// <summary>A menu of <paramref name="panes"/> (the +N list, or ShowTeammates' whole team): a click or Enter opens or parks one.</summary>
    private void OpenTeamMenu(TPane lead, IEnumerable<TPane> panes, float x, float y)
    {
        var items = new List<ContextMenu.Item>();
        foreach (var p in panes)
        {
            if (p.Teammate is { } t) items.Add(TeammateItem(lead, p, t));
            else if (p.Run is { } run) items.Add(RunItem(p, run));
        }
        if (items.Count > 0) window.OpenMenu(items, x, y);
    }

    private ContextMenu.Item RunItem(TPane pane, RunPane run)
    {
        string state = run.Todo is { } todo ? todo.List.Progress : RunLabel.Of(pane, run, Now).States()[^1];
        return new ContextMenu.Item($"{run.Command} · {state}", Icons.SplitRight, null, () => IfInLayout(pane, Toggle));
    }

    private ContextMenu.Item TeammateItem(TPane lead, TPane pane, Teammate t)
    {
        string state = pane.Agent.State == AgentState.None ? "" : " · " + AgentStateText.Describe(pane.Agent.State, pane.Agent.Tracker.Kind);
        string[] keys = ToggleKeys(lead.Teammates.IndexOf(pane));
        return new ContextMenu.Item((t.Parked ? "" : "Park ") + t.Name + state, t.Parked ? Icons.SplitRight : Icons.Close,
            keys.Length > 0 ? string.Join("+", keys) : null, () => IfInLayout(pane, Toggle));
    }

    /// <summary>Right click on a pill: open or focus and park it, copy its name, or end it (asking first, like closing a pane).</summary>
    private void OpenPillMenu(TPane pane, float x, float y)
    {
        if (pane.Run is { Todo: not null })
        {
            window.OpenMenu([new("Show", Icons.SplitRight, null, () => IfInLayout(pane, Open)), InTemporaryTab(pane), new("Close", Icons.Close, null, () => IfInLayout(pane, window.RequestClose))], x, y);
            return;
        }
        if (pane.Run is { } run)
        {
            window.OpenMenu([new("Open beside its caller", Icons.SplitRight, null, () => IfInLayout(pane, Open)), InTemporaryTab(pane),
                new("Copy command", Icons.Copy, null, () => window.CopyText(run.Command, "Command")), ContextMenu.Item.Separator,
                new("Close…", Icons.Error, null, () => IfInLayout(pane, window.RequestClose))], x, y);
            return;
        }
        if (pane.Teammate is not { } t) return;
        string? shortcut = PillShortcut(t, pane);
        var items = new List<ContextMenu.Item>();
        if (t.Parked) items.Add(new("Open beside the lead", Icons.SplitRight, shortcut, () => IfInLayout(pane, Open)));
        else
        {
            items.Add(new("Focus", Icons.Eye, null, () => FocusIfShown(pane)));
            items.Add(new("Park", Icons.Close, shortcut, () => IfInLayout(pane, Park)));
        }
        items.Add(InTemporaryTab(pane));
        string name = t.Name;
        items.Add(new("Copy name", Icons.Copy, null, () => window.CopyText(name, "Teammate name")));
        items.Add(ContextMenu.Item.Separator);
        items.Add(new("End teammate…", Icons.Error, null, () => IfInLayout(pane, window.RequestClose)));
        window.OpenMenu(items, x, y);
    }

    private ContextMenu.Item InTemporaryTab(TPane pane) => new("Open in a temporary tab", Icons.Window, null, () => IfInLayout(pane, Temporary.Open), Temporary.CanOpen(pane));

    /// <summary>The ToggleAgentPane shortcut for a pill's teammate ("Ctrl+Shift+2"), or null when it has none.</summary>
    private string? PillShortcut(Teammate t, TPane pane)
    {
        if (window.FindPane(t.LeadId) is not { } lead) return null;
        int i = lead.Teammates.IndexOf(pane);
        if (i < 0) return null;
        string[] keys = ToggleKeys(i);
        return keys.Length > 0 ? string.Join("+", keys) : null;
    }

    /// <summary>The keys bound to ToggleAgentPane for the lead's teammate at <paramref name="index"/>.</summary>
    private string[] ToggleKeys(int index) => window.ShortcutFor(new ActionSpec(ToggleAgentPaneAction, (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A menu action on <paramref name="pane"/>, done only while it is still in the window (the menu may outlive it).</summary>
    private void IfInLayout(TPane pane, Action<TPane> action)
    {
        if (window.Layout.Contains(pane)) action(pane);
    }

    private void FocusIfShown(TPane pane)
    {
        if (window.Layout.Contains(pane) && !pane.LayoutHidden) window.Focus(pane);
    }

    private static readonly Func<TPane, bool> PaneHasPill = p => PillOf(p)!.PillRect.W > 0;

    private float PillPx => window.Theme.UiPx * 0.78f;

    /// <summary>How wide this pane's pills are together, for right-aligning them (all of them; ones that don't fit start at the left).</summary>
    private float PillsWidth(DrawList dl, TPane pane, bool compact)
    {
        float total = 0;
        var list = pane.StripPanes;
        for (int i = 0; i < list.Count; i++) total += PillWidth(dl, list[i], PillOf(list[i])!, compact) + window.Theme.S(6);
        return MathF.Max(0, total - window.Theme.S(6));
    }

    /// <summary>The widest a name gets in a pill (about 20 characters); a longer one ends in "…".</summary>
    private float MaxNameWidth => MathF.Round(window.Theme.S(150));

    /// <param name="compact">Just the name: the dot shows the state (the strip has no room for the full labels).</param>
    private float PillWidth(DrawList dl, TPane pane, PanePill t, bool compact)
    {
        var th = window.Theme;
        float px = PillPx;
        if (t is RunPill list && pane.Run!.Todo is { } todo) list.RefreshLabel(todo.List);
        else if (t is RunPill run) run.RefreshLabel(RunLabel.Of(pane, pane.Run!, Now));
        else pane.Teammate!.RefreshLabel(pane.Agent.State, pane.Agent.Tracker.Kind);
#pragma warning disable S1244 // A cache key: t.LabelPx is exactly the last px, and any difference means measure again.
        if (t.LabelPx != px)
#pragma warning restore S1244
        {
            t.LabelPx = px;
            t.LabelWidth = dl.Measure(t.Label, px);
            t.ShortName = dl.Ellipsize(t.Name, px, MaxNameWidth);
            t.NameWidth = dl.Measure(t.ShortName, px);
            t.StateWidth = MathF.Max(0, t.LabelWidth - dl.Measure(t.Name, px));
        }
        float text = compact ? t.NameWidth : t.NameWidth + t.StateWidth;
        if (RunPills<TPane>.ToShowOn(pane) is not null) text += PillIcon + th.S(5);
        return MathF.Round(th.S(9) + MarkWidth(t) + th.S(6) + text + th.S(7) + PillIcon + th.S(7));
    }

    private float PillIcon => MathF.Round(PillPx * 1.1f);

    /// <summary>What a pill starts with: a teammate's state is a dot, a command's an icon (▶ ✓ ✗), which reads without color.</summary>
    private float MarkWidth(PanePill t) => t is RunPill ? PillIcon : MathF.Round(window.Theme.S(7));

    /// <summary>A lead's pill strip as one draw sees it: its rectangle, whether pills show just names, the opacity and the time.</summary>
    private readonly record struct PillRow(RectF Strip, bool Compact, float Alpha, long Time);

    /// <summary>One pill: status, name in its color, state, and ⊞ (open) / ✕ (park). False when it doesn't fit.</summary>
    private bool DrawPill(DrawList dl, TPane pane, ref float x, PillRow row)
    {
        var strip = row.Strip;
        var th = window.Theme;
        var t = PillOf(pane)!;
        float w = PillWidth(dl, pane, t, row.Compact);
        float h = MathF.Min(MathF.Round(th.S(19)), MathF.Round(strip.H - th.S(7)));
        if (t is RunPill timed) timed.TimeOnScreen = false;
        if (!PillFit.Fits(x, w, strip.Right - th.S(6)))
        {
            t.PillRect = default;
            return false;
        }
        // More room above the pills than below: the line along the strip's top edge would otherwise crowd them.
        var r = new RectF(MathF.Round(x), MathF.Round(strip.Y + MathF.Min(th.S(8), MathF.Max(0, strip.H - h))), w, h);
        t.PillRect = r;
        if (ReferenceEquals(_hoverPill, t)) _hoverStrip = strip;
        x += w + th.S(6);

        DrawPillIn(dl, pane, t, row);
        return true;
    }

    private void DrawPillIn(DrawList dl, TPane pane, PanePill t, PillRow row)
    {
        var (_, compact, alpha, now) = row;
        var th = window.Theme;
        var r = t.PillRect;
        float px = PillPx, h = r.H;
        uint tc = PillColor(pane);
        bool open = !t.Parked;
        float hover = ReferenceEquals(_hoverPill, t) ? t.Hover.Value(now) : 0;
        uint bg = Colors.Mix(th.PanelBg, tc, open ? 0.26f + 0.08f * hover : 0.10f + 0.12f * hover);
        float borderMix = open ? 0.85f : 0.40f + 0.35f * hover;
        uint border = pane.Agent.State == AgentState.Waiting && t is Teammate ? th.Danger : Colors.Mix(th.PanelBg, tc, borderMix);
        dl.Panel(r, h / 2, bg, 0.96f * alpha, border, alpha);
        dl.PushClip(r);
        float b = Widgets.Baseline(dl, px, r.Y, h);
        DrawMark(dl, pane, t, new PillMark(r.X + th.S(9), r.Y + h / 2, b, alpha, now));
        float tx = r.X + th.S(9) + MarkWidth(t) + th.S(6);
        // The name in the pill's color, " · working" muted: one cached string, drawn in two colors.
        int nameLen = Math.Min(t.Name.Length, t.Label.Length);
        var (name, state) = TextColors(pane, tc, bg);
        tx += DrawSpan(dl, t.ShortName, tx, b, px, name, alpha);
        if (!compact) tx += DrawSpan(dl, t.Label.AsSpan(nameLen), tx, b, px, state, alpha);
        if (t is RunPill drawn) drawn.TimeOnScreen = !compact && !pane.Held && pane.Run!.Todo is null;
        if (RunPills<TPane>.ToShowOn(pane) is { } run)
        {
            var (icon, color) = RunPills<TPane>.Look(th, run);
            dl.Glyph(icon, tx + th.S(5), b, px, color, alpha);
        }
        int glyph = open ? Icons.Close : Icons.SplitRight;
        float ga = open ? 0.55f + 0.45f * hover : 0.25f + 0.6f * hover;
        dl.Glyph(glyph, r.Right - th.S(7) - PillIcon, b, px, open ? th.PanelFg : tc, ga * alpha);
        dl.PopClip();
    }

    /// <summary>A pill's name and state. A command's state is a time or an exit status, there to be read: 4.5:1 on the pill, in light themes too.</summary>
    private (uint Name, uint State) TextColors(TPane pane, uint pill, uint background)
    {
        var th = window.Theme;
        if (pane.Teammate is not null) return (Colors.Mix(th.PanelFg, pill, 0.55f), th.Muted);
        return (Contrast.Adjust(th.PanelFg, background, 4.5f), Contrast.Adjust(RunPills<TPane>.HasFailed(pane) ? th.Danger : th.Muted, background, 4.5f));
    }

    private uint PillColor(TPane pane) => pane.Teammate is { } t ? TeammateColor(t) : RunPills<TPane>.Look(window.Theme, pane).Color;

    /// <summary>Where a pill's mark goes: its left edge, the pill's middle and the text's baseline.</summary>
    private readonly record struct PillMark(float X, float Middle, float Baseline, float Alpha, long Time);

    private void DrawMark(DrawList dl, TPane pane, PanePill t, PillMark at)
    {
        var th = window.Theme;
        if (t is RunPill)
        {
            var (icon, color) = RunPills<TPane>.Look(th, pane);
            dl.Glyph(icon, at.X, at.Baseline, PillPx, color, at.Alpha);
            return;
        }
        float dot = MarkWidth(t), cx = at.X + dot / 2;
        if (pane.Agent.State == AgentState.None)
            dl.RoundRect(new RectF(MathF.Round(cx - dot / 2), MathF.Round(at.Middle - dot / 2), dot, dot), dot / 2, PillColor(pane), 0.9f * at.Alpha);
        else AgentBadge.Dot(dl, th, pane.Agent.State, new AgentBadge.DotSpot(cx, at.Middle, dot), at.Alpha, at.Time);
    }

    /// <summary>Draws part of a string without allocating one for it.</summary>
    private static float DrawSpan(DrawList dl, ReadOnlySpan<char> text, float x, float baseline, float px, uint rgb, float a)
    {
        float pen = x;
        int end = text.Length;
        int i = 0;

        while (i < end)
        {
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < end) cp = char.ConvertToUtf32(text[i], text[++i]);
            pen += dl.Glyph(cp, pen, baseline, px, rgb, a);
            i++;
        }
        return pen - x;
    }

    /// <summary>Hook from IsAnimating: pill hover fades.</summary>
    public bool IsAnimating(long now) => _hoverPill is { } t && (t.Hover.IsAnimating(now) || TooltipFading(now));

    private bool TooltipFading(long now) => now - _hoverAt is >= TooltipDelayMs and < TooltipDelayMs + TooltipFadeMs;

    /// <summary>Hook from the loop's wake-up: when a resting pointer's tooltip is due.</summary>
    public int WakeMs(long now)
    {
        if (_hoverPill is null || _hoverPane is not { } pane) return int.MaxValue;
        if (now - _hoverAt < TooltipDelayMs) return (int)Math.Max(1, _hoverAt + TooltipDelayMs - now);
        // The tooltip shows how long the state has lasted: redraw when that ticks over to the next second.
        return pane.Agent.State == AgentState.None ? int.MaxValue : (int)(1000 - (now - pane.Agent.Tracker.Since) % 1000);
    }

    // ==== Input ================================================================================

    /// <summary>The pill under (x, y) on screen, and its pane.</summary>
    private (TPane Pane, PanePill Pill)? PillAt(float x, float y)
    {
        foreach (var pane in window.VisiblePanes())
        {
            if (pane.StripPx <= 0) continue;
            var t = pane.Target;
            if (y < t.Bottom - pane.StripPx || y >= t.Bottom || x < t.X || x >= t.Right) continue;
            if (PillIn(pane, x, y) is { } hit) return hit;
        }
        return null;
    }

    private static (TPane Pane, PanePill Pill)? PillIn(TPane pane, float x, float y)
    {
        foreach (var p in pane.StripPanes)
        {
            var pill = PillOf(p)!;
            if (pill.PillRect.W > 0 && pill.PillRect.Contains(x, y)) return (p, pill);
        }
        return null;
    }

    /// <summary>Whether (x, y) is on a strip (clicks there don't reach the program or start a selection).</summary>
    private bool OnStrip(float x, float y)
    {
        foreach (var pane in window.VisiblePanes())
        {
            var t = pane.Target;
            if (pane.StripPx > 0 && x >= t.X && x < t.Right && y >= t.Bottom - pane.StripPx && y < t.Bottom) return true;
        }
        return false;
    }

    /// <summary>Hook from OnMouseMove: hovering a pill.</summary>
    public bool MouseMove(float x, float y, long now)
    {
        var more = MoreAt(x, y);
        if (!ReferenceEquals(more, _hoverMore))
        {
            _hoverMore = more;
            window.Redraw();
        }
        var hitPair = more is null ? PillAt(x, y) : null;
        var hit = hitPair?.Pill;
        if (!ReferenceEquals(hit, _hoverPill))
        {
            _hoverPane = hitPair?.Pane;
            _hoverLead = null;
            _hoverAt = now;
            _hoverPill?.Hover.Set(0, now, window.Anim);
            _hoverPill = hit;
            if (hit is not null)
            {
                hit.Hover.Snap(0);
                hit.Hover.Set(1, now, window.Anim);
            }
            window.Redraw();
        }
        if (hit is not null || more is not null) { window.PointerCursor(); return true; }
        if (OnStrip(x, y)) { window.DefaultCursor(); return true; }
        return false;
    }

    /// <summary>Hook from OnMouseDown: a click on a pill opens or parks that teammate, or opens that command pane.</summary>
    public bool MouseDown(byte button, float x, float y)
    {
        if (MoreAt(x, y) is { } lead)
        {
            if (button == Sdl.BUTTON_LEFT) OpenMoreMenu(lead, x, y);
            return true;
        }
        if (PillAt(x, y) is { } hit)
        {
            _hoverAt = long.MinValue / 2; // a click: no tooltip popping up over what it opened
            _hoverPill?.Hover.Snap(0);
            _hoverPill = null;
            _hoverPane = null;
            if (button == Sdl.BUTTON_LEFT) Toggle(hit.Pane);
            else if (button == Sdl.BUTTON_RIGHT) OpenPillMenu(hit.Pane, x, y);
            return true;
        }
        return OnStrip(x, y);
    }

    /// <summary>Debug script steps: <c>pillhover:N</c> moves the pointer onto the n-th pill of the current lead, else of the tab's first pane with a strip (0: off it), <c>pillclick:N</c> clicks it.</summary>
    public bool RunScriptStep(string kind, string arg, long now, IScriptPointer pointer)
    {
        if (kind is not ("pillhover" or "pillclick")) return false;
        if ((CurrentLead() ?? window.Layout.LeafList.Find(p => p.StripPanes.Count > 0)) is not { } lead || !int.TryParse(arg, out int n) || n < 0 || n > lead.StripPanes.Count) return true;
        if (n == 0) { MouseMove(-1, -1, now); return true; }
        var r = PillOf(lead.StripPanes[n - 1])!.PillRect;
        if (r.W <= 0) return true;
        float x = r.X + r.W / 2, y = r.Y + r.H / 2;
        if (kind == "pillclick") pointer.ScriptClick(x, y, now); // moves there first, like the mouse would
        else pointer.ScriptMouseMove(x, y, now);
        return true;
    }
}

/// <summary>The "+N" labels for pills that don't fit; outside the generic class so there is one array.</summary>
internal static class TeammateMorePills
{
    private static readonly string[] Labels = ["+1", "+2", "+3", "+4", "+5", "+6", "+7", "+8", "+9"];

    public static string Label(int n) => n <= 9 ? Labels[n - 1] : "+" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A pill's tooltip text (outside the generic class so it is testable on its own).</summary>
internal readonly record struct TeammateTooltip(string Title, string? Detail, string Hint)
{
    /// <param name="state">"working", "waiting for you" …; null when there's no agent state.</param>
    /// <param name="usage">"$0.42 · 31% context", or empty.</param>
    /// <param name="stateMs">How long the state has lasted: "working · 4m 12s".</param>
    public static TeammateTooltip For(string name, string? state, string usage, bool parked, string? shortcut, long stateMs = -1)
    {
        if (state is not null && stateMs >= 0) state += " · " + Elapsed(stateMs);
        string? detail = (state, usage.Length > 0) switch
        {
            (null, false) => null,
            (null, true) => usage,
            ({ } s, false) => s,
            ({ } s, true) => s + " · " + usage,
        };
        string hint = (parked ? "Click to open beside the lead" : "Click to park") + (shortcut is null ? "" : " · " + shortcut);
        return new TeammateTooltip(name, detail, hint);
    }

    /// <summary>"12s", "4m 12s", "1h 05m": short, and precise where it matters.</summary>
    public static string Elapsed(long ms)
    {
        long s = Math.Max(0, ms) / 1000;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        if (s < 60) return s.ToString(c) + "s";
        if (s < 3600) return string.Create(c, $"{s / 60}m {s % 60:00}s");
        return string.Create(c, $"{s / 3600}h {s / 60 % 60:00}m");
    }
}

/// <summary>How a lead's strip fits its pills: full labels when they fit, else names only (the dot shows the state), else "+N" as well.</summary>
internal readonly record struct PillFit(bool Compact, bool Overflow)
{
    public static PillFit Choose(float fullWidth, float compactWidth, float room) =>
        fullWidth <= room ? new(false, false) : new(true, compactWidth > room);

    /// <summary>
    /// Whether a pill <paramref name="width"/> wide, starting at <paramref name="x"/>, ends by <paramref name="limit"/>.
    /// Half a pixel of slack: a row that fits is right-aligned to end exactly at the limit, and with a fractional pane
    /// position (scale 1.5) float rounding can put its end a hair past it, which sent a pill that fits behind "+1".
    /// </summary>
    public static bool Fits(float x, float width, float limit) => x + width <= limit + 0.5f;
}

/// <summary>Where a scrolled strip starts: wheel down moves on to later pills; at least one pill stays shown.</summary>
internal static class StripScroll
{
    public static int Clamp(int first, int count) => Math.Clamp(first, 0, Math.Max(0, count - 1));
}
