using ErikTerm.App.Agents;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>How much of an agent's status box shows.</summary>
internal enum AgentBoxShape
{
    /// <summary>Nothing: the boxes are hidden, or the pane is too small for even the dot.</summary>
    None,
    /// <summary>Only the status dot: a narrow pane.</summary>
    Dot,
    /// <summary>The dot and the amount spent, one text row.</summary>
    Collapsed,
    /// <summary>"Claude · working", what it's doing, the amount with a context bar, and a line per model.</summary>
    Expanded,
}

/// <summary>
/// The measured widths of the box's texts, in pixels; 0 for a text that is empty. <see cref="Ci"/>: the collapsed CI
/// part (Ui/CiBox.cs), 0 for none; <see cref="NoAgent"/>: the box has only the CI part. <see cref="Models"/>: the widest
/// of the expanded box's <see cref="ModelRows"/> lines per model.
/// </summary>
internal readonly record struct AgentBoxWidths(float Title, float Doing, float Amount, float Context, float Ci = 0, bool NoAgent = false,
    float Models = 0, int ModelRows = 0);

/// <summary>
/// The rectangle a window lays its panes out in (<see cref="Content"/>), and that rectangle with the window padding
/// around it (<see cref="Outer"/>): what a pane's corner box grows into when the pane touches the window's edge.
/// <see cref="Gap"/> is the gap between split panes: each owns the half on its side (the edge glow).
/// </summary>
internal readonly record struct PaneArea(RectF Content, RectF Outer, float Gap = 0, RectF Bare = default)
{
    /// <summary>
    /// The area for <paramref name="content"/> with the window padding round it. A bar above the panes (the info or
    /// notification bar, drawn in the top padding) makes its bottom edge, <paramref name="barBottom"/>, the frame's top
    /// edge: the corner box then hangs from the bar instead of reaching up under it. <paramref name="bars"/> is the
    /// room the notification bars take above and below the panes: <see cref="Bare"/> is the area as it would be without
    /// them, which the edge glow spreads to, behind the bars.
    /// </summary>
    public static PaneArea Around(RectF content, (float Left, float Top, float Right, float Bottom) padding, float? barBottom,
        float gap = 0, (float Above, float Below) bars = default)
    {
        float top = barBottom ?? content.Y - padding.Top;
        float x = content.X - padding.Left, w = content.W + padding.Left + padding.Right;
        float bareTop = content.Y - padding.Top - bars.Above;
        return new PaneArea(content, new RectF(x, top, w, content.Bottom + padding.Bottom - top), gap,
            new RectF(x, bareTop, w, content.Bottom + padding.Bottom + bars.Below - bareTop));
    }

    /// <summary>The area without the notification bars (<see cref="Bare"/>), or <see cref="Outer"/> when it wasn't given.</summary>
    public RectF BehindBars => Bare.W > 0 ? Bare : Outer;
}

/// <summary>
/// Where the box's surface goes (<see cref="Rect"/>) and what it is clipped to (<see cref="Clip"/>): the pane, grown to
/// the window's edges it touches.
/// </summary>
/// <para>
/// <see cref="InnerEdge"/>: the pane's right edge is a split's, not the window's, so there's no frame edge on that side
/// for the box to curve into: it ends straight there, with a square bottom-right corner.
/// </para>
internal readonly record struct BoxSurface(RectF Rect, RectF Clip, bool InnerEdge);

/// <summary>The grid cells a box covers, as half-open column and row ranges of the displayed screen; empty when none.</summary>
internal readonly record struct CellSpan(int Col0, int Col1, int Row0, int Row1)
{
    public bool IsEmpty => Col0 >= Col1 || Row0 >= Row1;
}

