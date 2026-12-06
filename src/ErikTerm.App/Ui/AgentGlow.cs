using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// How a pane whose agent waits for the user looks: its status box turns red (<see cref="AgentCornerBox.Ink"/>) and a
/// soft red glow lies behind the pane's cells, so text stays on top.
/// <para>
/// agent_waiting_glow = "corner" (the default): a radial glow centred on the box (<see cref="Place"/>,
/// <see cref="Falloff"/>), fading in and out over <see cref="FadeMs"/> and breathing between 60% and 100%.
/// </para>
/// <para>
/// "edge" (<see cref="AgentEdgeGlow"/>): light seems to reflect off the frame all round the pane. Two layers, summed: a
/// tight <see cref="SheenPeak">sheen</see> right at the edge and a broad, very faint <see cref="WashPeak">wash</see>
/// that reaches a third of the way in, tinted toward the background so it colours the surface rather than shining on
/// it. Both fall smoothly to exactly 0, so the sum has no knee and no end (<see cref="Profile"/>). Coming in, the wash
/// spreads in as a wave, past its resting depth and a little brighter, then settles back (<see cref="Entrance"/>); then
/// it breathes, mostly at the edge (<see cref="Breathing"/>). Going out, everything fades from where it is over
/// <see cref="FadeMs"/>, the spread drawing back to the edge (<see cref="Exit"/>).
/// </para>
/// </summary>
internal static class AgentGlow
{
    /// <summary>The sheen's strength at the edge, at full intensity.</summary>
    public const float SheenPeak = 0.25f;
    /// <summary>The wash's strength at the edge, at full intensity: very faint, the spread does the work.</summary>
    public const float WashPeak = 0.075f;
    /// <summary>
    /// Where the sheen reaches exactly 0, as a fraction of the wash's resting depth; it falls exponentially, so it is
    /// down to 5% by 10% of the depth.
    /// </summary>
    public const float SheenWidth = 0.25f;
    /// <summary>How far past its resting depth the wash spreads on its way in.</summary>
    public const float Overshoot = 1.5f;
    /// <summary>How much brighter than at rest the wash is at the crest of that wave.</summary>
    public const float WaveBright = 1.4f;
    /// <summary>The wave: the wash rushing in, eased out.</summary>
    public const int WaveMs = 700;
    /// <summary>The settling: the wave relaxing back to rest, after <see cref="WaveMs"/>.</summary>
    public const int SettleMs = 900;
    /// <summary>The corner glow's strength at its centre, at full intensity.</summary>
    public const float CornerPeak = 0.35f;
    /// <summary>The corner glow's reach sideways from its centre, in points; <see cref="Aspect"/> times less up and down.</summary>
    public const float CornerReach = 220;
    public const float Aspect = 1.3f;
    /// <summary>The corner glow's dither in alpha levels: about one screen level each way at its dimmest breath.</summary>
    public const float CornerDither = 12;
    /// <summary>One breath: dim, bright, dim.</summary>
    public const int BreathMs = 2400;
    /// <summary>The breathing's low point for the sheen (the wash's is <see cref="WashLow"/>).</summary>
    public const float Low = 0.6f;
    /// <summary>The wash breathes less, so the pulse reads at the edge without the whole pane pumping.</summary>
    public const float WashLow = 0.7f;
    /// <summary>How much the spread shrinks at the bottom of a breath: light swelling gently inward and back.</summary>
    public const float BreathSpread = 0.04f;
    /// <summary>The steady intensity with animations off.</summary>
    public const float Steady = 0.85f;
    /// <summary>Redraws while a glow breathes: about 30 a second.</summary>
    public const int FrameMs = 33;
    /// <summary>How long the glow and the box's red take to go once the agent stops waiting.</summary>
    public const int FadeMs = 800;
    /// <summary>How far the spread draws back toward the edge as it fades out: to this fraction of where it was.</summary>
    public const float ExitSpread = 0.6f;

    /// <summary>Smootherstep of <paramref name="t"/>, clamped to 0..1: zero slope at both ends.</summary>
    public static float Smooth(float t)
    {
        if (!(t > 0)) return 0;
        if (t >= 1) return 1;
        return t * t * t * (t * (t * 6 - 15) + 10);
    }

    /// <summary>Cubic ease-out of <paramref name="t"/>, clamped to 0..1: quick at first, flat at the end.</summary>
    public static float EaseOut(float t)
    {
        if (!(t > 0)) return 0;
        if (t >= 1) return 1;
        float q = 1 - t;
        return 1 - q * q * q;
    }

