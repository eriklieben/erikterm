using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.Rendering;

/// <summary>
/// The sticky command header (sticky_command_header): while a pane is scrolled back through a command's output and that
/// command's prompt is above the view, a slim bar over the pane's top row shows the command, how it ended and how long
/// it ran. Clicking it scrolls to the prompt (WindowStickyHeaders). Drawn by <see cref="PaneRenderer"/> under the
/// terminal lock, after the grid and before the scrollbar; allocation-free once the command's texts are known
/// (<see cref="StickyHeader"/>).
/// </summary>
internal static class StickyHeaderRenderer
{
    /// <summary>Room kept free at the right for the overlay scrollbar.</summary>
    private const float ScrollbarRoom = 16;

    /// <summary>Picks the command for <paramref name="pane"/>'s view and draws its header along the top of <paramref name="rect"/>, or hides it.</summary>
    public static void Draw(DrawList dl, Pane pane, RectF rect, Theme th, float appear, bool enabled)
    {
        var header = pane.StickyHeader;
        var t = pane.Term;
        // Vim mode's cursor may sit on the top row, which the header would cover.
        long prompt = enabled && pane.Vim is null ? StickyCommand.Pick(t, pane.ScrollMarks) : -1;
        int ch = dl.Fonts.CellHeight;
        if (prompt < 0 || rect.H < ch * 3 || appear <= 0.01f)
        {
            header.Hide();
            return;
        }
        var r = new RectF(MathF.Round(rect.X), MathF.Round(rect.Y), MathF.Round(rect.W), ch);
        header.Show(t, prompt, r);

        float line = MathF.Max(1, MathF.Round(th.S(1)));
        dl.Shadow(r.Offset(0, th.S(2)), 0, th.S(6), 0.30f * appear);
        uint bg = header.Hovered ? Colors.Mix(th.PanelBg, th.PanelFg, 0.07f) : th.PanelBg;
        dl.Rect(r, bg, appear); // opaque: the row under it must not show through
        dl.Rect(new RectF(r.X, r.Bottom - line, r.W, line), Colors.Mix(th.PanelBg, th.PanelFg, 0.16f), appear);

        float px = MathF.Round(MathF.Min(th.UiPx * 0.82f, ch * 0.72f));
        float baseline = Widgets.Baseline(dl, px, r.Y, r.H);
        float x = r.X + th.S(6);
        x = DrawStatus(dl, header, th, x, r, new StatusText(baseline, px, appear));

        // From the right: the jump arrow, then the duration.
        float right = r.Right - th.S(ScrollbarRoom);
        uint arrowRgb = header.Hovered ? th.PanelFg : th.Muted;
        float arrowW = dl.Atlas.Get(Icons.ArrowUp, FontStyle.Regular, px).Advance;
        right -= arrowW;
        dl.Glyph(Icons.ArrowUp, right, baseline, px, arrowRgb, appear);
        if (header.Duration is { } duration)
        {
            float dw = dl.Measure(duration, px);
            right -= th.S(8) + dw;
            if (right > x + th.S(40)) dl.Text(duration, right, baseline, px, th.Muted, appear);
            else right += th.S(8) + dw;
        }

        float room = right - th.S(10) - x;
        if (header.Command.Length == 0) dl.Text("command", x, baseline, px, th.Muted, appear);
        else dl.Text(header.Fitted(dl, px, room), x, baseline, px, th.PanelFg, appear);
    }

    /// <summary>✓, ✗ and the exit status, a still spinner while it runs, a dot when unknown. Returns the pen after it.</summary>
    /// <summary>Where the status's text sits and how: its baseline, size and opacity.</summary>
    private readonly record struct StatusText(float Baseline, float Px, float Alpha);

    private static float DrawStatus(DrawList dl, StickyHeader header, Theme th, float x, RectF r, StatusText text)
    {
        var (baseline, px, a) = text;
        switch (header.Status)
        {
            case StickyCommandStatus.Succeeded:
                x += dl.Glyph(RepoBadge.PassIcon, x, baseline, px, th.Success, a);
                break;
            case StickyCommandStatus.Failed:
                x += dl.Glyph(RepoBadge.FailIcon, x, baseline, px, th.Danger, a);
                if (header.ExitText is { } exit) x += th.S(4) + dl.Text(exit, x + th.S(4), baseline, px, th.Danger, a);
                break;
            case StickyCommandStatus.Running:
                float size = MathF.Round(px * 0.9f);
                Spinner.DrawEm(dl, th, x + size / 2, r.Y + r.H / 2, px, new SpinnerInk(th.Warning, a, 0)); // a still ring
                x += size;
                break;
            default:
                float d = MathF.Max(3, MathF.Round(th.S(5)));
                dl.RoundRect(new RectF(MathF.Round(x + th.S(2)), MathF.Round(r.Y + (r.H - d) / 2), d, d), d / 2, th.Muted, a);
                x += d + th.S(4);
                break;
        }
        return x + th.S(8);
    }
}