/// <summary>
/// The agent status box in a pane's top-right corner. It is drawn in the chrome's colour (the tab pills' surface), flush
/// with the pane's top and right edges, with a rounded bottom-left corner and concave curves where it meets those edges,
/// so it reads as part of the frame rather than as something floating over the terminal.
/// <para>
/// Collapsed (the default) it holds the status dot and the amount spent; expanded, three short lines: the state, what the
/// agent is doing, and the amount with a context bar; then, when the session used more than one model, a line per model
/// with its swatch and what it cost, and after Copilot Fusion switched models its last switch (<see cref="AgentPane.ModelLines"/>).
/// A click folds or unfolds it, or on "+2 more" shows every model (Agents/WindowAgents.cs). Over text in
/// the cells it covers (a full-screen program, a long line, the cursor) its surface is fully opaque, so that text doesn't
/// show through it on a translucent window.
/// </para>
/// The decisions (shape, size, place, the cells under it, opacity) are pure functions for the tests; drawing is
/// allocation-free: its texts are cached on <see cref="AgentPane"/>.
/// </summary>
internal static class AgentCornerBox
{
    /// <summary>
    /// Opacity of the box's surface: nearly solid, so it holds up over a translucent window with blur behind it, and the
    /// surface and its curves never overlap, so no seam shows where they meet.
    /// </summary>
    public const float FillAlpha = 0.9f;

    /// <summary>Opacity of the box's surface over text: solid, so the text under it doesn't show through.</summary>
    public const float OverTextAlpha = 1f;

    /// <summary>Narrower panes show only the dot (in UI points).</summary>
    public const float DotOnlyBelow = 160;

    /// <summary>Smaller panes show no box at all (in UI points, either side).</summary>
    public const float NoneBelow = 40;

    /// <summary>The context bar's length in the expanded box (in UI points).</summary>
    public const float BarWidth = 48;

    // ---- Decisions ----------------------------------------------------------------------------

    /// <summary>Whether a pane's box is expanded: by hand (<see cref="AgentPane.BoxExpanded"/>), else as agent_status_box says.</summary>
    public static bool IsExpanded(bool? byHand, AgentStatusBox setting) => byHand ?? setting == AgentStatusBox.Expanded;

    /// <summary>Whether the boxes are hidden: as Show or Hide left them this session, else as agent_status_box says.</summary>
    public static bool IsHidden(bool? thisSession, AgentStatusBox setting) => thisSession ?? setting == AgentStatusBox.Hidden;

    /// <summary>How much of the box a pane of <paramref name="pane"/>'s size shows.</summary>
    public static AgentBoxShape ShapeFor(bool hidden, bool expanded, RectF pane, Theme th)
    {
        if (hidden || pane.W < th.S(NoneBelow) || pane.H < th.S(NoneBelow)) return AgentBoxShape.None;
        if (pane.W < th.S(DotOnlyBelow)) return AgentBoxShape.Dot;
        return expanded ? AgentBoxShape.Expanded : AgentBoxShape.Collapsed;
    }

    /// <summary>
    /// Text rows the box holds: one, or for the expanded box the state, what it's doing (if known), the usage (if known)
    /// and the lines per model.
    /// </summary>
    public static int Rows(AgentBoxShape shape, in AgentBoxWidths w, bool bar)
    {
        if (shape != AgentBoxShape.Expanded) return shape == AgentBoxShape.None ? 0 : 1;
        return 1 + (w.Doing > 0 ? 1 : 0) + (HasUsageRow(in w, bar) ? 1 : 0) + w.ModelRows;
    }

    private static bool HasUsageRow(in AgentBoxWidths w, bool bar) => w.Amount > 0 || w.Context > 0 || bar;

    /// <summary>The box's padding (left, top, right, bottom) and the gap after the dot, in pixels.</summary>
    private static (float L, float T, float R, float B, float Gap) Padding(AgentBoxShape shape, Theme th)
    {
        if (shape == AgentBoxShape.Expanded) return (th.S(14), th.S(8), th.S(10), th.S(9), th.S(8));
        float left = th.S(shape == AgentBoxShape.Dot ? 10 : 12);
        return (left, th.S(6), th.S(10), th.S(7), th.S(7));
    }

    /// <summary>The status dot's size, in pixels.</summary>
    public static float DotSize(Theme th) => MathF.Round(th.S(7));

