using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Teammates;

/// <summary>
/// "Open in a temporary tab" on a pill: the pane, with the command panes and to-do list it asked for, gets the whole
/// window under a tab of its own in the bar, and is a pill again as soon as the user goes to another tab or pane. Keeping
/// the tab (its pin) makes it an ordinary one (Windowing/TabBarController.cs).
/// <para>
/// Until then no pane moves: they stay in their tab's layout tree, which only shows these (<see cref="Shows"/>), so an
/// agent's tmux commands find its teammates where they were. The window's live state is that tab's all the time.
/// </para>
/// </summary>
internal sealed class TemporaryTab<TPane>(ITeammateWindow<TPane> window) where TPane : class, ITeammatePane<TPane>
{
    /// <summary>The bar's id for it: no real tab gets that far.</summary>
    public const int BarId = int.MaxValue;

    public const string ToggleAction = "ToggleTemporaryTab", KeepAction = "KeepTemporaryTab";

    private readonly List<TPane> _opened = []; // its command panes and list that were pills, and are again afterwards
    private bool _wasPill;
    private TPane? _home;

    private static long Now => Environment.TickCount64;

    /// <summary>The pane the tab is for; null: there is no temporary tab.</summary>
    public TPane? Root { get; private set; }

    /// <summary>The pane of the tab behind it that has the focus again afterwards.</summary>
    public TPane? Home => _home is { } home && window.Layout.Contains(home) && !home.LayoutHidden ? home : LeadOf() ?? TeamRoster.FirstShown(window.Layout);

    private TPane? LeadOf() => Root is { } root && PillOf(root) is { LeadId: > 0 } pill && window.FindPane(pill.LeadId) is { LayoutHidden: false } lead ? lead : null;

    public string Title => Root is not { } root ? "" : root.Teammate?.Name ?? root.Run?.Command ?? root.Label;

    private static PanePill? PillOf(TPane pane) => (PanePill?)pane.Teammate ?? pane.Run?.Pill;

    /// <summary>A pane with a pill in a strip on screen can be opened in one.</summary>
    public bool CanOpen(TPane pane) =>
        !ReferenceEquals(pane, Root) && window.Layout.Contains(pane) && PillOf(pane) is { LeadId: > 0 } pill && window.FindPane(pill.LeadId) is { } lead && (!lead.LayoutHidden || ReferenceEquals(lead, Root));

    /// <summary><paramref name="pane"/> is the tab's own pane, or one that it (or a command it runs) asked for.</summary>
    public bool Has(TPane pane)
    {
        if (Root is not { } root) return false;
        var p = pane;
        for (int depth = 0; depth < 8 && p is not null; depth++) // a command can ask for a pane itself
        {
            if (ReferenceEquals(p, root)) return true;
            p = p.Run?.Caller is { } id ? window.FindPane(id) : null;
        }
        return false;
    }

    /// <summary>While the tab is there: whether <paramref name="pane"/> takes room in it.</summary>
    public bool Shows(TPane pane) => !pane.LayoutHidden && Has(pane);

    public void Open(TPane pane)
    {
        if (!CanOpen(pane)) return;
        Leave();
        if (!CanOpen(pane)) return; // it was in the strip of the one that just closed
        var pill = PillOf(pane)!;
        _home = window.Focused;
        Root = pane;
        if (Has(window.Focused)) _home = null; // it was open beside its lead: the lead has the focus afterwards
        (_wasPill, pill.Parked) = (pill.Parked, false);
        pill.Hover.Snap(0);
        // What it asked for comes along: its list, and the newest command when none is on screen.
        _opened.Clear();
        _opened.AddRange(pane.StripPanes.Where(p => p.Run?.Todo is not null));
        if (!window.Layout.LeafList.ToList().Exists(p => p is { LayoutHidden: false, Run.TakesTurns: true } && p.Run.Caller == pane.Id)
            && pane.StripPanes.FindLast(p => p is { LayoutAside: true, Run.TakesTurns: true }) is { } newest) _opened.Add(newest);
        foreach (var p in _opened) p.Run!.Pill.Parked = false;
        if (window.Zoomed is not null) window.DropZoom(Now);
        window.Focus(pane);
        window.ApplyLayout(animate: false);
        FadeIn();
    }

    /// <summary>The tab goes: what was a pill is one again, and the tab behind it has its panes and focus back. Nothing when there is none.</summary>
    public void Leave()
    {
        if (Root is not { } root) return;
        var home = Home;
        Drop();
        if (window.Layout.Contains(root) && PillOf(root) is { LeadId: > 0 } pill && root.Run is not { Pinned: true }) pill.Parked = _wasPill;
        foreach (var p in _opened)
            if (p.Run is { Pinned: false } run && window.Layout.Contains(p)) run.Pill.Parked = true;
        _opened.Clear();
        if (window.Zoomed is not null) window.DropZoom(Now);
        if (home is null || home.LayoutHidden) home = TeamRoster.FirstShown(window.Layout);
        if (home is not null) window.Focus(home);
        window.ApplyLayout(animate: false);
        FadeIn();
    }

    /// <summary>Forgets it without touching a pane: they are closed, or move to a tab of their own.</summary>
    public void Drop() => Root = null;

    private void FadeIn()
    {
        foreach (var p in window.VisiblePanes()) FadeIn(p);
        window.Redraw();
    }

    private void FadeIn(TPane pane)
    {
        pane.Appear.Snap(0);
        pane.Appear.Set(1, Now, window.Anim);
    }

    /// <summary>Hook after the tab's strips were made: without its lead the pane is an ordinary one of the tab, so nothing is temporary any more.</summary>
    public void AfterSync(LayoutTree<TPane> layout)
    {
        if (Root is { } root && ReferenceEquals(layout, window.Layout) && layout.Contains(root) && PillOf(root) is not { LeadId: > 0 }) Drop();
    }

    /// <summary>Hook from closing a pane of the active tab: who has the focus next. Its own pane closed: the tab goes too.</summary>
    public TPane FocusAfter(TPane closed, TPane next)
    {
        if (Root is not { } root) return next;
        if (!ReferenceEquals(closed, root)) return Shows(next) ? next : root;
        var home = Home ?? next;
        Drop();
        _opened.Clear();
        return home;
    }

    // ==== Action and palette =====================================================================

    /// <summary>What the action is for: the focused pane if it has a pill itself, else the first pill below it.</summary>
    private TPane? Candidate() => CanOpen(window.Focused) ? window.Focused : window.Focused.StripPanes.Find(CanOpen);

    /// <summary>ToggleTemporaryTab: opens one, or goes back from it.</summary>
    public void Toggle()
    {
        if (Root is not null) Leave();
        else if (Candidate() is { } pane) Open(pane);
        else window.Toast(ToastKind.Info, "No pill here", "A teammate, a command pane or a todo list opens in a temporary tab");
    }

    public void AddCommands(List<Command> list, Action keep)
    {
        if (Root is not null)
        {
            Add(KeepAction, $"Keep Temporary Tab: {Title}", Icons.Pin, keep);
            Add(ToggleAction, $"Close Temporary Tab: {Title}", Icons.Close, Leave);
        }
        else if (Candidate() is { } pane) Add(ToggleAction, $"Open in a Temporary Tab: {pane.Teammate?.Name ?? pane.Run?.Command ?? pane.Label}", Icons.Window, Toggle);

        void Add(string action, string title, int icon, Action run) =>
            list.Add(new Command { Id = action, Category = "Tab", Title = title, Icon = icon, Shortcut = window.ShortcutFor(new ActionSpec(action, null)), Run = run });
    }
}
