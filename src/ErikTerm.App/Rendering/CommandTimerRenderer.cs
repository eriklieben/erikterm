using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.Rendering;

/// <summary>
/// The running command's time (command_timer): once a command has run for <see cref="AfterMs"/>, a dim clock and "0:42"
/// at the right end of the row it was entered on, counting up; when that row has scrolled out of the view, at the right
/// end of the pane's last row. Drawn over the grid, not into it: it is never copied, selected or wrapped, and it is only
/// drawn where the row is empty, so it never covers text. Needs shell integration (the command's start is the OSC 133;C
/// mark). Drawn by <see cref="PaneRenderer"/> under the terminal lock; WindowCommandTimer wakes the window each second.
/// </summary>
internal static class CommandTimerRenderer
{
    /// <summary>A command shows its time once it ran this long: most commands end before, and nothing should flicker.</summary>
    public const int AfterMs = 2000;

    /// <summary>Room kept free at the right for the overlay scrollbar.</summary>
    private const float ScrollbarRoom = 16;

    public static void Draw(DrawList dl, Pane pane, RectF rect, Theme th, float appear, long now, bool enabled)
    {
        var t = pane.Term;
        long started = enabled && pane.Vim is null ? t.CommandStartedAt : -1;
        if (started < 0 || now - started < AfterMs || appear <= 0.01f) return;
        long entered = t.RunningCommandRow;
        long bottom = t.ViewTopLine + t.Rows - 1;
        long line = entered >= t.ViewTopLine && entered <= bottom ? entered : bottom;

        string text = ErikTerm.Ui.Recording.PlayerTitle.Clock((now - started) / 1000.0);
        int cw = dl.Fonts.CellWidth, ch = dl.Fonts.CellHeight;
        float px = MathF.Round(MathF.Min(th.UiPx * 0.82f, ch * 0.72f));
        float icon = dl.Atlas.Get(Icons.Clock, FontStyle.Regular, px).Advance;
        float width = icon + th.S(6) + dl.Measure(text, px);
        float x = MathF.Round(rect.Right - th.S(ScrollbarRoom) - width);
        int firstColumn = (int)MathF.Floor((x - th.S(10) - rect.X) / cw);
        if (firstColumn < 1 || t.UsedColumns(line) > firstColumn) return; // the row's text reaches here

        float y = rect.Y + (line - t.ViewTopLine) * ch;
        float baseline = Widgets.Baseline(dl, px, y, ch);
        x += dl.Glyph(Icons.Clock, x, baseline, px, th.Muted, appear) + th.S(6);
        dl.Text(text, x, baseline, px, th.Muted, appear);
    }
}