    /// <summary>
    /// The look <paramref name="t"/> ms after the agent started waiting, without the wave (the corner glow): the glow
    /// and the box's red rise along a smootherstep over <see cref="FadeMs"/>, then it breathes from the peak.
    /// </summary>
    public static GlowLook FadeIn(long t, float low)
    {
        if (t >= FadeMs) return Breathing(t - FadeMs, low);
        float k = Smooth(t / (float)FadeMs);
        return new GlowLook(k, k, 1, k);
    }

    /// <summary>
    /// The look <paramref name="t"/> ms after the agent started waiting, with the wave (the edge glow). The sheen and the box's red come in along a
    /// smootherstep; the wash rushes in (ease-out) to <see cref="Overshoot"/> times its resting depth and
    /// <see cref="WaveBright"/> times its strength over <see cref="WaveMs"/>, then settles back to rest along a
    /// smootherstep over <see cref="SettleMs"/>, never below it. Every curve is flat where it hands over, and the
    /// breathing (<see cref="Breathing"/>) starts at its peak, which is rest: no kinks.
    /// </summary>
    public static GlowLook Entrance(long t, float low)
    {
        if (t >= WaveMs + SettleMs) return Breathing(t - WaveMs - SettleMs, low);
        float sheen = Smooth(t / (float)WaveMs), red = Smooth(t / (float)FadeMs);
        if (t <= WaveMs)
        {
            float k = EaseOut(t / (float)WaveMs);
            return new GlowLook(sheen, WaveBright * k, Overshoot * k, red);
        }
        float u = Smooth((t - WaveMs) / (float)SettleMs);
        return new GlowLook(sheen, WaveBright + (1 - WaveBright) * u, Overshoot + (1 - Overshoot) * u, red);
    }

    /// <summary>
    /// The look <paramref name="t"/> ms into the breathing, from the peak: the sheen between <paramref name="low"/>
    /// and full, the wash between <see cref="WashLow"/> and full, the spread swelling by <see cref="BreathSpread"/>;
    /// one breath every <see cref="BreathMs"/>, eased (a cosine).
    /// </summary>
    public static GlowLook Breathing(long t, float low)
    {
        float p = 0.5f + 0.5f * MathF.Cos(2 * MathF.PI * (t % BreathMs) / BreathMs);
        return new GlowLook(low + (1 - low) * p, WashLow + (1 - WashLow) * p, 1 - BreathSpread * (1 - p), 1);
    }

    /// <summary>
    /// The look <paramref name="t"/> ms after the agent stopped waiting, from <paramref name="from"/> as last drawn:
    /// all fading to 0 along a smootherstep over <see cref="FadeMs"/>, the spread drawing back toward the edge.
    /// </summary>
    public static GlowLook Exit(in GlowLook from, long t)
    {
        float k = 1 - Smooth(t / (float)FadeMs);
        return new GlowLook(from.Sheen * k, from.Wash * k, from.Spread * (ExitSpread + (1 - ExitSpread) * k), from.Red * k);
    }

    /// <summary>
    /// This frame's look for one pane, advancing its <paramref name="g"/>. Waiting starts the <see cref="Entrance"/>
    /// (with <paramref name="wave"/>, the edge glow) or the plain <see cref="FadeIn"/> (the corner glow); a glow still
    /// fading out meanwhile keeps fading under it, whichever is stronger showing, so nothing snaps. Done waiting starts
    /// the <see cref="Exit"/> from what was last drawn, mid-wave too. With animations off it's there (steady) or gone
    /// at once.
    /// </summary>
    public static GlowLook Step(ref GlowState g, bool waiting, long now, float animationMs, float low = Low, bool wave = false)
    {
        g.Wave = wave;
        if (animationMs <= 0)
        {
            g = new GlowState { On = waiting, Wave = wave, Last = waiting ? new GlowLook(Steady, Steady, 1, 1) : default };
            return g.Last;
        }
        if (waiting != g.On)
        {
            g.From = g.Last;
            g.On = waiting;
            g.At = now;
        }
        long t = now - g.At;
        GlowLook look;
        if (g.On)
        {
            look = wave ? Entrance(t, low) : FadeIn(t, low);
            if (t < FadeMs && g.From.Red > 0) look = GlowLook.Max(look, Exit(in g.From, t));
        }
        else look = t >= FadeMs ? default : Exit(in g.From, t);
        g.Last = look;
        return look;
    }