    /// <summary>The box's width and height for these texts, before it is fitted into the pane (<see cref="Place"/>).</summary>
    public static (float W, float H) Size(AgentBoxShape shape, in AgentBoxWidths w, bool bar, float rowH, Theme th)
    {
        if (shape == AgentBoxShape.None) return (0, 0);
        var p = Padding(shape, th);
        float dot = DotSize(th), lead = dot + p.Gap;
        float content = shape switch
        {
            AgentBoxShape.Dot => w.NoAgent ? CiBox.MarkWidth(th) : dot,
            AgentBoxShape.Collapsed => CollapsedWidth(in w, lead, dot, th),
            _ => MathF.Max(MathF.Max(lead + w.Title, w.ModelRows > 0 ? lead + w.Models : 0),
                MathF.Max(w.Doing > 0 ? lead + w.Doing : 0, HasUsageRow(in w, bar) ? lead + UsageRowWidth(in w, bar, th) : 0)),
        };
        int rows = Rows(shape, in w, bar);
        float h = p.T + rows * rowH + (rows - 1) * th.S(3) + p.B;
        // The rounded corner and its curves need at least a radius of box on each side.
        float r = Radius(th);
        return (MathF.Round(MathF.Max(p.L + content + p.R, 2 * r)), MathF.Round(MathF.Max(h, r + th.S(4))));
    }

    /// <summary>The collapsed box's content: the agent's dot and amount, then the CI part after a separator (or alone).</summary>
    private static float CollapsedWidth(in AgentBoxWidths w, float lead, float dot, Theme th)
    {
        float agent = dot;
        if (w.NoAgent) agent = 0;
        else if (w.Amount > 0) agent = lead + w.Amount;
        if (w.Ci <= 0) return agent;
        return w.NoAgent ? w.Ci : agent + CiBox.SeparatorWidth(th) + w.Ci;
    }

    /// <summary>The expanded box's last row: amount, bar and "46% ctx", with a gap between the parts that are there.</summary>
    private static float UsageRowWidth(in AgentBoxWidths w, bool bar, Theme th)
    {
        float gap = th.S(8), x = 0;
        int parts = 0;
        if (w.Amount > 0) { x += w.Amount; parts++; }
        if (bar) { x += th.S(BarWidth); parts++; }
        if (w.Context > 0) { x += w.Context; parts++; }
        return x + MathF.Max(0, parts - 1) * gap;
    }

    /// <summary>
    /// Where the box goes: flush with the pane's top and right edges, at most as wide as the pane leaves room for. While it
    /// appears (<paramref name="appear"/> 0 → 1) it slides down out of the frame.
    /// </summary>
    public static RectF Place(RectF pane, float w, float h, float appear, Theme th)
    {
        if (w <= 0 || h <= 0) return default;
        w = MathF.Min(w, MathF.Max(0, pane.W - th.S(24)));
        float top = pane.Y - (1 - Math.Clamp(appear, 0, 1)) * th.S(6);
        return new RectF(MathF.Round(pane.Right - w), MathF.Round(top), w, h);
    }

    /// <summary>Whether the pane's right edge is an inner (split) edge, not the window's: no frame edge there to curve into.</summary>
    public static bool OnInnerEdge(RectF pane, in PaneArea area) => area.Content.Right - pane.Right >= 1;

    /// <summary>
    /// The box's surface: the text box (<paramref name="box"/>) grown up through the window padding to the window's top
    /// edge when the pane touches it, and right to the window's right edge likewise. There the corner is square: the
    /// compositor rounds and clips the window's own corner. At an inner (split) edge it ends flush with the pane's side.
    /// </summary>
    public static BoxSurface Surface(RectF box, RectF pane, in PaneArea frame)
    {
        bool top = pane.Y - frame.Content.Y < 1, inner = OnInnerEdge(pane, in frame);
        float clipTop = top ? MathF.Min(pane.Y, frame.Outer.Y) : pane.Y;
        float clipRight = inner ? pane.Right : MathF.Max(pane.Right, frame.Outer.Right);
        var clip = new RectF(pane.X, clipTop, clipRight - pane.X, pane.Bottom - clipTop);
        if (box.W <= 0 || box.H <= 0) return new BoxSurface(default, clip, inner);
        float y = top ? MathF.Min(box.Y, clipTop) : box.Y;
        return new BoxSurface(new RectF(box.X, y, clipRight - box.X, box.Bottom - y), clip, inner);
    }

    /// <summary>Corner radius of the box and its curves (<see cref="AgentBadge.CornerRadius"/>), in pixels.</summary>
    public static float Radius(Theme th) => MathF.Round(th.S(AgentBadge.CornerRadius));

