using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Windowing;

/// <summary>
/// The command panes of a window (<see cref="RunPane"/>, opened by WindowFeatures/WindowRuns.cs) once they are there:
/// their frame, the countdown after the program ended, the keys of the last line, and closing them. A close goes through the
/// usual reaping of exited panes, so it works in any tab and moves the focus only if the pane had it. Part of
/// <see cref="ExitHoldFlow"/>, which hands command panes over to this.
/// </summary>
internal sealed class RunPaneFlow(IWindowHost window, Lock gate, Action<Pane> runAgain)
{
    private float _mouseX = -1, _mouseY = -1;
    private long _shown;

    /// <summary>A command pane's program ended: the pane stays, whatever exit_behavior says, until <see cref="Tick"/> or the user closes it.</summary>
    public void Hold(Pane pane)
    {
        pane.Held = true;
        lock (gate) pane.Term.Feed("\e[?25l"u8); // no cursor: nothing reads input there now
        window.Redraw();
    }

    // ---- Time ---------------------------------------------------------------------------------

    /// <summary>Tick hook: panes that are due close, and a new second on screen asks for a frame.</summary>
    public void Tick(long now)
    {
        var tabs = window.Tabs;
        for (int t = 0; t < tabs.Count; t++) TickTab(tabs.Items[t], ReferenceEquals(tabs.Items[t], tabs.Active), now);
        if (now >= _breathAt && Breathing())
        {
            _breathAt = now + BreathFrameMs;
            window.Redraw();
        }
        long shown = Shown(now);
        if (shown == _shown) return;
        _shown = shown;
        window.Redraw();
    }

    /// <summary>As an agent's working dot: about 12 frames a second, and only while such a mark is on screen.</summary>
    private const int BreathFrameMs = 83;
    private long _breathAt;

    /// <summary>A to-do list on screen has a step that is worked on or waits for the user.</summary>
    private bool Breathing() => window.AnimationMs > 0 && window.VisiblePanes().Exists(p => p.Run?.Todo is { Breathes: true } || p.Automations is { Breathes: true });

    private void TickTab(Tab tab, bool active, long now)
    {
        if ((active ? window.Layout : tab.Layout) is not { } layout) return;
        var panes = layout.LeafList;
        var focused = active ? window.Focused : tab.Focused;
        int shown = 0;
        for (int i = 0; i < panes.Count; i++)
            if (!panes[i].LayoutHidden) shown++;
        for (int i = 0; i < panes.Count; i++)
        {
            if (panes[i] is not { Run: { } run } pane) continue;
            bool alone = shown == 0 || (shown == 1 && !pane.LayoutHidden);
            TickPane(pane, run, new Place(active, ReferenceEquals(pane, focused), alone), now);
        }
    }

    /// <summary>Where a pane is: in the tab on screen, its tab's focused pane, the only one its tab shows.</summary>
    private readonly record struct Place(bool OnScreen, bool Focused, bool Alone);

    private void TickPane(Pane pane, RunPane run, Place place, long now)
    {
        bool callerGone = run.Caller is { } caller && !LivePanes.IsOpen(caller);
        if (run.Todo is not null)
        {
            if (callerGone && !pane.Exited) WindowFeatures.WindowTodos.End(pane); // a list without its program says nothing any more
            return;
        }
        if (!pane.Held)
        {
            run.Orphaned |= callerGone;
            return;
        }
        if (place.Alone) run.StopCountDown(); // moved to a tab of its own, or the others closed: a tab never closes by itself
        else if (callerGone && !run.Orphaned && !run.Pinned) Close(pane);
        else if (run.CloseAfter(pane.ExitCode, window.Settings) is not { } after) run.StopCountDown(); // kept, or the settings changed
        else if (run.CountDown(now, after, InUse(pane, place))) Close(pane);
    }

    private bool InUse(Pane pane, Place place) => pane.LayoutHidden ? place.OnScreen && IsOverPill(pane) :
        place.Focused || pane.Selection is not null || pane.Term.ViewOffset > 0 || pane.Vim is not null || (place.OnScreen && IsOver(pane));

    /// <summary>The pointer is over the pane or its frame.</summary>
    private bool IsOver(Pane pane) => window.VisiblePanes().Contains(pane) && RunFrame.Outer(pane.Target, pane.FrameRoom).Contains(_mouseX, _mouseY);

    private bool IsOverPill(Pane pane)
    {
        var rect = pane.Run!.Pill.PillRect;
        return rect.W > 0 && rect.Contains(_mouseX, _mouseY) && window.VisiblePanes().Exists(p => p.StripPx > 0 && p.StripPanes.Contains(pane));
    }

    private void Close(Pane pane)
    {
        pane.Held = false;
        pane.CloseOnExit = true;
        window.Wake(); // the next pass takes it out (TermWindow.ReapExitedPanes)
    }

