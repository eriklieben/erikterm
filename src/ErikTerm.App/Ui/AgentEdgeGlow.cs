using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>How a piece of the edge glow is drawn (<see cref="AgentEdgeGlow.Pieces"/>).</summary>
internal enum EdgeGlowKind
{
    /// <summary>A corner: the glow rounds off round a point (the texture's d × d tile).</summary>
    Corner,
    /// <summary>The fall along y, repeated along x (the texture's <see cref="AgentEdgeGlow.Tile"/>-wide block right of the corner).</summary>
    AcrossY,
    /// <summary>The fall along x, repeated along y (the texture's <see cref="AgentEdgeGlow.Tile"/>-tall block below the corner).</summary>
    AcrossX,
}

/// <summary>
/// One piece of the edge glow: where it goes, what it is, and which way the glow falls in it. <see cref="FlipX"/> and
/// <see cref="FlipY"/> mean its texture runs from the right or the bottom, so the glow is strongest on that side.
/// </summary>
internal readonly record struct EdgeGlowPiece(RectF At, EdgeGlowKind Kind, bool FlipX = false, bool FlipY = false);

/// <summary>
/// agent_waiting_glow = "edge": light reflected off the frame all round a waiting pane (<see cref="AgentGlow"/> has the
/// two layers, their timing and colours). Both start at the outer edge of what the pane owns (the window's edge, or the
/// middle of the gap to a neighbour) and fall inward: the sheen over its narrow width, the wash to about
/// <see cref="Depth"/> of the pane's smaller side. A layer's strength is that of the distance to a rectangle inset by its
/// depth, so the corners round off and two edges never add up there. Each layer is a 9-slice of one dithered texture,
/// drawn with nearest sampling: the corner tiles, and the edges as a <see cref="Tile"/>-pixel block of the fall
/// repeated along them, so the dither is two-dimensional everywhere. The wash's texture is built at its resting depth
/// and drawn scaled along the depth to the spread of the moment, so the wave costs nothing per frame: pixel for pixel
/// at rest, and only enlarged on the way in (shrinking would sample the dither on a stride and show it as rings).
/// The status box sits in the strongest part.
/// </summary>
internal static class AgentEdgeGlow
{
    /// <summary>How far into the pane the wash reaches at rest, as a fraction of the pane's smaller side.</summary>
    public const float Depth = 0.3f;
    /// <summary>The sheen's breathing low point: deeper than the corner glow's, so the edge visibly pulses.</summary>
    public const float Low = 0.4f;
    /// <summary>The pieces <see cref="Pieces"/> writes: four corners and four strips.</summary>
    public const int PieceCount = 8;
    /// <summary>The length of the edge blocks in the texture, repeated along each edge.</summary>
    public const int Tile = 64;

    /// <summary>The texture's side for depth <paramref name="d"/>: the corner tile and a <see cref="Tile"/> block.</summary>
    public static int TextureSize(int d) => d + Tile;

    /// <summary>The sheen's texture (<see cref="Fill"/> with <see cref="AgentGlow.Sheen"/>).</summary>
    public static void FillSheen(Span<byte> alpha, int w, int h) => Fill(alpha, w, h, AgentGlow.Sheen, AgentGlow.Dither);

    /// <summary>The wash's texture (<see cref="Fill"/> with <see cref="AgentGlow.Spread"/>).</summary>
    public static void FillWash(Span<byte> alpha, int w, int h) => Fill(alpha, w, h, AgentGlow.Spread, AgentGlow.WashDither);

