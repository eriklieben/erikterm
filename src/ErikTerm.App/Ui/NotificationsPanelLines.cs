using ErikTerm.App.Notifications;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Draws the Notifications panel's lines (<see cref="NotificationGroups"/>): section, window and pane headers, and one
/// line per notification — unread dot, who, an agent / subagent tag, ×N, what happened and the body, age on the right.
/// <see cref="Compact"/> is the detail view's narrow list: who, ×N and age only.
/// </summary>
internal static class NotificationsPanelLines
{
    /// <summary>A line's height in the list.</summary>
    public static float Height(Theme th, NotificationLine line, bool first)
    {
        float px = th.UiPx;
        return line.Kind switch
        {
            NotificationLineKind.Section => MathF.Round(px * (first ? 1.9f : 2.5f)),
            NotificationLineKind.Window => MathF.Round(px * 2.1f),
            NotificationLineKind.Group => MathF.Round(px * 1.75f),
            _ => MathF.Round(px * 2.2f),
        };
    }

    /// <summary>Waiting items and the "Needs you" header: the color an agent waiting has everywhere (Ui/AgentBadge.cs).</summary>
    public static uint Attention(Theme th) => th.Danger;

    public static void Draw(DrawList dl, Theme th, NotificationLine line, RectF r, float pad, float v, bool compact)
    {
        switch (line.Kind)
        {
            case NotificationLineKind.Section: Section(dl, th, line, r, pad, v); break;
            case NotificationLineKind.Window: Window(dl, th, line, r, pad, v); break;
            case NotificationLineKind.Group: Group(dl, th, line, r, pad, v, compact); break;
            case NotificationLineKind.Lead: Lead(dl, th, line, r, pad, v, compact); break;
            default: Item(dl, th, line, r, pad, v, compact); break;
        }
    }

    /// <summary>The text baseline of a header: near the bottom (headers sit on what they head).</summary>
    private static float HeaderBaseline(RectF r, float px) => MathF.Round(r.Bottom - px * 0.55f);

    private static void Section(DrawList dl, Theme th, NotificationLine line, RectF r, float pad, float v)
    {
        float px = th.UiPx, sp = px * 0.78f, b = HeaderBaseline(r, px);
        uint color = th.Muted;
        if (line.Attention) color = Attention(th);
        else if (line.WindowId != 0) color = th.Accent;
        float x = r.X + pad;
        x = FoldMark(dl, th, line, x, b, v);
        if (line.WindowId != 0) x += dl.Glyph(Icons.Window, x, b, sp, color, v) + th.S(8);
        x += dl.Text(line.Text.ToUpperInvariant(), x, b, sp, color, v, FontStyle.Bold) + th.S(10);
        x = Detail(dl, th, line.Detail, x, r.Right - pad, b, v);
        Hidden(dl, th, line, x, r.Right - pad, b, v);
    }

    private static void Window(DrawList dl, Theme th, NotificationLine line, RectF r, float pad, float v)
    {
        float px = th.UiPx, b = HeaderBaseline(r, px);
        float x = FoldMark(dl, th, line, r.X + pad, b, v);
        x += dl.Glyph(Icons.Window, x, b, px * 0.78f, th.Muted, v) + th.S(8);
        x += dl.Text(line.Text, x, b, px * 0.9f, th.PanelFg, v, FontStyle.Bold) + th.S(10);
        x = Detail(dl, th, line.Detail, x, r.Right - pad, b, v);
        Hidden(dl, th, line, x, r.Right - pad, b, v);
    }

    /// <summary>▸ / ▾ before a header that folds; returns where its text starts.</summary>
    private static float FoldMark(DrawList dl, Theme th, NotificationLine line, float x, float b, float v)
    {
        if (line.WindowId == 0) return x;
        dl.Glyph(line.Folded ? Icons.ChevronRight : Icons.ChevronDown, x - th.S(4), b, th.UiPx * 0.75f, th.Muted, v * 0.8f);
        return x + th.S(14);
    }

