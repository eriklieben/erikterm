using ErikTerm.App.Rendering;

namespace ErikTerm.App.Ui;

/// <summary>
/// Icons before a tab's title: the container (a pane's shell runs in a container, WindowFeatures/WindowContainers.cs) and
/// the robot (a pane was opened by a scheduled run, Automations/AutomationOrigin.cs).
/// </summary>
internal static class ContainerIcon
{
    /// <summary>
    /// The cube before the title of a tab whose shell runs in a container (the tab bar, the Ctrl+Tab list), in the
    /// scheme's blue so it follows the theme, a little dimmer when not <paramref name="lit"/> (active or hovered, 0..1). Returns the width it covers.
    /// </summary>
    public static float Draw(DrawList dl, Theme th, float x, float baseline, float px, float lit, float a)
    {
        float size = MathF.Round(px * 1.05f);
        var g = dl.Atlas.Get(Icons.Container, FontStyle.Regular, size);
        dl.Glyph(Icons.Container, x, baseline, size, th.Info, (0.8f + 0.2f * lit) * a);
        return MathF.Max(g.Advance, g.Left + g.Width); // a Nerd Font icon may draw wider than its advance
    }

    /// <summary>The robot before the title of a tab a scheduled run opened, in the accent colour, dimmer when not <paramref name="lit"/>. Returns its width.</summary>
    public static float DrawRobot(DrawList dl, Theme th, float x, float baseline, float px, float lit, float a)
    {
        float size = MathF.Round(px * 1.05f);
        var g = dl.Atlas.Get(Icons.Robot, FontStyle.Regular, size);
        dl.Glyph(Icons.Robot, x, baseline, size, th.Accent, (0.75f + 0.25f * lit) * a);
        return MathF.Max(g.Advance, g.Left + g.Width);
    }
}