    /// <summary>Everything the frames and pills on screen count, as one number that changes when any of it does.</summary>
    private long Shown(long now)
    {
        long shown = 0;
        foreach (var pane in Counting())
        {
            var label = RunLabel.Of(pane, pane.Run!, now);
            shown = shown * 31 + pane.Id * 7L + label.Ms / 1000 + (label.ClosesIn ?? 0) * 1_000_003L;
        }
        return shown;
    }

    private readonly List<Pane> _counting = [];

    /// <summary>The command panes a time shows of: those on screen, and pills whose time shows (not one with only its name, or behind "+N").</summary>
    private List<Pane> Counting()
    {
        _counting.Clear();
        var panes = window.VisiblePanes();
        for (int i = 0; i < panes.Count; i++)
        {
            var pane = panes[i];
            if (pane.Run is { Todo: null }) _counting.Add(pane);
            for (int s = 0; pane.StripPx > 0 && s < pane.StripPanes.Count; s++)
                if (pane.StripPanes[s].Run is { Pill.TimeOnScreen: true }) _counting.Add(pane.StripPanes[s]);
        }
        return _counting;
    }

    /// <summary>Until the next second on screen, or until a pane out of sight closes; int.MaxValue without either: then nothing wakes.</summary>
    public int WakeMs(long now)
    {
        long wake = Breathing() ? Math.Max(1, _breathAt - now) : int.MaxValue;
        foreach (var pane in Counting()) wake = Math.Min(wake, NextSecond(pane, pane.Run!, now));
        var tabs = window.Tabs;
        for (int t = 0; t < tabs.Count; t++)
        {
            var panes = (ReferenceEquals(tabs.Items[t], tabs.Active) ? window.Layout : tabs.Items[t].Layout)?.LeafList;
            for (int i = 0; i < (panes?.Count ?? 0); i++)
                if (panes![i].Run?.CloseAt is { } at) wake = Math.Min(wake, Math.Max(1, at - now));
        }
        return (int)wake;
    }

    private static long NextSecond(Pane pane, RunPane run, long now)
    {
        if (!pane.Held) return 1000 - pane.ProgramMs(now) % 1000;
        return run.CloseAt is { } at ? Math.Max(1, (at - now - 1) % 1000 + 1) : int.MaxValue;
    }

    // ---- Input --------------------------------------------------------------------------------

    /// <summary>The focused to-do list: Esc closes it, M hides it, the arrows and page keys scroll it. Whatever else is typed there goes nowhere (TermWindow.WriteInput).</summary>
    public bool TodoKeyDown(Pane pane, RunPane run, uint key)
    {
        if (key == Sdl.K_ESCAPE) Do(pane, run, RunHint.Close);
        else if (key == 'm' && run.Pill.LeadId > 0) Do(pane, run, RunHint.Minimize);
        else if (ScrollStep(run.Todo!.Scroll, key) is { } step) Scroll(run.Todo, step);
        else return false;
        return true;
    }

    /// <summary>How far a key scrolls a list; null: it isn't one that does.</summary>
    private static float? ScrollStep(TodoScroll scroll, uint key) => key switch
    {
        Sdl.K_UP => -scroll.Row,
        Sdl.K_DOWN => scroll.Row,
        Sdl.K_PAGEUP => scroll.Row - scroll.Page,
        Sdl.K_PAGEDOWN => scroll.Page - scroll.Row,
        Sdl.K_HOME => -EndOfList,
        Sdl.K_END => EndOfList,
        _ => null,
    };

    /// <summary>Further than any list is long.</summary>
    private const float EndOfList = 1e6f;

    private void Scroll(TodoView todo, float by)
    {
        if (todo.Scroll.By(by, Environment.TickCount64, window.SmoothScrolling ? window.AnimationMs : 0)) window.Redraw();
    }

    /// <summary>Hook from OnWheel: a to-do list under the pointer scrolls, by <paramref name="notches"/> (parts of one from a trackpad), up when positive.</summary>
    public bool Wheel(float notches, float x, float y)
    {
        if (window.VisiblePanes().Find(p => p.Run?.Todo is not null && p.Target.Contains(x, y))?.Run?.Todo is not { } todo) return false;
        Scroll(todo, -notches * WheelRows * todo.Scroll.Row);
        return true;
    }

    private const int WheelRows = 3;

    /// <summary>The focused pane, its program ended: Enter runs it again, Esc closes it, K keeps it, M minimizes it.</summary>
    public bool KeyDown(Pane pane, RunPane run, uint key)
    {
        switch (key)
        {
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Do(pane, run, RunHint.Again); return true;
            case Sdl.K_ESCAPE: Do(pane, run, RunHint.Close); return true;
            case 'k' when !run.Pinned: Do(pane, run, RunHint.Keep); return true;
            case 'm' when run.Pill.LeadId > 0: Do(pane, run, RunHint.Minimize); return true;
            default: return false;
        }
    }