    private static float Detail(DrawList dl, Theme th, string detail, float x, float right, float b, float v)
    {
        if (detail.Length == 0 || right <= x) return x;
        return x + dl.Text(dl.Ellipsize(detail, th.UiPx * 0.82f, right - x), x, b, th.UiPx * 0.82f, th.Muted, v) + th.S(10);
    }

    private static void Hidden(DrawList dl, Theme th, NotificationLine line, float x, float right, float b, float v)
    {
        if (!line.Folded) return;
        string text = line.FoldedText;
        if (x + dl.Measure(text, th.UiPx * 0.8f) < right) Chip(dl, th, text, x, b, new ChipInk(th.Muted, Colors.Mix(th.PanelBg, th.PanelFg, 0.08f)), v);
    }

    /// <summary>"Tab 1 › pane 1 · ~/src", and "pane closed" when it has.</summary>
    private static void Group(DrawList dl, Theme th, NotificationLine line, RectF r, float pad, float v, bool compact)
    {
        float px = th.UiPx, sp = px * 0.82f, b = HeaderBaseline(r, px) + px * 0.1f;
        float x = r.X + pad + th.S(compact ? 4 : 12), right = r.Right - pad;
        float a = line.Closed ? v * 0.7f : v;
        if (line.Text.Length > 0) x += dl.Text(line.Text, x, b, sp, th.PanelFg, a, FontStyle.Bold);
        if (line.Detail.Length > 0)
        {
            if (line.Text.Length > 0) x += dl.Text(" › ", x, b, sp, th.Muted, a);
            float closedW = line.Closed ? dl.Measure(ClosedMark, px * 0.72f) + th.S(22) : 0;
            x += dl.Text(dl.Ellipsize(line.Detail, sp, MathF.Max(0, right - x - closedW)), x, b, sp, th.Muted, a);
        }
        if (line.Closed) Chip(dl, th, compact ? "closed" : ClosedMark, x + th.S(10), b, new ChipInk(th.Muted, Colors.Mix(th.PanelBg, th.PanelFg, 0.08f)), v);
    }

    private const string ClosedMark = "pane closed · can't jump";

    /// <summary>A team's lead without news of its own: its name, the agent tag, the note; no dot.</summary>
    private static void Lead(DrawList dl, Theme th, NotificationLine line, RectF r, float pad, float v, bool compact)
    {
        float px = th.UiPx, b = Widgets.Baseline(dl, px, r.Y, r.H), a = v * 0.75f;
        float x = r.X + pad + th.S(16);
        x += dl.Text(line.Text, x, b, px, th.PanelFg, a, FontStyle.Bold) + th.S(8);
        if (compact) return;
        x += Tag(dl, th, "agent", x, b, a) + th.S(10);
        dl.Text(dl.Ellipsize(line.Detail, px * 0.9f, r.Right - pad - x), x, b, px * 0.9f, th.Muted, a);
    }

    private static void Item(DrawList dl, Theme th, NotificationLine line, RectF r, float pad, float v, bool compact)
    {
        var it = line.Item!;
        float px = th.UiPx, b = Widgets.Baseline(dl, px, r.Y, r.H);
        float a = line.Closed ? v * 0.7f : v;
        float x = r.X + pad;
        if (line.Sub) x = Elbow(dl, th, r, x + th.S(compact ? 8 : 20), a);
        if (!it.Read)
        {
            float d = MathF.Round(th.S(7));
            dl.RoundRect(new RectF(x, MathF.Round(r.Y + (r.H - d) / 2), d, d), d / 2, line.Attention ? Attention(th) : th.Accent, a);
        }
        x += th.S(16);
        float right = r.Right - pad;
        float ageW = dl.Measure(line.Age, px * 0.82f);
        dl.Text(line.Age, right - ageW, b, px * 0.82f, th.Muted, a);
        right -= ageW + th.S(14);
        var style = line.Sub ? FontStyle.Regular : FontStyle.Bold;
        uint fg = it.Read ? Colors.Mix(th.PanelFg, th.Muted, 0.45f) : th.PanelFg;
        string who = dl.Ellipsize(it.Sender, px, MathF.Max(th.S(40), (right - x) * (compact ? 0.8f : 0.4f)), style);
        x += dl.Text(who, x, b, px, fg, a, style) + th.S(8);
        if (it.Count > 1) x += Chip(dl, th, line.CountText, x, b, new ChipInk(th.Muted, th.PanelBg), a) + th.S(8);
        if (compact) return;
        x = Tags(dl, th, line, x, b, a);
        if (line.Location.Length > 0) right = Location(dl, th, line.Location, x, right, b, a);
        Text(dl, th, line, x, right, b, a);
    }