    /// <summary>
    /// The displayed grid cells under most of <paramref name="box"/>, for a grid of <paramref name="cols"/> × <paramref name="rows"/>
    /// cells of <paramref name="cw"/> × <paramref name="ch"/> pixels starting at the pane's top-left corner.
    /// </summary>
    public static CellSpan CellsUnder(RectF box, RectF pane, int cw, int ch, int cols, int rows)
    {
        if (box.W <= 0 || box.H <= 0 || cw <= 0 || ch <= 0) return default;
        float ox = MathF.Round(pane.X), oy = MathF.Round(pane.Y);
        // A cell counts when the box covers most of it: a few pixels over the end of a line hide nothing.
        int c0 = Math.Clamp((int)MathF.Round((box.X - ox) / cw), 0, cols);
        int c1 = Math.Clamp((int)MathF.Ceiling((box.Right - ox) / cw), 0, cols);
        int r0 = Math.Clamp((int)MathF.Floor((box.Y - oy) / ch), 0, rows);
        int r1 = Math.Clamp((int)MathF.Round((box.Bottom - oy) / ch), 0, rows);
        return new CellSpan(c0, c1, r0, r1);
    }

    /// <summary>
    /// Whether any of the cells holds visible text: a character other than a space, or the text cursor. Reads only those
    /// cells of the displayed screen, without allocating; the caller holds the terminal's lock.
    /// </summary>
    public static bool CoversText(Terminal t, in CellSpan cells)
    {
        if (cells.IsEmpty) return false;
        int cursorRow = t.CursorY + t.ViewOffset; // where the renderer draws it, also while scrolled back
        if (t.CursorVisible && cursorRow >= cells.Row0 && cursorRow < cells.Row1 && t.CursorX >= cells.Col0 && t.CursorX < cells.Col1)
            return true;
        long top = t.ViewTopLine;
        for (int y = cells.Row0; y < cells.Row1; y++)
        {
            if (t.GetLine(top + y) is not { } row) continue;
            var line = row.Cells;
            int end = Math.Min(cells.Col1, line.Length);
            for (int x = cells.Col0; x < end; x++)
                if (IsVisible(in line[x])) return true;
        }
        return false;
    }

    private static bool IsVisible(in Cell c) => c.Rune is not (0 or ' ') && (c.Flags & CellAttributes.Hidden) == 0;

    /// <summary>The opacity of the box's surface: fully solid over text, else nearly (<see cref="FillAlpha"/>).</summary>
    public static float SurfaceAlpha(bool coversText) => coversText ? OverTextAlpha : FillAlpha;

    /// <summary>The context bar's color: the state's for progress (OSC 7501), else Accent, Warning above 60%, Danger above 80%.</summary>
    public static uint BarColor(Theme th, AgentState s, bool progress, float fill)
    {
        if (progress) return AgentBadge.Color(th, s);
        if (fill > 0.8f) return th.Danger;
        return fill > 0.6f ? th.Warning : th.Accent;
    }

    // ---- Drawing ------------------------------------------------------------------------------

    /// <summary>The font size of the box's text.</summary>
    private static float Px(Theme th) => th.UiPx * 0.8f;

    /// <summary>The state the box shows: the agent's, or while it fades out, the last one it had.</summary>
    private static AgentState ShownState(AgentPane a) => a.State == AgentState.None ? a.PillState : a.State;

    /// <summary>The fill of the context bar: progress (OSC 7501) when known, else the context window's use; null for neither.</summary>
    private static float? UsageFill(AgentPane a) => a.Tracker.Progress is { } p ? p / 100f : a.Usage?.ContextFraction;

    /// <summary>How far the box has appeared: with its agent, or with its CI part when it has no agent.</summary>
    public static float Appear(AgentPane a, long now) => MathF.Max(a.Pill.Value(now), a.CiAppear.Value(now));

    /// <summary>Whether the agent's part shows (its agent is there, or fading out).</summary>
    public static bool AgentShown(AgentPane a, long now) => a.Active || a.Pill.Value(now) > 0.002f;

    /// <summary>The CI track the box shows a part for, or null.</summary>
    public static CiTrack? CiShown(AgentPane a) => a.Ci is { Shows: true } t ? t : null;

    /// <summary>The expanded box's tab: chosen by hand, else the one that matters now (CiFollow.AutoTab).</summary>
    public static int CiTab(AgentPane a, CiTrack t) => a.CiTab ?? CiFollow.AutoTab(t);

