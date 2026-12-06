using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>The hairline under the tab bar (Ui/TabBar.cs): one physical pixel, on whole pixels, along the bar's bottom.</summary>
public class TabBarLineTests
{
    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    [Arguments(2f)]
    public async Task The_line_is_one_pixel_on_the_bars_bottom_edge_at_any_scale(float scale)
    {
        // Arrange: a bar inside 15 px of padding in a 1430 px window.
        var th = new Theme { Scale = scale };

        // Act
        var line = TabBar.Line(th, 15, 15, 1400);

        // Assert: one pixel thick, not the scale; right under the bar; on whole pixels; as wide as the bar.
        await Assert.That(line.H).IsEqualTo(1f);
        await Assert.That(line.Y).IsEqualTo(15 + TabBar.Height(th));
        await Assert.That(line.Y).IsEqualTo(MathF.Round(line.Y));
        await Assert.That(line.X).IsEqualTo(15f);
        await Assert.That(line.W).IsEqualTo(1400f);
    }

    [Test]
    public async Task The_tabs_get_as_much_room_below_them_as_the_top_padding()
    {
        // Arrange: 15 px of top padding at 1.5x.
        var th = new Theme { Scale = 1.5f };

        // Act
        var line = TabBar.Line(th, 15, 15, 1400, below: 15);

        // Assert: the line 15 px below the bar's rect.
        await Assert.That(line.Y).IsEqualTo(15 + TabBar.Height(th) + 15);
    }

    [Test]
    public async Task A_bar_between_pixels_still_gets_a_crisp_line()
    {
        // Arrange: a bar sliding in, half a pixel down.
        var th = new Theme { Scale = 1.5f };

        // Act
        var line = TabBar.Line(th, 15.4f, 15.5f, 1399.6f);

        // Assert
        await Assert.That(line.Y).IsEqualTo(MathF.Round(line.Y));
        await Assert.That(line.X).IsEqualTo(15f);
        await Assert.That(line.W).IsEqualTo(1400f);
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    [Arguments(2f)]
    public async Task The_room_below_the_line_ends_where_the_tab_bars_room_ends(float scale)
    {
        // Arrange
        var th = new Theme { Scale = scale };
        var line = TabBar.Line(th, 15, 15, 1400, below: 15);

        // Act
        float end = line.Bottom + TabBar.BelowLine(th);

        // Assert: the tab bar takes its height, room as tall as the top padding below it, and 4 pt
        // (TabBarController.Reserve).
        await Assert.That(end).IsEqualTo(15 + TabBar.Height(th) + 15 + MathF.Round(th.S(4)));
    }
}