    private void Do(Pane pane, RunPane run, RunHint hint)
    {
        switch (hint)
        {
            case RunHint.Again: runAgain(pane); break;
            case RunHint.Close:
                if (!window.HideWaitingTodo(pane)) window.ClosePane(pane);
                break;
            case RunHint.Minimize: window.MinimizeRun(pane); break;
            case RunHint.Keep:
                run.Pinned = true;
                run.StopCountDown();
                window.Redraw();
                break;
        }
    }

    /// <summary>Hook from every pointer move, whatever is under it: a pane under the pointer doesn't close.</summary>
    public void PointerAt(float x, float y)
    {
        (_mouseX, _mouseY) = (x, y);
        foreach (var pane in window.VisiblePanes())
        {
            if (pane.Run?.Todo is not { } todo) continue;
            (TodoLine, bool)? hover = TargetIn(todo, x, y) is { } t ? (t.Line, t.Tick) : null;
            if (hover == todo.Hover) continue;
            todo.Hover = hover;
            window.Redraw();
        }
    }

    private (RectF Rect, TodoLine Line, bool Tick)? TargetIn(TodoView todo, float x, float y)
    {
        if (window.PointerBusy) return null;
        foreach (var target in todo.Targets)
            if (target.Rect.Contains(x, y)) return target;
        return null;
    }

    private void OpenLink(Pane pane, RunPane run, TodoLine line)
    {
        if (line.Link is not { } link) return;
        var by = run.Caller is { } id && window.FindPane(id) is { } caller ? caller : pane;
        window.OpenLink(by, WindowFeatures.WindowTodos.Target(link, by.StartDirectory(null)));
    }

    /// <summary>A click on a line of a to-do list: its mark ticks it off, its text opens its link. The focus stays where it is.</summary>
    private bool TodoClick(float x, float y)
    {
        foreach (var pane in window.VisiblePanes())
        {
            if (pane.Run is not { Todo: { } todo } run || TargetIn(todo, x, y) is not { } target) continue;
            if (target.Tick)
            {
                todo.Tick(target.Line, Environment.TickCount64, window.AnimationMs);
                window.Redraw();
            }
            else if (target.Line.Kind == TodoLineKind.Section) // "Open all": what is left to review in it
                foreach (var line in todo.List.Lines.Where(l => l is { ToReview: true, Link: not null } && l.Section == target.Line.Section)) OpenLink(pane, run, line);
            else OpenLink(pane, run, target.Line);
            return true;
        }
        return false;
    }

    /// <summary>Hook from OnMouseMove: the last line's keys can be clicked.</summary>
    public bool MouseMove(float x, float y)
    {
        if (HintAt(x, y) is null && !window.VisiblePanes().Exists(p => p.Run?.Todo is { } todo && TargetIn(todo, x, y) is not null)) return false;
        window.SetCursor(window.CursorPointer);
        return true;
    }

    /// <summary>Hook from OnMouseDown: the button in the top line, a key of the last one, or the frame itself, which focuses the pane.</summary>
    public bool MouseDown(float x, float y)
    {
        if (HintAt(x, y) is var (pane, run, hint))
        {
            Do(pane, run, hint);
            return true;
        }
        if (TodoClick(x, y)) return true;
        if (window.VisiblePanes().Find(p => p.Run?.Todo is not null && p.Target.Contains(x, y)) is { } list) // nothing to select there
        {
            window.Focus(list);
            return true;
        }
        float edge = window.Theme.S(4); // the outermost pixels belong to the divider next to them
        foreach (var p in window.VisiblePanes())
        {
            if (p.Run is null || p.Target.Contains(x, y)) continue;
            var outer = RunFrame.Outer(p.Target, p.FrameRoom);
            if (x < outer.X + edge || x >= outer.Right - edge || y < outer.Y + edge || y >= outer.Bottom - edge) continue;
            window.Focus(p);
            return true;
        }
        return false;
    }

    private (Pane Pane, RunPane Run, RunHint Hint)? HintAt(float x, float y)
    {
        if (window.PointerBusy) return null;
        foreach (var pane in window.VisiblePanes())
        {
            if (pane.Run is not { } run) continue;
            foreach (var (rect, hint) in run.Hints)
                if (rect.Contains(x, y) && (pane.Held || hint == RunHint.Minimize || run.Todo is not null)) return (pane, run, hint);
        }
        return null;
    }

    // ---- Drawing ------------------------------------------------------------------------------

    /// <summary>Hook from DrawOverlays: the frames of the command panes on screen.</summary>
    public void Draw(DrawList dl, Theme theme, List<Pane> visible, long now)
    {
        foreach (var pane in visible)
            if (pane.Run is { Todo: null } run) RunFrame.Draw(dl, theme, pane, run, ReferenceEquals(pane, window.Focused), now);
    }
}
