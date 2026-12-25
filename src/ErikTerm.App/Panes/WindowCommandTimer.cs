using ErikTerm.App.Rendering;

namespace ErikTerm.App.Panes;

/// <summary>
/// Keeps the running commands' times moving (command_timer; drawn by <see cref="CommandTimerRenderer"/>): a frame when
/// a visible pane's time shows a new second, and the wake-up for the next one. Nothing wakes while no command has run
/// long enough to show its time.
/// </summary>
internal sealed class WindowCommandTimer(Func<List<Pane>> visiblePanes, Action redraw, Func<bool> enabled)
{
    private long _shown = -1; // the sum of the seconds on screen: a new second in any pane changes it

    /// <summary>Tick hook: asks for a frame when a time on screen moved on.</summary>
    public void Tick(long now)
    {
        if (!enabled()) return;
        long sum = 0;
        var panes = visiblePanes();
        for (int i = 0; i < panes.Count; i++)
            if (Shown(panes[i], now) is var started and >= 0) sum += (now - started) / 1000 + 1;
        if (sum == _shown) return;
        _shown = sum;
        redraw();
    }

    /// <summary>When the next time on screen changes, in milliseconds (int.MaxValue: none shows).</summary>
    public int WakeMs(long now)
    {
        if (!enabled()) return int.MaxValue;
        int wake = int.MaxValue;
        var panes = visiblePanes();
        for (int i = 0; i < panes.Count; i++)
        {
            long started = panes[i].Term.CommandStartedAt;
            if (started < 0) continue;
            long ran = now - started;
            // Before it shows: when it will; after: the next full second.
            wake = Math.Min(wake, (int)(ran < CommandTimerRenderer.AfterMs ? CommandTimerRenderer.AfterMs - ran : 1000 - ran % 1000));
        }
        return wake;
    }

    /// <summary>When the pane's running command started, if its time shows by now; else -1.</summary>
    private static long Shown(Pane pane, long now)
    {
        long started = pane.Term.CommandStartedAt;
        return started >= 0 && now - started >= CommandTimerRenderer.AfterMs ? started : -1;
    }
}
