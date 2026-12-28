using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Teammates;

/// <summary>
/// Which command panes (`erikterm cli run`, <see cref="RunPane"/>) are on screen and which are pills in the strip below
/// the pane that asked for them, their caller. A caller has at most one on screen: what it runs next to one that still
/// runs starts as a pill, and opening a pill minimizes the one shown. One the user kept (K) is an ordinary pane and
/// doesn't count. While the caller itself is hidden (a parked teammate) so are its command panes. The strip and its
/// pills are WindowTeammates'; a minimized pane is set aside in the layout tree, next to its caller, at the size it
/// has when it opens. A caller in another tab, or outside erikterm, has no strip here: nothing can be minimized then.
/// </summary>
internal sealed class RunPills<TPane>(ITeammateWindow<TPane> window) where TPane : class, ITeammatePane<TPane>
{
    private readonly List<(TPane Pane, RectI Rect)> _rects = [];

    private static long Now => Environment.TickCount64;

    // ==== Layout ===============================================================================

    /// <summary>
    /// Hook from <see cref="WindowTeammates{TPane}.Sync"/>, before a tab is laid out: finds each command pane's caller,
    /// hides those of a hidden caller and puts the minimized ones in its strip. Without a caller in the tab one opens,
    /// unless it is about to close with its caller (Windowing/RunPaneFlow.cs).
    /// </summary>
    public void Sync(LayoutTree<TPane> layout)
    {
        foreach (var p in layout.LeafList)
        {
            if (p.Run is not { } run) continue;
            var caller = Caller(layout, p);
            run.Pill.LeadId = caller?.Id ?? 0;
            if (caller is null) run.Pill.Parked &= Leaves(layout, p, run);
            else run.Pill.Parked |= caller.LayoutHidden && !run.Pinned;
            if (run.Pill.Parked && caller is not null) AddTo(caller.StripPanes, p);
        }
    }

    /// <summary>After the teammates, the oldest first: in the layout each new one is next to the caller, before the others.</summary>
    private static void AddTo(List<TPane> strip, TPane pane)
    {
        int at = strip.Count;
        while (at > 0 && strip[at - 1].LayoutAside && strip[at - 1].Id > pane.Id) at--;
        strip.Insert(at, pane);
    }

    private bool Leaves(LayoutTree<TPane> layout, TPane pane, RunPane run) =>
        (pane.Held || run.Todo is not null) && !run.Pinned && run.Caller is { } id && !window.IsPaneOpen(id) && TeamRoster.FirstShown(layout) is not null;

    private static TPane? Caller(LayoutTree<TPane> layout, TPane pane) =>
        pane.Run?.Caller is { } id ? layout.LeafList.Find(p => p.Id == id && !ReferenceEquals(p, pane)) : null;

    /// <summary>The caller's command pane on screen; null: none, or only ones the user kept.</summary>
    private static TPane? ShownOf(LayoutTree<TPane> layout, TPane caller) =>
        layout.LeafList.Find(p => p is { LayoutHidden: false, Run: { TakesTurns: true } run } && run.Caller == caller.Id);

    /// <summary>Hook from <see cref="WindowTeammates{TPane}.SizeParked"/>: a minimized pane has the size it gets when it is opened.</summary>
    public void SizeMinimized(LayoutTree<TPane> layout, RectI bounds, Action<TPane, RectI> size)
    {
        foreach (var p in layout.LeafList)
            if (p.LayoutAside && RectWith(layout, bounds, p, Caller(layout, p)) is { } r) size(p, r);
    }

    /// <summary>The place <paramref name="caller"/> has while none of its command panes shows: what a new one splits.</summary>
    public RectI RoomOf(LayoutTree<TPane> layout, TPane caller) => RectWith(layout, window.ContentBounds(), caller, caller) ?? caller.Target;

    /// <summary><paramref name="pane"/>'s rectangle with it and <paramref name="caller"/> on screen, and no other command pane of that caller.</summary>
    private RectI? RectWith(LayoutTree<TPane> layout, RectI bounds, TPane pane, TPane? caller)
    {
        layout.Layout(bounds, window.LayoutGap, _rects, p => ReferenceEquals(p, pane) || ReferenceEquals(p, caller)
            || (!p.LayoutHidden && !(p.Run is { TakesTurns: true } run && run.Caller == caller?.Id)));
        int i = _rects.FindIndex(x => ReferenceEquals(x.Pane, pane));
        return i < 0 ? null : _rects[i].Rect;
    }

    // ==== A run starts (WindowFeatures/WindowRuns.cs) ============================================