    /// <summary>
    /// The resting profile, for checking it: the strength <paramref name="s"/> of the resting depth in from the edge,
    /// sheen and wash summed. Monotonic, smooth, 0 from 1 on.
    /// </summary>
    public static float Profile(float s) =>
        SheenPeak * Sheen(MathF.Max(0, s) / SheenWidth) + WashPeak * Spread(MathF.Max(0, s));

    /// <summary>
    /// The sheen's fall at <paramref name="d"/> of its width: exponential, exp(−7·d), like light scattering off a
    /// surface, windowed by (1 − d⁴)² to reach exactly 0 at 1 with no slope left; 1 at 0 and before. Its sharpest bend
    /// is at the frame, not where it hands over to the wash, so the sum shows no knee (a gaussian bends hardest just
    /// where it ends).
    /// </summary>
    public static float Sheen(float d)
    {
        if (d <= 0) return 1;
        if (!(d < 1)) return 0;
        float d2 = d * d, w = 1 - d2 * d2;
        return MathF.Exp(-7 * d) * w * w;
    }

    /// <summary>
    /// The wash's fall at <paramref name="d"/> of its depth: a gentle gaussian, exp(−1.8·d²), windowed by (1 − d⁴)² to
    /// reach exactly 0 at 1 with no slope left, for a long tail; 1 at 0 and before.
    /// </summary>
    public static float Spread(float d)
    {
        if (d <= 0) return 1;
        if (!(d < 1)) return 0;
        float d2 = d * d, w = 1 - d2 * d2;
        return MathF.Exp(-1.8f * d2) * w * w;
    }

    /// <summary>The wash's colour: the danger colour leaning toward the background, so it tints rather than shines.</summary>
    public static uint WashColor(Theme th) => Colors.Mix(th.Danger, th.Background, 0.4f);

    /// <summary>
    /// The corner glow's falloff at <paramref name="d"/>, the distance from its centre as a fraction of its reach:
    /// (1 − d²)³, flat at the centre and reaching 0 at the reach with no slope left, so it has no visible edge.
    /// </summary>
    public static float Falloff(float d)
    {
        if (!(d < 1)) return 0;
        float q = 1 - d * d;
        return q * q * q;
    }

    /// <summary>
    /// Where the corner glow's texture goes, in whole pixels: centred on the box's <paramref name="surface"/> (as it is
    /// now, animating), or on the pane's top-right corner when there's no box.
    /// </summary>
    public static RectF Place(RectF surface, RectF pane, Theme th)
    {
        float cx = surface.W > 0 ? surface.X + surface.W / 2 : pane.Right;
        float cy = surface.H > 0 ? surface.Y + surface.H / 2 : pane.Y;
        var (w, h) = Size(th);
        return new RectF(MathF.Round(cx - w / 2f), MathF.Round(cy - h / 2f), w, h);
    }

    /// <summary>The corner glow's texture size in pixels: twice its reach, <see cref="Aspect"/> times less tall.</summary>
    public static (int W, int H) Size(Theme th)
    {
        int rx = (int)MathF.Round(th.S(CornerReach)), ry = (int)MathF.Round(th.S(CornerReach) / Aspect);
        return (2 * Math.Max(1, rx), 2 * Math.Max(1, ry));
    }

    /// <summary>
    /// The corner glow's alpha bytes, <paramref name="w"/> × <paramref name="h"/>: <see cref="Falloff"/> over the
    /// ellipse, centred, at full range, dithered by <see cref="CornerDither"/> levels. It is drawn pixel for pixel and
    /// scaled down to <see cref="CornerPeak"/> and the breathing on the way, so without the dither the screen's 8-bit
    /// steps would show as rings.
    /// </summary>
    public static void FillCorner(Span<byte> alpha, int w, int h)
    {
        float cx = w / 2f, cy = h / 2f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                alpha[y * w + x] = Dithered(Falloff(MathF.Sqrt(Sq((x + 0.5f - cx) / cx) + Sq((y + 0.5f - cy) / cy))), x, y, CornerDither);
    }

    private static float Sq(float v) => v * v;

    /// <summary>
    /// <paramref name="f"/> (0 to 1) as an alpha byte with ± <paramref name="amount"/>/2 levels of noise (by default
    /// <see cref="Dither"/>); exactly 0 and 255 stay as they are, so pieces next to each other match.
    /// </summary>
    public static byte Dithered(float f, int x, int y, float amount = Dither)
    {
        if (f <= 0) return 0;
        if (f >= 1) return 255;
        return (byte)Math.Clamp(MathF.Round(f * 255 + (Noise(x, y) - 0.5f) * amount), 1, 254);
    }