    /// <summary>
    /// A layer's texture, (d + <see cref="Tile"/>) square for depth d, with <paramref name="fall"/> (1 at the outer
    /// edge, 0 at the depth): the corner tile (d × d at 0, 0, strength rising with the distance from its top-left, which
    /// is where the layer ends), the fall along y in the block right of it and along x in the block below it; dithered
    /// by <paramref name="dither"/> alpha levels.
    /// </summary>
    public static void Fill(Span<byte> alpha, int w, int h, Func<float, float> fall, float dither)
    {
        int d = h - Tile;
        alpha.Clear();
        for (int j = 0; j < d; j++)
            for (int i = 0; i < d; i++)
            {
                float r = MathF.Sqrt((i + 0.5f) * (i + 0.5f) + (j + 0.5f) * (j + 0.5f)) / d;
                alpha[j * w + i] = AgentGlow.Dithered(fall(1 - r), i, j, dither);
            }
        for (int k = 0; k < d; k++)
        {
            float f = fall(1 - (k + 0.5f) / d);
            for (int t = 0; t < Tile; t++)
            {
                alpha[k * w + d + t] = AgentGlow.Dithered(f, d + t, k, dither);
                alpha[(d + t) * w + k] = AgentGlow.Dithered(f, k, d + t, dither);
            }
        }
    }

    /// <summary>
    /// The pane with what it owns round it, in whole pixels: up to the window's edge (or a bar's) where it touches the
    /// content's edge, else half the gap to its neighbour, so two waiting neighbours meet on the divider. With
    /// <paramref name="behindBars"/> (the edge glow) the window's edge, as if no notification bar showed: the glow goes
    /// on behind a bar, which is drawn over it, instead of stopping in a hard line at the bar's edge.
    /// </summary>
    public static RectF Outer(RectF pane, in PaneArea area, bool behindBars = false)
    {
        var c = area.Content;
        var o = behindBars ? area.BehindBars : area.Outer;
        float half = area.Gap / 2;
        float l = pane.X - c.X < 1 ? o.X : pane.X - half;
        float t = pane.Y - c.Y < 1 ? o.Y : pane.Y - half;
        float r = c.Right - pane.Right < 1 ? o.Right : pane.Right + half;
        float b = c.Bottom - pane.Bottom < 1 ? o.Bottom : pane.Bottom + half;
        l = MathF.Round(l); t = MathF.Round(t); r = MathF.Round(r); b = MathF.Round(b);
        return new RectF(l, t, r - l, b - t);
    }

    /// <summary>
    /// The wash's resting depth in pixels for a pane: from its outer edge across the widest strip it owns outside
    /// itself (a notification bar's room included), then <see cref="Depth"/> of its smaller side into it; in steps of 8
    /// pixels, so a resize doesn't rebuild the textures every frame.
    /// </summary>
    public static int DepthFor(RectF pane, RectF outer)
    {
        float owned = MathF.Max(MathF.Max(pane.X - outer.X, pane.Y - outer.Y), MathF.Max(outer.Right - pane.Right, outer.Bottom - pane.Bottom));
        float d = Depth * MathF.Min(pane.W, pane.H) + MathF.Max(0, owned);
        return Math.Max(8, (int)MathF.Round(d / 8) * 8);
    }

    /// <summary>
    /// The pieces in <paramref name="outer"/> (what the pane owns, whole pixels) for depth <paramref name="d"/> from
    /// its edge: four corner tiles and four strips that tile the band exactly, with no overlap; the middle gets
    /// nothing. Returns how many were written: <see cref="PieceCount"/>, or 0 when the area is too small.
    /// </summary>
    public static int Pieces(RectF outer, int d, Span<EdgeGlowPiece> into)
    {
        float x0 = outer.X, y0 = outer.Y, x1 = outer.Right, y1 = outer.Bottom;
        float dd = MathF.Min(d, MathF.Floor(MathF.Min(outer.W, outer.H) / 2));
        if (dd < 1) return 0;
        float ix0 = x0 + dd, iy0 = y0 + dd, ix1 = x1 - dd, iy1 = y1 - dd;
        into[0] = new(Span(x0, y0, ix0, iy0), EdgeGlowKind.Corner, FlipX: true, FlipY: true);
        into[1] = new(Span(ix0, y0, ix1, iy0), EdgeGlowKind.AcrossY, FlipY: true);
        into[2] = new(Span(ix1, y0, x1, iy0), EdgeGlowKind.Corner, FlipY: true);
        into[3] = new(Span(x0, iy0, ix0, iy1), EdgeGlowKind.AcrossX, FlipX: true);
        into[4] = new(Span(ix1, iy0, x1, iy1), EdgeGlowKind.AcrossX);
        into[5] = new(Span(x0, iy1, ix0, y1), EdgeGlowKind.Corner, FlipX: true);
        into[6] = new(Span(ix0, iy1, ix1, y1), EdgeGlowKind.AcrossY);
        into[7] = new(Span(ix1, iy1, x1, y1), EdgeGlowKind.Corner);
        return PieceCount;
    }