    /// <summary>
    /// Whether a run of <paramref name="caller"/> starts as a pill: the caller is hidden itself, the user minimized its
    /// last one, or another one is on screen. With a side asked for (<paramref name="placed"/>) the new one takes the
    /// screen instead, unless the user is in the other one.
    /// </summary>
    /// <param name="focused">The tab's focused pane.</param>
    /// <param name="reused">The pane it will use again; null: a new one.</param>
    public bool StartsMinimized(LayoutTree<TPane> layout, TPane caller, TPane focused, TPane? reused, bool placed)
    {
        if (caller.LayoutHidden || caller.RunsMinimized) return true;
        if (ShownOf(layout, caller) is not { } shown || ReferenceEquals(shown, reused)) return false;
        return !placed || ReferenceEquals(shown, focused);
    }

    /// <summary>Makes room for one that takes the screen: the caller's other one becomes a pill (the caller of this lays out). It is returned, to undo that.</summary>
    public TPane? MinimizeShown(LayoutTree<TPane> layout, TPane caller)
    {
        var shown = ShownOf(layout, caller);
        if (shown is not null) shown.Run!.Pill.Parked = true;
        return shown;
    }

    // ==== Minimize / open ========================================================================

    /// <summary>
    /// The user minimizes a command pane; it keeps running, and its caller's next runs start as pills until the user
    /// opens one. The focus, if it had it, goes to the caller. False when it has no strip to go to.
    /// </summary>
    public bool Minimize(TPane pane)
    {
        var layout = window.Layout;
        if (pane.Run is not { Pill: { Parked: false } pill } run || !layout.Contains(pane) || Caller(layout, pane) is not { } caller) return false;
        pill.Parked = true;
        if (run.Todo is { } todo) todo.ClosesLater = false;
        pill.Hover.Snap(0);
        if (run.TakesTurns) caller.RunsMinimized = true;
        if (window.Zoomed == pane) window.DropZoom(Now);
        if (window.Focused == pane) window.Focus(caller.LayoutHidden ? TeamRoster.FirstShown(layout) ?? caller : caller);
        window.ApplyLayout(animate: true);
        return true;
    }

    /// <summary>
    /// The user closes a to-do list with a page that waits for answers: nothing else would show that a program waits, so
    /// the list becomes a pill instead. True then; false when it can close. Closing the pill closes it.
    /// </summary>
    public bool HideWaiting(TPane pane)
    {
        if (pane.Run?.Todo is not { WaitsOn: not null } todo || !Minimize(pane)) return false;
        todo.ClosesLater = true;
        return true;
    }

    /// <summary>The user opens a pill of the active tab: beside its caller, in place of the one shown, with the focus.</summary>
    public void Open(TPane pane)
    {
        var layout = window.Layout;
        if (!pane.LayoutAside || !layout.Contains(pane)) return;
        if (Caller(layout, pane) is { } caller)
        {
            if (caller.LayoutHidden) window.Focus(caller); // a parked teammate opens first
            if (pane.Run!.TakesTurns) MinimizeShown(layout, caller);
            if (pane.Run.Todo is null) caller.RunsMinimized = false;
        }
        Reveal(window, pane, pane.Run!.Pill);
        window.Focus(pane);
    }

    /// <summary>A pill whose pane runs something new, with nothing in the way any more: it opens without the focus. Any tab.</summary>
    public void Show(TPane pane, bool active)
    {
        if (pane.Run is not { Pill: { Parked: true } pill }) return;
        if (active) Reveal(window, pane, pill);
        else
        {
            pill.Parked = false;
            window.ResizeBackgroundTabs();
        }
    }

    /// <summary>A hidden pane takes its room again, growing out of its pill.</summary>
    public static void Reveal(ITeammateWindow<TPane> window, TPane pane, PanePill pill)
    {
        pill.Parked = false;
        if (window.Zoomed is not null) window.SetZoom(null);
        pane.Rect.Snap(pill.PillRect.W > 0 ? pill.PillRect : new RectF(pane.Target.X, pane.Target.Y, 1, 1));
        pane.Appear.Snap(0);
        pane.Appear.Set(1, Now, window.Anim * 1.5f);
        pane.Focus.Snap(0);
        window.ApplyLayout(animate: true);
    }

    // ==== Action and palette =====================================================================

    public const string ToggleAction = "ToggleRunPane";

    /// <summary>
    /// ToggleRunPane: minimizes the focused command pane, or the one of the focused pane; else opens a pill, a failed
    /// one before the newest. From any other pane it does this for the tab's first caller that has one.
    /// </summary>
    public void Toggle()
    {
        var focused = window.Focused;
        if (focused.Run is { Todo: null } && Minimize(focused)) return;
        if (ToggleOf(focused)) return;
        if (window.Layout.LeafList.ToList().Exists(p => !ReferenceEquals(p, focused) && ToggleOf(p))) return;
        window.Toast(ToastKind.Info, "No command pane here", "erikterm cli run opens one next to the pane it is called from");
    }