    /// <summary>
    /// The sheen's dither in alpha levels: drawn at about 0.25, it moves the screen one level per five or so of these,
    /// so this is about one screen level each way.
    /// </summary>
    public const float Dither = 16;

    /// <summary>
    /// The wash's dither in alpha levels: drawn at under 0.1, it moves the screen one level per 15 to 20 of these, so it
    /// needs this much to break its wide, shallow steps into grain.
    /// </summary>
    public const float WashDither = 40;

    /// <summary>Interleaved gradient noise (Jimenez): 0 to 1, evenly spread with no visible pattern.</summary>
    public static float Noise(int x, int y)
    {
        float v = 52.9829189f * Frac(0.06711056f * x + 0.00583715f * y);
        return Frac(v);
    }

    private static float Frac(float v) => v - MathF.Floor(v);
}

/// <summary>
/// One frame of a glow: the sheen's and the wash's strength (1 at rest), how far the wash spreads (1 at its resting
/// depth) and how red the box is. The corner glow has one layer: <see cref="Sheen"/> is its intensity.
/// </summary>
internal readonly record struct GlowLook(float Sheen, float Wash, float Spread, float Red)
{
    /// <summary>Each part the stronger of the two.</summary>
    public static GlowLook Max(in GlowLook a, in GlowLook b) =>
        new(MathF.Max(a.Sheen, b.Sheen), MathF.Max(a.Wash, b.Wash), MathF.Max(a.Spread, b.Spread), MathF.Max(a.Red, b.Red));

    /// <summary>Nothing left to draw.</summary>
    public bool Gone => Sheen <= 0.002f && Wash <= 0.002f;
}

/// <summary>
/// A pane's glow (<see cref="AgentGlow.Step"/>): whether its agent waits (<see cref="On"/>) and since when
/// (<see cref="At"/>), whether it comes in with the wave (<see cref="Wave"/>), the look it changed from
/// (<see cref="From"/>) and the one last drawn (<see cref="Last"/>).
/// </summary>
internal struct GlowState
{
    public bool On, Wave;
    public long At;
    public GlowLook From, Last;

    /// <summary>The box's red as last drawn.</summary>
    public readonly float Red => Last.Red;

    /// <summary>
    /// Still coming in (the wave and its settling) or going out at <paramref name="now"/>: the window draws every frame
    /// till it rests.
    /// </summary>
    public readonly bool FadingAt(long now)
    {
        if (!On) return now - At < AgentGlow.FadeMs && From.Red > 0;
        long coming = Wave ? AgentGlow.WaveMs + AgentGlow.SettleMs : AgentGlow.FadeMs;
        return now - At < coming;
    }
}

/// <summary>Writes a glow texture's alpha, <paramref name="w"/> × <paramref name="h"/>.</summary>
internal delegate void GlowFill(Span<byte> alpha, int w, int h);

/// <summary>
/// A glow's texture for one window: white, its alpha from <paramref name="fill"/>, built once per size (the pane's
/// size bucket, the UI scale) and drawn tinted, pixel for pixel or scaled with nearest sampling, which keeps the dither.
/// </summary>
#pragma warning disable S6640 // the texture's pixels are pinned and handed to SDL_UpdateTexture through a pointer
internal sealed unsafe class GlowTexture(GlowFill fill) : IDisposable
#pragma warning restore S6640
{
    private nint _texture;
    private int _w, _h;

    /// <summary>The texture at <paramref name="w"/> × <paramref name="h"/>, made (again) when the size changed.</summary>
    public nint Get(nint renderer, int w, int h)
    {
        if (_texture != 0 && w == _w && h == _h) return _texture;
        Dispose();
        var alpha = new byte[w * h];
        fill(alpha, w, h);
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < alpha.Length; i++)
        {
            rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255;
            rgba[i * 4 + 3] = alpha[i];
        }
        _texture = Sdl.CreateTexture(renderer, Sdl.PIXELFORMAT_RGBA32, Sdl.TEXTUREACCESS_STATIC, w, h);
        if (_texture == 0) return 0;
        Sdl.SetTextureBlendMode(_texture, Sdl.BLENDMODE_BLEND);
        fixed (byte* p = rgba) Sdl.UpdateTexture(_texture, null, p, w * 4);
        (_w, _h) = (w, h);
        return _texture;
    }

    public void Dispose()
    {
        if (_texture != 0) Sdl.DestroyTexture(_texture);
        _texture = 0;
    }
}
