using ErikTerm.App.Notifications;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// The detail view's map of a tab: every pane as it looks now (<see cref="PaneShotPainter"/>), at one scale, in its
/// place. The notification's pane has a soft accent glow, a thick accent border and a "here" label; the others are a
/// little dimmed. When the scale would make its text too small to read (many splits, a narrow panel) or it is a
/// teammate parked as a pill (it takes no room in the tab), the layout moves to the left and the pane is shown again on
/// the right at a readable size, its last rows in view.
/// </summary>
internal static class NotificationsPanelMap
{
    /// <summary>Where the layout and the zoomed pane go; <see cref="Zoomed"/> false: the layout takes the whole area.</summary>
    internal readonly record struct Plan(RectF Layout, RectF Zoom, bool Zoomed);

    /// <summary>
    /// The layout alone when the marked pane is readable in it; the pane alone, zoomed, when it is the tab's only one
    /// (<paramref name="alone"/>); else the layout left, the pane right.
    /// </summary>
    public static Plan PlanFor(RectF area, bool readable, bool alone, float gap)
    {
        if (readable) return new Plan(area, default, false);
        if (alone) return new Plan(default, area, true);
        float left = MathF.Round(area.W * 0.36f);
        return new Plan(new RectF(area.X, area.Y, left, area.H), new RectF(area.X + left + gap, area.Y, MathF.Max(0, area.W - left - gap), area.H), true);
    }

    /// <summary>
    /// The pane to mark, and what its label adds: the item's own ("here"), or for a teammate parked as a pill (it takes
    /// no room in the layout) its lead's pane, where the pill is.
    /// </summary>
    public static (int PaneId, string Mark) Marked(PaneMap map, NotificationItem it)
    {
        foreach (var p in map.Panes) if (p.PaneId == it.PaneId) return (it.PaneId, "here");
        return it.LeadPaneId > 0 ? (it.LeadPaneId, "its pill is here") : (0, "");
    }

    /// <summary>The smallest text readable in the map, in pixels.</summary>
    public static float ReadablePx(Theme th) => th.S(8.5f);

    /// <summary>The zoomed pane's text: as wide as the pane fits, between this and a little under the UI text.</summary>
    public static float ZoomMinPx(Theme th) => th.UiPx * 0.72f;

    public static void Draw(DrawList dl, Theme th, PaneMap map, NotificationItem it, RectF area, float v)
    {
        var (marked, mark) = Marked(map, it);
        float gap = th.S(10);
        bool readable = map.Hidden is null && UniformPx(dl, map, area, th.S(5)) >= ReadablePx(th);
        var plan = PlanFor(area, readable, map.Hidden is null && map.Panes.Count == 1, gap);
        float px = UniformPx(dl, map, plan.Layout, th.S(5));
        if (plan.Layout.W > 0)
            foreach (var p in map.Panes)
                DrawPane(dl, th, p, PaneRect(p, plan.Layout, th.S(5)), px, LabelOf(p, marked, mark, plan.Zoomed), v);
        if (!plan.Zoomed) return;
        var shot = map.Hidden ?? map.Panes.FirstOrDefault(p => p.PaneId == marked).Shot;
        string title = map.Hidden is not null ? $"{it.Sender} · parked as a pill" : $"{map.Panes.First(p => p.PaneId == marked).Label} · here";
        if (shot is not null) DrawZoomed(dl, th, shot, title, plan.Zoom, v);
    }

    /// <summary>The marked pane's label in the layout (just the mark when the pane is also shown zoomed); null for the others.</summary>
    private static string? LabelOf(MapPane p, int marked, string mark, bool zoomed)
    {
        if (p.PaneId != marked) return null;
        return zoomed ? mark : $"{p.Label} · {mark}";
    }

    /// <summary>A pane's rectangle in <paramref name="area"/>, minus the gap between panes.</summary>
    private static RectF PaneRect(MapPane p, RectF area, float gap) =>
        new(MathF.Round(area.X + p.X * area.W), MathF.Round(area.Y + p.Y * area.H),
            MathF.Max(1, MathF.Round(p.W * area.W) - gap), MathF.Max(1, MathF.Round(p.H * area.H) - gap));