    /// <summary>└ before a teammate's row: drawn, not a glyph (UI fonts may lack box drawing). Returns where the row goes on.</summary>
    private static float Elbow(DrawList dl, Theme th, RectF r, float x, float a)
    {
        float w = MathF.Max(1, MathF.Round(th.S(1.2f))), mid = MathF.Round(r.Y + r.H / 2);
        dl.Rect(new RectF(x, r.Y, w, mid - r.Y + w), th.Muted, a * 0.6f);
        dl.Rect(new RectF(x, mid, th.S(9), w), th.Muted, a * 0.6f);
        return x + th.S(16);
    }

    private static float Tags(DrawList dl, Theme th, NotificationLine line, float x, float b, float a)
    {
        var it = line.Item!;
        if (line.Attention) return x + Chip(dl, th, "waiting", x, b, new ChipInk(Attention(th), Colors.Mix(th.PanelBg, Attention(th), 0.22f)), a) + th.S(10);
        string tag = NotificationGroups.Tag(it);
        return tag.Length > 0 ? x + Tag(dl, th, tag, x, b, a) + th.S(10) : x;
    }

    /// <summary>"agent" (accent) or "subagent" (quieter).</summary>
    public static float Tag(DrawList dl, Theme th, string tag, float x, float b, float a) =>
        tag == "agent"
            ? Chip(dl, th, tag, x, b, new ChipInk(Colors.Mix(th.Accent, th.PanelFg, 0.35f), Colors.Mix(th.PanelBg, th.Accent, 0.22f)), a)
            : Chip(dl, th, tag, x, b, new ChipInk(Colors.Mix(th.PanelFg, th.Muted, 0.3f), Colors.Mix(th.PanelBg, th.PanelFg, 0.1f)), a);

    /// <summary>A "Needs you" row's place, right-aligned before the age; returns where the text must end.</summary>
    private static float Location(DrawList dl, Theme th, string location, float x, float right, float b, float a)
    {
        float sp = th.UiPx * 0.8f;
        string text = dl.Ellipsize(location, sp, MathF.Max(0, (right - x) * 0.45f));
        float w = dl.Measure(text, sp);
        dl.Text(text, right - w, b, sp, th.Muted, a);
        return right - w - th.S(14);
    }

    /// <summary>"finished · Reading how the release workflow is triggered", cut to fit.</summary>
    private static void Text(DrawList dl, Theme th, NotificationLine line, float x, float right, float b, float a)
    {
        if (right <= x) return;
        float px = th.UiPx * 0.9f;
        dl.Text(dl.Ellipsize(line.Summary, px, right - x), x, b, px, Colors.Mix(th.PanelFg, th.Muted, line.Item!.Read ? 0.6f : 0.3f), a);
    }

    /// <summary>A small rounded label; returns its width.</summary>
    public static float Chip(DrawList dl, Theme th, string text, float x, float b, ChipInk ink, float a)
    {
        var (fg, bg) = ink;
        float sp = th.UiPx * 0.72f;
        float w = MathF.Round(dl.Measure(text, sp, FontStyle.Bold) + th.S(12));
        float h = MathF.Round(sp * 1.55f);
        var r = new RectF(x, MathF.Round(b - sp * 1.08f), w, h);
        dl.Panel(r, th.S(4), bg, a, Colors.Mix(bg, th.Border, 0.6f), a * 0.6f);
        dl.Text(text, x + th.S(6), b - sp * 0.08f, sp, fg, a, FontStyle.Bold);
        return w;
    }
}

/// <summary>A chip's text and fill colours.</summary>
internal readonly record struct ChipInk(uint Fg, uint Bg);