    private bool ToggleOf(TPane caller)
    {
        if (ShownOf(window.Layout, caller) is { } shown) return Minimize(shown);
        if ((caller.StripPanes.FindLast(HasFailed) ?? caller.StripPanes.FindLast(p => p is { LayoutAside: true, Run.Todo: null })) is not { } pill) return false;
        Open(pill);
        return true;
    }

    /// <summary>Palette entries: the action, and one per command pane of the tab.</summary>
    public void AddCommands(List<Command> list)
    {
        AddTodoCommands(list);
        foreach (var p in window.Layout.LeafList)
        {
            if (p.Run is not { Todo: null, Pill: { LeadId: > 0 } pill } run) continue;
            string state = RunLabel.Of(p, run, Now).States()[^1];
            list.Add(new Command
            {
                Id = $"run:{p.Id}", Category = "Pane", Title = (pill.Parked ? "Open command pane: " : "Minimize command pane: ") + $"{run.Command}  ({state})",
                Icon = pill.Parked ? Icons.SplitRight : Icons.ChromeMinimize, Run = () => ToggleOne(p),
            });
        }
        if (list.Count == 0 || !list[^1].Id.StartsWith("run:", StringComparison.Ordinal)) return;
        list.Add(new Command
        {
            Id = "run", Category = "Pane", Title = "Minimize or Open Command Pane", Icon = Icons.ChromeMinimize,
            Shortcut = window.ShortcutFor(new ActionSpec(ToggleAction, null)), Run = Toggle,
        });
    }

    public const string ToggleTodoAction = "ToggleTodoPane", CloseTodoAction = "CloseTodoPane";

    /// <summary>The to-do list the actions are for: the focused one, else the focused pane's own, else the tab's first.</summary>
    private TPane? CurrentTodo()
    {
        var focused = window.Focused;
        if (focused.Run?.Todo is not null) return focused;
        TPane? first = null;
        foreach (var p in window.Layout.LeafList)
        {
            if (p.Run is not { Todo: not null } run) continue;
            if (run.Caller == focused.Id) return p;
            first ??= p;
        }
        return first;
    }

    /// <summary>ToggleTodoPane: hides the list (its pill stays below the pane it belongs to) or shows it again.</summary>
    public void ToggleTodo() => WithTodo(ToggleOne);

    /// <summary>CloseTodoPane: closes the list; its program may open one with another title.</summary>
    public void CloseTodo() => WithTodo(window.RequestClose);

    private void WithTodo(Action<TPane> act)
    {
        if (CurrentTodo() is { } pane) act(pane);
        else window.Toast(ToastKind.Info, "No todo list here", "erikterm cli todo opens one next to the pane it is called from");
    }

    private void AddTodoCommands(List<Command> list)
    {
        if (CurrentTodo() is not { Run: { } run }) return;
        if (run.Pill.LeadId > 0) Add(ToggleTodoAction, run.Pill.Parked ? "Show Todo List" : "Hide Todo List", run.Pill.Parked ? Icons.Eye : Icons.ChromeMinimize, ToggleTodo);
        Add(CloseTodoAction, "Close Todo List", Icons.Close, CloseTodo);

        void Add(string action, string title, int icon, Action act) => list.Add(new Command
        {
            Id = action, Category = "Pane", Title = $"{title}: {run.Command}", Icon = icon, Shortcut = window.ShortcutFor(new ActionSpec(action, null)), Run = act,
        });
    }

    /// <summary>A click on the pill, or its palette entry.</summary>
    public void ToggleOne(TPane pane)
    {
        if (!window.Layout.Contains(pane)) return;
        if (pane.LayoutHidden) Open(pane);
        else Minimize(pane);
    }

    // ==== What pills show ========================================================================

    public static bool HasFailed(TPane pane) => pane is { LayoutAside: true, Held: true, ExitCode: not 0 };

    /// <summary>What a parked teammate's own pill shows of its command panes, which nothing else on screen does: a failed one, else a running one.</summary>
    public static TPane? ToShowOn(TPane teammate) =>
        teammate.LayoutHidden ? teammate.StripPanes.Find(HasFailed) ?? teammate.StripPanes.Find(p => p is { LayoutAside: true, Held: false, Run.Todo: null }) : null;

    public static (int Icon, uint Color) Look(Theme th, TPane pane) => pane switch
    {
        { Run.Todo.WaitsOn: not null } => (Icons.Eye, th.Warning),
        { Run.Todo.List: { } list } => (Icons.Check, list.Current?.State switch { null => th.Success, TodoState.NeedsYou => th.Warning, _ => th.Accent }),
        { Held: false } => (Icons.Play, th.Accent),
        { ExitCode: 0 } => (Icons.Check, th.Success),
        _ => (Icons.Error, th.Danger),
    };
}
