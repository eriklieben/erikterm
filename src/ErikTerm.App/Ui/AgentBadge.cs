using ErikTerm.App.Rendering;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>
/// Drawing for agent status: the colored dot (tabs, pane picker, overview, the corner box). The box in a pane's
/// top-right corner is <see cref="AgentCornerBox"/>; a waiting pane's glow is <see cref="AgentGlow"/>.
/// </summary>
internal static class AgentBadge
{
    /// <summary>Period of the "working" pulse.</summary>
    public const int PulseMs = 1600;

    public static uint Color(Theme th, AgentState s) => s switch
    {
        AgentState.Waiting => th.Danger,
        AgentState.Working => th.Warning,
        AgentState.Done => th.Info,
        _ => th.Muted,
    };

    /// <summary>0.45–1: a soft breathing alpha for working dots.</summary>
    public static float Pulse(long now) => 0.725f + 0.275f * MathF.Sin(now % PulseMs / (float)PulseMs * MathF.Tau);

    /// <summary>Where a status dot goes: centred at (<see cref="CenterX"/>, <see cref="CenterY"/>), <see cref="Size"/> across.</summary>
    public readonly record struct DotSpot(float CenterX, float CenterY, float Size);

    /// <summary>A status dot at <paramref name="at"/>. Working pulses; waiting gets a faint halo ring; idle is an empty outline, no color.</summary>
    public static void Dot(DrawList dl, Theme th, AgentState s, in DotSpot at, float alpha, long now)
    {
        if (s == AgentState.None || alpha <= 0.002f) return;
        float cx = at.CenterX, cy = at.CenterY, d = at.Size;
        uint c = Color(th, s);
        if (s == AgentState.Idle)
        {
            Ring(dl, MathF.Round(cx - d / 2), MathF.Round(cy - d / 2), d, MathF.Max(1, MathF.Round(th.S(1))), c, alpha);
            return;
        }
        float a = alpha * (s == AgentState.Working ? Pulse(now) : 1);
        if (s == AgentState.Waiting)
        {
            float ring = MathF.Round(d * 1.9f);
            dl.RoundRect(new RectF(cx - ring / 2, cy - ring / 2, ring, ring), ring / 2, c, 0.22f * alpha);
        }
        dl.RoundRect(new RectF(MathF.Round(cx - d / 2), MathF.Round(cy - d / 2), d, d), d / 2, c, a);
    }

    /// <summary>
    /// An antialiased circle outline, pixel by pixel: the rounded shapes in the atlas are all filled, and painting a smaller
    /// circle inside one would need to know the color behind it, which on a translucent or tinted tab isn't a single color.
    /// </summary>
    private static void Ring(DrawList dl, float left, float top, float d, float width, uint color, float alpha)
    {
        float centre = d / 2, radius = centre - width / 2;
        int size = (int)MathF.Ceiling(d);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = x + 0.5f - centre, dy = y + 0.5f - centre;
                float coverage = Math.Clamp(width / 2 + 0.5f - MathF.Abs(MathF.Sqrt(dx * dx + dy * dy) - radius), 0, 1);
                if (coverage > 0.02f) dl.Rect(left + x, top + y, left + x + 1, top + y + 1, color, alpha * coverage);
            }
    }

    /// <summary>
    /// Corner radius of the marks in a pane's corner, in UI points: the status box's curves and the broadcast outline.
    /// It matches a window with rounded corners.
    /// </summary>
    public const float CornerRadius = 8;
}