    /// <summary>The collapsed CI part, cached on the pane until its track changes.</summary>
    public static CiCollapsed? CiPart(AgentPane a, CiTrack t, bool alone)
    {
        var hits = a.CiHits;
        if (!ReferenceEquals(hits.CollapsedTrack, t) || hits.CollapsedKey != (t.Version, alone, t.Phase))
        {
            hits.CollapsedTrack = t;
            hits.CollapsedKey = (t.Version, alone, t.Phase);
            hits.Collapsed = CiFollow.Collapsed(t, alone);
        }
        return hits.Collapsed;
    }

    /// <summary>Where the box draws in <paramref name="pane"/> (empty while hidden): measures its cached texts.</summary>
    public static RectF Bounds(DrawList dl, Theme th, AgentPane a, RectF pane, AgentBoxShape shape, long now)
    {
        float v = Appear(a, now);
        if (v <= 0.002f || shape == AgentBoxShape.None) return default;
        float px = Px(th);
        bool agent = AgentShown(a, now);
        if (shape == AgentBoxShape.Expanded && CiShown(a) is { } t)
        {
            var model = CiBox.ModelFor(dl, th, a, t, CiTab(a, t), agent, DateTimeOffset.UtcNow);
            var (cw, ch) = CiBox.Size(dl, th, a, model);
            return Place(pane, cw, ch, v, th);
        }
        if (!agent && shape == AgentBoxShape.Expanded) shape = AgentBoxShape.Collapsed;
        var w = Widths(dl, th, a, shape, px, agent);
        var (bw, bh) = Size(shape, in w, agent && UsageFill(a) is not null, dl.MetricsFor(px).Height, th);
        return Place(pane, bw, bh, v, th);
    }

    private static AgentBoxWidths Widths(DrawList dl, Theme th, AgentPane a, AgentBoxShape shape, float px, bool agent)
    {
        float ci = CiShown(a) is { } t && CiPart(a, t, !agent) is { } part ? CiBox.CollapsedWidth(dl, th, in part) : 0;
        return shape switch
        {
            AgentBoxShape.Collapsed => new AgentBoxWidths(0, 0, agent ? Measure(dl, a.AmountText, px) : 0, 0, ci, !agent),
            AgentBoxShape.Expanded => new AgentBoxWidths(Measure(dl, a.PillText, px), Measure(dl, a.DoingText, px),
                Measure(dl, a.AmountText, px), Measure(dl, a.ContextText, px), Models: Widest(dl, th, a.ModelLines, px), ModelRows: a.ModelLines.Length),
            AgentBoxShape.Dot => new AgentBoxWidths(0, 0, 0, 0, 0, !agent),
            _ => default,
        };
    }

    private static float Measure(DrawList dl, string text, float px) => text.Length == 0 ? 0 : dl.Measure(text, px);

    private static float Widest(DrawList dl, Theme th, BoxModelLine[] lines, float px)
    {
        float w = 0;
        foreach (var line in lines) w = MathF.Max(w, ModelLineWidth(dl, th, in line, px));
        return w;
    }

    /// <summary>A model line's width: the swatch (a model's), the text, and the detail after a gap.</summary>
    private static float ModelLineWidth(DrawList dl, Theme th, in BoxModelLine line, float px)
    {
        float w = line.Kind == BoxLineKind.Model ? ModelSwatch.Width(th) : 0;
        w += Measure(dl, line.Text, px);
        return line.Detail.Length > 0 ? w + th.S(6) + Measure(dl, line.Detail, px) : w;
    }

