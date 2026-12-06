using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// The ring spinner: a thin track at a quarter of the colour's opacity and an arc of about 100° with round caps,
/// one turn a second (<see cref="RingSpinner"/> has the geometry). Drawn pixel by pixel with anti-aliased coverage,
/// like <see cref="DrawList.RoundedOutline"/>: the atlas has no arcs. Pass <see cref="RingSpinner.Clock"/> as
/// the ink's <see cref="SpinnerInk.TimeMs"/> so it stands still when animations are off.
/// </summary>
internal static class Spinner
{
    /// <summary>
    /// The usual size next to text of <paramref name="em"/> pixels: 0.8 em across with a <c>S(2)</c> stroke, centred on
    /// (<paramref name="cx"/>, <paramref name="cy"/>). The ink's <see cref="SpinnerInk.TimeMs"/> goes through <see cref="RingSpinner.Clock"/>
    /// (0, a still ring, when animations are off); pass 0 for one that never turns.
    /// </summary>
    public static void DrawEm(DrawList dl, Theme th, float cx, float cy, float em, SpinnerInk ink)
    {
        float stroke = MathF.Max(1, th.S(2)), outer = em * 0.4f;
        Draw(dl, cx, cy, outer - stroke / 2, stroke, ink with { TimeMs = RingSpinner.Clock(ink.TimeMs, th.AnimationMs) });
    }

    /// <param name="radius">To the middle of the stroke.</param>
    public static void Draw(DrawList dl, float cx, float cy, float radius, float thickness, SpinnerInk ink)
    {
        var (rgb, alpha, timeMs) = ink;
        if (alpha <= 0.002f || radius <= 0) return;
        float start = RingSpinner.StartAngle(timeMs), sweep = RingSpinner.Sweep;
        float reach = radius + thickness / 2 + 1;
        int left = (int)MathF.Floor(cx - reach), right = (int)MathF.Ceiling(cx + reach);
        int top = (int)MathF.Floor(cy - reach), bottom = (int)MathF.Ceiling(cy + reach);
        for (int y = top; y < bottom; y++)
        {
            float dy = y + 0.5f - cy;
            for (int x = left; x < right; x++)
            {
                float dx = x + 0.5f - cx;
                float arc = RingSpinner.ArcCoverage(dx, dy, radius, thickness, start, sweep);
                float track = arc >= 0.99f ? 0 : RingSpinner.TrackCoverage(dx, dy, radius, thickness);
                if (track > 0.02f) dl.Rect(x, y, x + 1, y + 1, rgb, alpha * RingSpinner.TrackAlpha * track);
                if (arc > 0.02f) dl.Rect(x, y, x + 1, y + 1, rgb, alpha * arc);
            }
        }
    }
}

/// <summary>A spinner's colour, opacity and clock (see <see cref="Spinner"/> for what the clock means).</summary>
internal readonly record struct SpinnerInk(uint Rgb, float Alpha, long TimeMs);