    private static RectF Span(float x0, float y0, float x1, float y1) => new(x0, y0, x1 - x0, y1 - y0);

    /// <summary>
    /// The texture coordinates for <paramref name="p"/> in a texture built for depth <paramref name="d"/>: the corner
    /// tile whole; for a strip, a block <paramref name="length"/> texels long (at most <see cref="Tile"/>) of its fall.
    /// </summary>
    public static QuadUv Uv(in EdgeGlowPiece p, int d, float length = Tile)
    {
        float size = TextureSize(d);
        var (u0, u1, v0, v1) = p.Kind switch
        {
            EdgeGlowKind.AcrossY => (d, d + length, 0f, (float)d),
            EdgeGlowKind.AcrossX => (0f, (float)d, d, d + length),
            _ => (0f, (float)d, 0f, (float)d),
        };
        if (p.FlipX && p.Kind != EdgeGlowKind.AcrossY) (u0, u1) = (u1, u0);
        if (p.FlipY && p.Kind != EdgeGlowKind.AcrossX) (v0, v1) = (v1, v0);
        return new QuadUv(u0 / size, v0 / size, u1 / size, v1 / size);
    }

    /// <summary>
    /// Draws a layer in <paramref name="outer"/> reaching <paramref name="depth"/> pixels in, from its texture built for
    /// depth <paramref name="built"/> (scaled along the depth when they differ), at <paramref name="alpha"/>, tinted
    /// <paramref name="color"/>: the corners of <see cref="Pieces"/> once, the strips as blocks of <see cref="Tile"/>.
    /// </summary>
    public static void Draw(DrawList dl, nint texture, RectF outer, int depth, int built, uint color, float alpha)
    {
        if (depth < 1 || alpha <= 0.002f) return;
        Span<EdgeGlowPiece> pieces = stackalloc EdgeGlowPiece[PieceCount];
        int n = Pieces(outer, depth, pieces);
        foreach (ref readonly var p in pieces[..n])
        {
            var at = p.At;
            if (at.W <= 0 || at.H <= 0) continue;
            if (p.Kind == EdgeGlowKind.Corner)
                dl.Image(texture, new QuadCorners(at.X, at.Y, at.Right, at.Bottom), Uv(in p, built), color, alpha, Sdl.SCALEMODE_NEAREST);
            else DrawStrip(dl, texture, in p, built, color, alpha);
        }
    }

    /// <summary>A strip piece of <see cref="Draw"/>, in blocks of <see cref="Tile"/> along its length.</summary>
    private static void DrawStrip(DrawList dl, nint texture, in EdgeGlowPiece p, int built, uint color, float alpha)
    {
        var at = p.At;
        if (p.Kind == EdgeGlowKind.AcrossY)
            for (float x = at.X; x < at.Right; x += Tile)
            {
                float len = MathF.Min(Tile, at.Right - x);
                dl.Image(texture, new QuadCorners(x, at.Y, x + len, at.Bottom), Uv(in p, built, len), color, alpha, Sdl.SCALEMODE_NEAREST);
            }
        else
            for (float y = at.Y; y < at.Bottom; y += Tile)
            {
                float len = MathF.Min(Tile, at.Bottom - y);
                dl.Image(texture, new QuadCorners(at.X, y, at.Right, y + len), Uv(in p, built, len), color, alpha, Sdl.SCALEMODE_NEAREST);
            }
    }
}