    /// <summary>
    /// Draws the box at <paramref name="box"/> (from <see cref="Bounds"/>) at <paramref name="opacity"/>, faded with the
    /// agent's appear animation.
    /// </summary>
    public static void Draw(DrawList dl, Theme th, AgentPane a, in BoxFrame f, long now)
    {
        var box = f.Box;
        if (box.W <= 0) return;
        float alpha = Appear(a, now) * f.Alpha;
        if (alpha <= 0.002f) return;
        var s = ShownState(a);
        var ink = Ink(th, s, f.Red);
        float r = Radius(th);

        dl.PushClip(f.Backing.Clip); // it slides in from the window's or the pane's top edge
        Frame(dl, f.Backing, r, ink.Fill, alpha * SurfaceAlpha(f.OverText)); // a waiting agent's glow lies behind it (AgentGlow)
        dl.PushClip(box);
        a.ModelMoreRect = default; // drawn again below when it shows
        bool agent = AgentShown(a, now);
        if (f.Shape == AgentBoxShape.Expanded && CiShown(a) is { } t)
        {
            var model = CiBox.ModelFor(dl, th, a, t, CiTab(a, t), agent, DateTimeOffset.UtcNow);
            int tab = CiTab(a, t);
            CiBox.DrawExpanded(dl, th, a, model, box, new CiBox.ExpandedInk(tab, a.BoxFocused ? a.CiRow : -1, ink.Text, ink.Secondary, ink.Fill,
                alpha, f.Spin), now);
        }
        else if (f.Shape == AgentBoxShape.Expanded && agent) Expanded(dl, th, a, box, ink, new BoxPass(s, alpha, f.Spin, agent, now));
        else Collapsed(dl, th, a, box, f.Shape, ink, new BoxPass(s, alpha, f.Spin, agent, now));
        dl.PopClip();
        dl.PopClip();
    }

    /// <summary>
    /// What <see cref="Draw"/> needs besides the agent: the box the text goes in (over the pane's cells), the surface
    /// around it (<see cref="Backing"/>, from <see cref="Surface"/>), its shape and its opacity (<see cref="Alpha"/>). <see cref="Red"/>: how far a waiting agent turned the
    /// box red, 0 to 1, fading with the waiting glow (Ui/AgentGlow.cs).
    /// </summary>
    /// <see cref="Spin"/>: the CI spinner's clock (0 draws it still: the window is in the background, or animations are off; see <see cref="RingSpinner.Clock"/>).
    /// <see cref="OverText"/>: whether text in the pane lies under it, which makes its surface solid (<see cref="SurfaceAlpha"/>).
    public readonly record struct BoxFrame(RectF Box, BoxSurface Backing, AgentBoxShape Shape, float Alpha, float Red = 0, long Spin = 0, bool OverText = false);

    /// <summary>The box's colours: its fill, its main text, the state word, and the rest of the text.</summary>
    public readonly record struct BoxInk(uint Fill, uint Text, uint State, uint Secondary);

    /// <summary>
    /// The box's colours for state <paramref name="s"/>, <paramref name="red"/> of the way to the waiting glow's red box
    /// (0 to 1): there the fill moves 30% toward the theme's danger red and the text turns a light red that still reads
    /// on it; the status dot stays the danger red itself. In between, every colour is mixed, so the box fades with the glow.
    /// </summary>
    public static BoxInk Ink(Theme th, AgentState s, float red)
    {
        uint tab = th.TabBackgrounds().Tab;
        var plain = new BoxInk(tab, th.Foreground, s == AgentState.Waiting ? th.Danger : th.Foreground, SecondaryOf(th.Foreground, tab));
        if (red <= 0.002f) return plain;
        uint fill = Colors.Mix(tab, th.Danger, 0.3f), text = Colors.Mix(th.Foreground, th.Danger, 0.5f);
        var alert = new BoxInk(fill, text, Colors.Mix(th.Foreground, th.Danger, 0.65f), Colors.Mix(text, fill, 0.15f));
        if (red >= 0.998f) return alert;
        return new BoxInk(Colors.Mix(plain.Fill, alert.Fill, red), Colors.Mix(plain.Text, alert.Text, red),
            Colors.Mix(plain.State, alert.State, red), Colors.Mix(plain.Secondary, alert.Secondary, red));
    }

    /// <summary>
    /// The box's surface: a rectangle with only its bottom-left corner rounded, and a concave curve that joins it to the
    /// clip's top edge left of it (the window's where the pane touches it, else the pane's). In the window's corner
    /// another curve joins it to the right edge below it; at an inner edge (<see cref="BoxSurface.InnerEdge"/>) there's
    /// no frame edge to join, and it ends straight.
    /// </summary>
    private static void Frame(DrawList dl, in BoxSurface surface, float r, uint fill, float alpha)
    {
        var box = surface.Rect;
        var clip = surface.Clip;
        // Only the bottom-left corner rounds: the other three of a larger rounded rectangle fall outside the clip.
        dl.PushClip(box);
        dl.RoundRect(new RectF(box.X, box.Y - r, box.W + r, box.H + r), r, fill, alpha);
        dl.PopClip();
        if (box.Y <= clip.Y + 0.5f) Fillet(dl, box.X - r, MathF.Round(clip.Y), r, fill, alpha);
        if (!surface.InnerEdge) Fillet(dl, MathF.Round(clip.Right) - r, box.Bottom, r, fill, alpha);
    }

