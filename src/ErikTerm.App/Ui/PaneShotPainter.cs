using ErikTerm.App.Notifications;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Draws a <see cref="PaneShot"/> scaled down: the pane's background, its background runs, and each character on
/// the cell grid (one glyph per cell, so any font keeps the columns lined up). Below <see cref="InkPx"/> a glyph
/// can't be read anyway, so a character is a short bar in its color, like a minimap.
/// </summary>
internal static class PaneShotPainter
{
    /// <summary>Smaller than this, characters are drawn as bars.</summary>
    public const float InkPx = 5f;

    /// <summary>The font size at which <paramref name="cols"/> × <paramref name="rows"/> cells fill <paramref name="w"/> × <paramref name="h"/>.</summary>
    public static float FitPx(DrawList dl, int cols, int rows, float w, float h)
    {
        const float Probe = 100;
        var m = dl.MetricsFor(Probe);
        if (cols <= 0 || rows <= 0 || m.Advance <= 0 || m.Height <= 0) return 0;
        return MathF.Min(w / (cols * m.Advance / Probe), h / (rows * m.Height / Probe));
    }

    /// <summary>Rows of <paramref name="px"/> text that fit in <paramref name="h"/>.</summary>
    public static int RowsThatFit(DrawList dl, float px, float h)
    {
        float lh = dl.MetricsFor(px).Height;
        return lh <= 0 ? 0 : Math.Max(1, (int)(h / lh));
    }

    /// <summary>
    /// The shot from row <paramref name="firstRow"/> at <paramref name="px"/>, from <paramref name="r"/>'s top left,
    /// clipped to it; filled with the pane's background first.
    /// </summary>
    public static void Draw(DrawList dl, PaneShot shot, RectF r, float px, int firstRow, float a)
    {
        dl.Rect(r, shot.Background, a);
        if (px <= 0.5f) return;
        var m = dl.MetricsFor(px);
        float cw = m.Advance, lh = m.Height;
        int lastRow = firstRow + (int)MathF.Ceiling(r.H / lh);
        dl.PushClip(r);
        foreach (var f in shot.Fills)
            if (f.Row >= firstRow && f.Row <= lastRow)
                dl.Rect(new RectF(r.X + f.Col * cw, r.Y + (f.Row - firstRow) * lh, f.Length * cw, lh), f.Rgb, a);
        DrawGlyphs(dl, shot, new ShotView(r, px, m, firstRow, lastRow, a));
        dl.PopClip();
    }

    /// <summary>What <see cref="Draw"/> shows of a shot: where, at what size, which rows and at what opacity.</summary>
    private readonly record struct ShotView(RectF R, float Px, FontSet.Metrics M, int FirstRow, int LastRow, float Alpha);

    private static void DrawGlyphs(DrawList dl, PaneShot shot, in ShotView v)
    {
        var (r, px, m, firstRow, lastRow, a) = v;
        float cw = m.Advance, lh = m.Height;
        bool ink = px < InkPx;
        foreach (var g in shot.Glyphs)
        {
            if (g.Row < firstRow || g.Row > lastRow) continue;
            float x = r.X + g.Col * cw, top = r.Y + (g.Row - firstRow) * lh;
            if (x > r.Right) continue;
            var cell = new RectF(x, top, cw, lh);
            if (Shape(dl, g.Rune, cell, g.Rgb, a)) continue;
            var style = g.Bold ? FontStyle.Bold : FontStyle.Regular;
            if (ink || dl.Atlas.Get(g.Rune, style, px).Height > lh * 1.5f) Ink(dl, cell, g.Rgb, a);
            else dl.Glyph(g.Rune, x, top + m.Ascender, px, g.Rgb, a, style);
        }
    }

    /// <summary>A character too small to read, or one whose fallback font won't scale down: a short bar in its color.</summary>
    private static void Ink(DrawList dl, RectF cell, uint rgb, float a) =>
        dl.Rect(new RectF(cell.X, cell.Y + cell.H * 0.3f, MathF.Max(cell.W * 0.8f, 0.6f), MathF.Max(cell.H * 0.4f, 0.6f)), rgb, a * 0.75f);

    /// <summary>
    /// The cells the grid draws itself (<see cref="BoxDrawing"/>: blocks and powerline separators fill the cell, box
    /// lines are a line through it), as rectangles; false for any other character.
    /// </summary>
    internal static bool Shape(DrawList dl, int rune, RectF cell, uint rgb, float a)
    {
        if (!BoxDrawing.Handles(rune)) return false;
        if (rune is >= 0x2500 and < 0x2580)
            dl.Rect(new RectF(cell.X, cell.Y + cell.H / 2 - 0.5f, cell.W, MathF.Max(1, cell.H * 0.08f)), rgb, a * 0.8f);
        else dl.Rect(cell, rgb, rune is >= 0x2800 and <= 0x28FF ? a * 0.45f : a); // braille: dots, so lighter
        return true;
    }
}
