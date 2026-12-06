namespace ErikTerm.Ui;

/// <summary>
/// The geometry of the ring spinner (ErikTerm.App/Ui/Spinner.cs draws it): a faint full-circle track and an arc of
/// <see cref="SweepDegrees"/> with round caps over it, turning once per <see cref="TurnMs"/>. Angles are radians in
/// screen space (y down, so they run clockwise), 0 at three o'clock. Coverage is per pixel, for anti-aliased edges.
/// </summary>
public static class RingSpinner
{
    public const float SweepDegrees = 100;
    public const long TurnMs = 1000;
    /// <summary>The track's opacity, relative to the arc's.</summary>
    public const float TrackAlpha = 0.25f;

    public static float Sweep => SweepDegrees * MathF.PI / 180;

    /// <summary>The clock to draw with: <paramref name="now"/>, or 0 (a still ring, its arc from twelve o'clock) when animations are off or motion is reduced.</summary>
    public static long Clock(long now, float animationMs) => animationMs > 0 ? now : 0;

    /// <summary>Where the arc starts at <paramref name="timeMs"/>: twelve o'clock at 0, one smooth turn per <see cref="TurnMs"/>.</summary>
    public static float StartAngle(long timeMs)
    {
        long phase = ((timeMs % TurnMs) + TurnMs) % TurnMs;
        return -MathF.PI / 2 + 2 * MathF.PI * phase / TurnMs;
    }

    /// <summary>How much of the pixel at (<paramref name="dx"/>, <paramref name="dy"/>) from the centre the track covers; <paramref name="radius"/> is the middle of the stroke.</summary>
    public static float TrackCoverage(float dx, float dy, float radius, float thickness) =>
        CoverageAt(MathF.Abs(MathF.Sqrt(dx * dx + dy * dy) - radius), thickness);

    /// <summary>
    /// How much of the pixel the arc covers: along the arc, the distance to the stroke's middle; past its ends, the
    /// distance to the nearer end, which makes the caps round.
    /// </summary>
    public static float ArcCoverage(float dx, float dy, float radius, float thickness, float start, float sweep)
    {
        float distance = MathF.Sqrt(dx * dx + dy * dy);
        float along = Normalize(MathF.Atan2(dy, dx) - start);
        if (along <= sweep) return CoverageAt(MathF.Abs(distance - radius), thickness);
        float end = start + sweep;
        float toStart = Distance(dx, dy, radius * MathF.Cos(start), radius * MathF.Sin(start));
        float toEnd = Distance(dx, dy, radius * MathF.Cos(end), radius * MathF.Sin(end));
        return CoverageAt(MathF.Min(toStart, toEnd), thickness);
    }

    private static float CoverageAt(float fromMiddle, float thickness) => Math.Clamp(thickness / 2 + 0.5f - fromMiddle, 0, 1);

    private static float Distance(float x0, float y0, float x1, float y1) => MathF.Sqrt((x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1));

    /// <summary>The angle in [0, 2π).</summary>
    private static float Normalize(float angle)
    {
        float turn = 2 * MathF.PI;
        angle %= turn;
        return angle < 0 ? angle + turn : angle;
    }
}