    /// <summary>
    /// A concave corner piece, <paramref name="r"/> pixels square at (<paramref name="left"/>, <paramref name="top"/>): it
    /// fills its top-right corner, outside the quarter circle around its bottom-left one. One rectangle a row plus an
    /// antialiased edge pixel.
    /// </summary>
    private static void Fillet(DrawList dl, float left, float top, float r, uint fill, float alpha)
    {
        left = MathF.Round(left);
        top = MathF.Round(top);
        int n = (int)r;
        for (int j = 0; j < n; j++)
        {
            float dy = r - (j + 0.5f);
            float edge = left + MathF.Sqrt(MathF.Max(0, r * r - dy * dy)); // the circle's right edge on this row
            float full = MathF.Ceiling(edge);
            if (full < left + r) dl.Rect(full, top + j, left + r, top + j + 1, fill, alpha);
            float cover = full - edge;
            if (cover > 0.02f && full - 1 >= left) dl.Rect(full - 1, top + j, full, top + j + 1, fill, alpha * cover);
        }
    }

    /// <summary>What one draw of the box's text shares: the shown state, the opacity, the CI spinner's clock, whether an agent shows, and the time.</summary>
    private readonly record struct BoxPass(AgentState State, float Alpha, long Spin, bool Agent, long Now);

    private static void Collapsed(DrawList dl, Theme th, AgentPane a, RectF box, AgentBoxShape shape, in BoxInk ink, BoxPass d)
    {
        var s = d.State;
        long now = d.Now;
        var p = Padding(shape, th);
        float dot = DotSize(th), px = Px(th), alpha = d.Alpha;
        var m = dl.MetricsFor(px);
        float cy = box.Y + p.T + m.Height / 2;
        float x = box.X + p.L;
        float b = MathF.Round(box.Y + p.T + m.Ascender);
        var ci = CiShown(a) is { } t ? CiPart(a, t, !d.Agent) : null;
        if (!d.Agent)
        {
            // A box with only the CI part: its mark alone in a narrow pane, else mark, text and tail.
            if (ci is not { } only) return;
            if (shape == AgentBoxShape.Dot)
            {
                if (only.Mark is { } mk) CiBox.Mark(dl, th, mk, x, cy, alpha, d.Spin);
                return;
            }
            CiBox.DrawCollapsed(dl, th, in only, x, b, new CiBox.CollapsedInk(ink.Text, ink.Secondary, alpha, d.Spin));
            return;
        }
        AgentBadge.Dot(dl, th, s, new AgentBadge.DotSpot(x + dot / 2, cy, dot), alpha, now);
        if (shape != AgentBoxShape.Collapsed) return;
        x += dot;
        if (a.AmountText.Length > 0) x += p.Gap + dl.Text(a.AmountText, x + p.Gap, b, px, ink.Secondary, alpha);
        if (ci is not { } part) return;
        CiBox.Separator(dl, th, x, cy, m.Height, ink.Text, alpha);
        CiBox.DrawCollapsed(dl, th, in part, x + CiBox.SeparatorWidth(th), b, new CiBox.CollapsedInk(ink.Text, ink.Secondary, alpha, d.Spin));
    }