    /// <summary>One scale for every pane (they share a cell size in the window): the largest at which each fits.</summary>
    private static float UniformPx(DrawList dl, PaneMap map, RectF area, float gap)
    {
        float? px = null; // null: no pane has a shot
        foreach (var p in map.Panes)
            if (p.Shot is { } s)
            {
                var r = PaneRect(p, area, gap);
                float fit = PaneShotPainter.FitPx(dl, s.Cols, s.Rows, r.W, r.H);
                px = px is { } best ? MathF.Min(best, fit) : fit;
            }
        return px ?? 0;
    }

    /// <summary>One pane: its screen, then the glow and border and label when it is the one (<paramref name="label"/> set), else dimmed.</summary>
    private static void DrawPane(DrawList dl, Theme th, MapPane p, RectF r, float px, string? label, float v)
    {
        bool here = label is not null;
        if (here) dl.Shadow(r, th.S(5), th.S(12), 0.55f * v, th.Accent);
        if (p.Shot is { } shot) PaneShotPainter.Draw(dl, shot, r, px, 0, v);
        else dl.Rect(r, th.PanelBg, v);
        if (here)
        {
            dl.RoundedOutline(r, th.S(4), MathF.Max(2, th.S(2.5f)), th.Accent, v);
            Label(dl, th, label!, r, th.Accent, th.PanelBg, v);
            return;
        }
        dl.Rect(r, th.PanelBg, 0.38f * v);
        dl.RoundedOutline(r, th.S(4), MathF.Max(1, th.S(1)), th.Border, v);
        if (r.W > th.S(70) && r.H > th.UiPx * 2) Label(dl, th, p.Label, r, Colors.Mix(th.PanelBg, th.PanelFg, 0.12f), th.Muted, v);
    }

    /// <summary>The pane again at a readable size: a title, then its last rows that fit, with the same border.</summary>
    private static void DrawZoomed(DrawList dl, Theme th, PaneShot shot, string title, RectF zone, float v)
    {
        float px = Math.Clamp(PaneShotPainter.FitPx(dl, shot.Cols, 1, zone.W - th.S(16), float.MaxValue), ZoomMinPx(th), th.UiPx * 0.85f);
        float sp = th.UiPx * 0.78f, titleH = MathF.Round(sp * 1.9f);
        dl.Text(dl.Ellipsize(title, sp, zone.W, FontStyle.Bold), zone.X, Widgets.Baseline(dl, sp, zone.Y, titleH), sp, th.Accent, v, FontStyle.Bold);
        var r = new RectF(zone.X + th.S(2), zone.Y + titleH, zone.W - th.S(4), MathF.Max(0, zone.H - titleH - th.S(2)));
        dl.Shadow(r, th.S(5), th.S(12), 0.55f * v, th.Accent);
        dl.Rect(r, shot.Background, v);
        var screen = r.Inset(th.S(6));
        int fit = PaneShotPainter.RowsThatFit(dl, px, screen.H);
        int first = Math.Max(0, Math.Max(shot.UsedRows, 1) - fit);
        PaneShotPainter.Draw(dl, shot, screen, px, first, v);
        dl.RoundedOutline(r, th.S(4), MathF.Max(2, th.S(2.5f)), th.Accent, v);
    }

    /// <summary>A label chip in a pane's bottom-right corner (output starts at the top left, so that is the emptiest).</summary>
    private static void Label(DrawList dl, Theme th, string text, RectF r, uint bg, uint fg, float v)
    {
        float sp = th.UiPx * 0.72f, h = MathF.Round(sp * 1.7f);
        string t = dl.Ellipsize(text, sp, MathF.Max(0, r.W - th.S(20)), FontStyle.Bold);
        if (t.Length == 0) return;
        float w = MathF.Round(dl.Measure(t, sp, FontStyle.Bold) + th.S(12));
        var chip = new RectF(r.Right - th.S(6) - w, r.Bottom - th.S(6) - h, w, h);
        dl.RoundRect(chip, th.S(4), bg, 0.92f * v);
        dl.Text(t, chip.X + th.S(6), Widgets.Baseline(dl, sp, chip.Y, h), sp, fg, v, FontStyle.Bold);
    }
}