    private static void Expanded(DrawList dl, Theme th, AgentPane a, RectF box, in BoxInk ink, BoxPass d)
    {
        var s = d.State;
        float alpha = d.Alpha;
        long now = d.Now;
        var p = Padding(AgentBoxShape.Expanded, th);
        float dot = DotSize(th), px = Px(th), rowGap = th.S(3);
        var m = dl.MetricsFor(px);
        float x = box.X + p.L, indent = x + dot + p.Gap, y = box.Y + p.T;
        uint secondary = ink.Secondary;

        // 1: the dot and "Claude · working", the state red while it waits.
        AgentBadge.Dot(dl, th, s, new AgentBadge.DotSpot(x + dot / 2, y + m.Height / 2, dot), alpha, now);
        float b = MathF.Round(y + m.Ascender);
        float tx = indent + dl.Text(a.PillLead, indent, b, px, ink.Text, alpha);
        dl.Text(a.PillStateText, tx, b, px, ink.State, alpha);
        y += m.Height + rowGap;

        // 2: what it's doing, when known.
        if (a.DoingText.Length > 0)
        {
            dl.Text(a.DoingText, indent, MathF.Round(y + m.Ascender), px, secondary, alpha);
            y += m.Height + rowGap;
        }

        // 3: the amount, the context bar and "46% ctx", when known.
        if (a.AmountText.Length > 0 || a.ContextText.Length > 0 || UsageFill(a) is not null)
        {
            UsageRow(dl, th, a, new RectF(indent, y, box.Right - indent, m.Height), (s, ink.Fill, secondary), alpha);
            y += m.Height + rowGap;
        }

        // 4: a line per model, "■ Opus 5.5 · ~$1.20 main", "+2 more", and Fusion's last switch.
        foreach (var line in a.ModelLines)
        {
            ModelLine(dl, th, a, in line, new RectF(indent, y, box.Right - indent, m.Height), ink, alpha);
            y += m.Height + rowGap;
        }
    }

    /// <summary>
    /// One model line: a model's swatch, its text and the detail dim after it; Fusion's line dim in the accent colour; the
    /// "+2 more" line dim, where a click goes (<see cref="AgentPane.ModelMoreRect"/>).
    /// </summary>
    private static void ModelLine(DrawList dl, Theme th, AgentPane a, in BoxModelLine line, RectF row, in BoxInk ink, float alpha)
    {
        float px = Px(th), x = row.X;
        float b = MathF.Round(row.Y + dl.MetricsFor(px).Ascender);
        uint dim = Colors.Mix(ink.Secondary, ink.Fill, 0.35f);
        if (line.Kind == BoxLineKind.Fusion)
        {
            dl.Text(line.Text, x, b, px, Colors.Mix(th.Accent, ink.Fill, 0.35f), alpha);
            return;
        }
        if (line.Kind == BoxLineKind.More)
        {
            a.ModelMoreRect = row with { X = row.X - th.S(4), W = dl.Measure(line.Text, px) + th.S(8) };
            dl.Text(line.Text, x, b, px, dim, alpha);
            return;
        }
        x += ModelSwatch.Draw(dl, th, line.Model, x, row.Y + row.H / 2, alpha);
        x += dl.Text(line.Text, x, b, px, ink.Secondary, alpha);
        if (line.Detail.Length > 0) dl.Text(line.Detail, x + th.S(6), b, px, dim, alpha);
    }

    private static void UsageRow(DrawList dl, Theme th, AgentPane a, RectF row, (AgentState State, uint Fill, uint Secondary) c, float alpha)
    {
        float px = Px(th), gap = th.S(8), x = row.X;
        var m = dl.MetricsFor(px);
        float b = MathF.Round(row.Y + m.Ascender);
        if (a.AmountText.Length > 0) x += dl.Text(a.AmountText, x, b, px, c.Secondary, alpha) + gap;
        if (UsageFill(a) is { } f)
        {
            float bw = th.S(BarWidth), bh = MathF.Max(2, MathF.Round(th.S(3)));
            var track = new RectF(MathF.Round(x), MathF.Round(row.Y + (row.H - bh) / 2), bw, bh);
            dl.RoundRect(track, bh / 2, Colors.Mix(c.Fill, th.Foreground, 0.18f), alpha);
            float fw = MathF.Round(bw * Math.Clamp(f, 0, 1));
            if (fw > 0) dl.RoundRect(track with { W = MathF.Max(fw, bh) }, bh / 2, BarColor(th, c.State, a.Tracker.Progress is not null, f), alpha);
            x += bw + gap;
        }
        if (a.ContextText.Length > 0) dl.Text(a.ContextText, x, b, px, c.Secondary, alpha);
    }

    /// <summary>Text that isn't the state: the foreground toward the box's colour.</summary>
    private static uint SecondaryOf(uint text, uint fill) => Colors.Mix(text, fill, 0.35f);
}
