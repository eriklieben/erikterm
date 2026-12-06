using System.Text;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// The agent status box in a pane's corner (Ui/AgentCornerBox.cs): which shape it takes, its size and place, the texts
/// it shows, and when it turns see-through over the terminal's text.
/// </summary>
public class AgentCornerBoxTests
{
    private static readonly Theme Th = new();
    private static readonly RectF Wide = new(0, 0, 800, 400);

    private static void Feed(Terminal t, string text) => t.Feed(Encoding.UTF8.GetBytes(text));

    // ---- Shape and state ------------------------------------------------------------------------

    [Test]
    [Arguments(false, false, 800f, "Collapsed")]
    [Arguments(false, true, 800f, "Expanded")]
    [Arguments(true, true, 800f, "None")]
    [Arguments(false, true, 120f, "Dot")]
    [Arguments(false, false, 30f, "None")]
    public async Task The_shape_follows_the_state_and_the_pane_width(bool hidden, bool expanded, float width, string expected)
    {
        // Act
        var shape = AgentCornerBox.ShapeFor(hidden, expanded, new RectF(0, 0, width, 300), Th);

        // Assert
        await Assert.That(shape.ToString()).IsEqualTo(expected);
    }

    [Test]
    public async Task A_pane_too_low_for_a_box_shows_none()
    {
        // Act
        var shape = AgentCornerBox.ShapeFor(hidden: false, expanded: false, new RectF(0, 0, 800, 30), Th);

        // Assert
        await Assert.That(shape).IsEqualTo(AgentBoxShape.None);
    }

    [Test]
    [Arguments(null, AgentStatusBox.Collapsed, false)]
    [Arguments(null, AgentStatusBox.Expanded, true)]
    [Arguments(false, AgentStatusBox.Expanded, false)]
    [Arguments(true, AgentStatusBox.Collapsed, true)]
    public async Task A_pane_toggled_by_hand_overrides_the_setting(bool? byHand, AgentStatusBox setting, bool expected)
    {
        // Act
        bool expanded = AgentCornerBox.IsExpanded(byHand, setting);

        // Assert
        await Assert.That(expanded).IsEqualTo(expected);
    }

    [Test]
    [Arguments(null, AgentStatusBox.Hidden, true)]
    [Arguments(null, AgentStatusBox.Collapsed, false)]
    [Arguments(false, AgentStatusBox.Hidden, false)]
    [Arguments(true, AgentStatusBox.Expanded, true)]
    public async Task Show_or_hide_this_session_overrides_the_setting(bool? thisSession, AgentStatusBox setting, bool expected)
    {
        // Act
        bool hidden = AgentCornerBox.IsHidden(thisSession, setting);

        // Assert
        await Assert.That(hidden).IsEqualTo(expected);
    }

    // ---- Rows and size --------------------------------------------------------------------------

    [Test]
    [Arguments("Expanded", 90f, 40f, true, 3)]
    [Arguments("Expanded", 0f, 40f, false, 2)]
    [Arguments("Expanded", 0f, 0f, true, 2)]
    [Arguments("Expanded", 0f, 0f, false, 1)]
    [Arguments("Collapsed", 90f, 40f, true, 1)]
    [Arguments("Dot", 0f, 0f, false, 1)]
    [Arguments("None", 90f, 40f, true, 0)]
    public async Task The_expanded_box_leaves_out_lines_it_has_nothing_for(string shapeName, float doing, float amount, bool bar, int expected)
    {
        // Arrange
        var widths = new AgentBoxWidths(100, doing, amount, 0);
        var shape = Enum.Parse<AgentBoxShape>(shapeName);

        // Act
        int rows = AgentCornerBox.Rows(shape, in widths, bar);

        // Assert
        await Assert.That(rows).IsEqualTo(expected);
    }

    [Test]
    public async Task Collapsed_without_usage_is_just_the_dot()
    {
        // Arrange
        var none = new AgentBoxWidths(100, 80, 0, 30);

        // Act
        var collapsed = AgentCornerBox.Size(AgentBoxShape.Collapsed, in none, bar: true, rowH: 16, Th);
        var withAmount = AgentCornerBox.Size(AgentBoxShape.Collapsed, new AgentBoxWidths(0, 0, 40, 0), bar: false, rowH: 16, Th);

        // Assert: the dot and its padding, then the amount and its gap on top of that.
        await Assert.That(collapsed.W).IsEqualTo(MathF.Round(Th.S(12) + AgentCornerBox.DotSize(Th) + Th.S(10)));
        await Assert.That(withAmount.W).IsEqualTo(collapsed.W + 40 + Th.S(7));
        await Assert.That(withAmount.H).IsEqualTo(collapsed.H);
    }

    [Test]
    public async Task The_expanded_box_is_as_wide_as_its_longest_line_and_a_row_taller_per_line()
    {
        // Arrange
        var twoLines = new AgentBoxWidths(120, 0, 40, 50);
        var threeLines = twoLines with { Doing = 200 };

        // Act
        var two = AgentCornerBox.Size(AgentBoxShape.Expanded, in twoLines, bar: true, rowH: 16, Th);
        var three = AgentCornerBox.Size(AgentBoxShape.Expanded, in threeLines, bar: true, rowH: 16, Th);

        // Assert: the usage row (40 + bar + 50, two gaps) is longer than the title; then "doing" is the longest.
        float lead = AgentCornerBox.DotSize(Th) + Th.S(8), pad = Th.S(14) + Th.S(10);
        await Assert.That(two.W).IsEqualTo(MathF.Round(pad + lead + 40 + Th.S(AgentCornerBox.BarWidth) + 50 + 2 * Th.S(8)));
        await Assert.That(three.W).IsEqualTo(MathF.Round(pad + lead + 200));
        await Assert.That(three.H - two.H).IsEqualTo(16 + Th.S(3));
    }

    [Test]
    public async Task The_box_is_never_smaller_than_its_rounded_corner()
    {
        // Act
        var dot = AgentCornerBox.Size(AgentBoxShape.Dot, default, bar: false, rowH: 2, Th);

        // Assert
        float r = AgentCornerBox.Radius(Th);
        await Assert.That(dot.W).IsGreaterThanOrEqualTo(2 * r);
        await Assert.That(dot.H).IsGreaterThan(r);
    }

    // ---- Place ----------------------------------------------------------------------------------

    [Test]
    public async Task The_box_is_flush_with_the_panes_top_and_right_edges()
    {
        // Arrange
        var pane = new RectF(20, 40, 600, 300);

        // Act
        var box = AgentCornerBox.Place(pane, 120, 30, appear: 1, Th);

        // Assert
        await Assert.That(box).IsEqualTo(new RectF(500, 40, 120, 30));
    }

    [Test]
    public async Task The_box_leaves_room_at_the_panes_left_and_slides_out_of_the_frame_as_it_appears()
    {
        // Arrange
        var pane = new RectF(0, 100, 200, 300);

        // Act
        var capped = AgentCornerBox.Place(pane, 500, 30, appear: 1, Th);
        var appearing = AgentCornerBox.Place(pane, 100, 30, appear: 0, Th);

        // Assert
        await Assert.That(capped.W).IsEqualTo(200 - Th.S(24));
        await Assert.That(capped.Right).IsEqualTo(200f);
        await Assert.That(appearing.Y).IsLessThan(100f);
    }

    [Test]
    public async Task At_the_windows_top_right_corner_the_surface_reaches_through_the_padding()
    {
        // Arrange: 10 px of window padding around one pane.
        var frame = new PaneArea(new RectF(10, 10, 980, 780), new RectF(0, 0, 1000, 800));
        var pane = new RectF(10, 10, 980, 780);
        var box = new RectF(870, 10, 120, 30);

        // Act
        var surface = AgentCornerBox.Surface(box, pane, in frame);

        // Assert: up to the window's top and right edges; the text box itself stays over the pane.
        await Assert.That(surface.Rect).IsEqualTo(new RectF(870, 0, 130, 40));
        await Assert.That(surface.Clip).IsEqualTo(new RectF(10, 0, 990, 790));
        await Assert.That(surface.InnerEdge).IsFalse();
    }

    [Test]
    public async Task Between_split_panes_the_surface_ends_flush_with_the_pane()
    {
        // Arrange: the left pane of a vertical split touches the window's top edge, not its right edge.
        var frame = new PaneArea(new RectF(10, 10, 980, 780), new RectF(0, 0, 1000, 800));
        var left = new RectF(10, 10, 485, 780);
        var box = new RectF(375, 10, 120, 30);

        // Act
        var surface = AgentCornerBox.Surface(box, left, in frame);

        // Assert: straight against the pane's side, with no curve below it.
        await Assert.That(surface.Rect).IsEqualTo(new RectF(375, 0, 120, 40));
        await Assert.That(surface.Clip.Right).IsEqualTo(495f);
        await Assert.That(surface.InnerEdge).IsTrue();
    }

    [Test]
    public async Task A_pane_below_another_keeps_its_top_edge()
    {
        // Arrange: the bottom pane of a horizontal split touches only the window's right edge.
        var frame = new PaneArea(new RectF(10, 10, 980, 780), new RectF(0, 0, 1000, 800));
        var bottom = new RectF(10, 405, 980, 385);
        var box = new RectF(870, 405, 120, 30);

        // Act
        var surface = AgentCornerBox.Surface(box, bottom, in frame);

        // Assert
        await Assert.That(surface.Rect).IsEqualTo(new RectF(870, 405, 130, 30));
        await Assert.That(surface.Clip.Y).IsEqualTo(405f);
    }

    [Test]
    public async Task Only_a_pane_whose_right_edge_is_a_splits_is_on_an_inner_edge()
    {
        // Arrange: a vertical split in 10 px of padding.
        var area = new PaneArea(new RectF(10, 10, 980, 780), new RectF(0, 0, 1000, 800));
        var left = new RectF(10, 10, 485, 780);
        var right = new RectF(505, 10, 485, 780);

        // Act
        bool leftInner = AgentCornerBox.OnInnerEdge(left, in area);
        bool rightInner = AgentCornerBox.OnInnerEdge(right, in area);

        // Assert
        await Assert.That(leftInner).IsTrue();
        await Assert.That(rightInner).IsFalse();
    }

    [Test]
    public async Task Under_a_notification_bar_the_frame_hangs_from_the_bars_bottom_edge()
    {
        // Arrange: 10 px padding; a bar drawn in the top padding ends 6 px above the panes.
        var content = new RectF(10, 76, 980, 714);

        // Act
        var withBar = PaneArea.Around(content, (10, 10, 10, 10), barBottom: 70);
        var without = PaneArea.Around(content, (10, 10, 10, 10), barBottom: null);

        // Assert: the box reaches up to the bar, not under it.
        await Assert.That(withBar.Outer).IsEqualTo(new RectF(0, 70, 1000, 730));
        await Assert.That(without.Outer).IsEqualTo(new RectF(0, 66, 1000, 734));
    }

    [Test]
    public async Task Nothing_to_place_gives_an_empty_box()
    {
        // Act
        var box = AgentCornerBox.Place(Wide, 0, 0, appear: 1, Th);

        // Assert
        await Assert.That(box.W).IsEqualTo(0f);
    }

    // ---- See-through ----------------------------------------------------------------------------

    [Test]
    public async Task The_cells_under_the_box_are_the_top_right_ones()
    {
        // Arrange: 10 × 20 pixel cells, 40 × 10 of them.
        var pane = new RectF(0, 0, 400, 200);
        var box = new RectF(294, 0, 106, 30);

        // Act
        var cells = AgentCornerBox.CellsUnder(box, pane, 10, 20, 40, 10);

        // Assert
        await Assert.That(cells).IsEqualTo(new CellSpan(29, 40, 0, 2));
    }

    [Test]
    public async Task A_cell_the_box_only_grazes_does_not_count()
    {
        // Arrange: the box starts 3 pixels before column 30 and ends 7 pixels into row 2.
        var pane = new RectF(0, 0, 400, 200);
        var box = new RectF(297, 0, 103, 47);

        // Act
        var cells = AgentCornerBox.CellsUnder(box, pane, 10, 20, 40, 10);

        // Assert
        await Assert.That(cells).IsEqualTo(new CellSpan(30, 40, 0, 2));
    }

    [Test]
    public async Task No_box_covers_no_cells()
    {
        // Act
        var cells = AgentCornerBox.CellsUnder(default, Wide, 10, 20, 80, 20);

        // Assert
        await Assert.That(cells.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Blank_cells_under_the_box_keep_it_solid()
    {
        // Arrange: a short prompt at the left, the cursor after it.
        var t = new Terminal(40, 10, 100);
        Feed(t, "$ ");
        var cells = new CellSpan(30, 40, 0, 2);

        // Act
        bool covers = AgentCornerBox.CoversText(t, in cells);

        // Assert
        await Assert.That(covers).IsFalse();
        await Assert.That(AgentCornerBox.Opacity(covers, hovered: false)).IsEqualTo(1f);
    }

    [Test]
    public async Task A_long_line_under_the_box_makes_it_see_through_until_the_mouse_is_on_it()
    {
        // Arrange
        var t = new Terminal(40, 10, 100);
        Feed(t, "\r\n" + new string('x', 38) + "\r\n");
        var cells = new CellSpan(30, 40, 0, 2);

        // Act
        bool covers = AgentCornerBox.CoversText(t, in cells);

        // Assert
        await Assert.That(covers).IsTrue();
        await Assert.That(AgentCornerBox.Opacity(covers, hovered: false)).IsEqualTo(AgentCornerBox.SeeThroughAlpha);
        await Assert.That(AgentCornerBox.Opacity(covers, hovered: true)).IsEqualTo(1f);
    }

    [Test]
    public async Task The_cursor_under_the_box_counts_as_text()
    {
        // Arrange: nothing but the cursor, moved into the corner.
        var t = new Terminal(40, 10, 100);
        Feed(t, "\x1b[1;35H");
        var cells = new CellSpan(30, 40, 0, 2);

        // Act
        bool covers = AgentCornerBox.CoversText(t, in cells);

        // Assert
        await Assert.That(covers).IsTrue();
    }

    [Test]
    public async Task A_full_screen_program_on_the_alternate_screen_makes_it_see_through()
    {
        // Arrange: a status line across the top of the alternate screen, cursor elsewhere.
        var t = new Terminal(40, 10, 100);
        Feed(t, "\x1b[?1049h\x1b[1;1H" + new string('=', 40) + "\x1b[8;1H");
        var cells = new CellSpan(30, 40, 0, 2);

        // Act
        bool covers = AgentCornerBox.CoversText(t, in cells);

        // Assert
        await Assert.That(covers).IsTrue();
    }

    [Test]
    public async Task Text_outside_the_cells_does_not_count()
    {
        // Arrange: text in the first columns and on a lower row only.
        var t = new Terminal(40, 10, 100);
        Feed(t, "hello\r\n\r\n\r\n" + new string('y', 40) + "\r\n");
        var cells = new CellSpan(30, 40, 0, 2);

        // Act
        bool covers = AgentCornerBox.CoversText(t, in cells);

        // Assert
        await Assert.That(covers).IsFalse();
    }

    // ---- Bar colors -----------------------------------------------------------------------------

    [Test]
    [Arguments(0.46f, false, "Accent")]
    [Arguments(0.7f, false, "Warning")]
    [Arguments(0.9f, false, "Danger")]
    [Arguments(0.9f, true, "Working")]
    public async Task The_context_bar_warns_as_the_window_fills(float fill, bool progress, string expected)
    {
        // Arrange
        uint want = expected switch
        {
            "Accent" => Th.Accent,
            "Warning" => Th.Warning,
            "Danger" => Th.Danger,
            _ => AgentBadge.Color(Th, AgentState.Working),
        };

        // Act
        uint color = AgentCornerBox.BarColor(Th, AgentState.Working, progress, fill);

        // Assert
        await Assert.That(color).IsEqualTo(want);
    }

    // ---- Texts ----------------------------------------------------------------------------------

    [Test]
    public async Task The_texts_split_the_amount_and_the_context()
    {
        // Arrange
        var a = new AgentPane { Definition = AgentCatalog.ByStatusApp("claude-code"), Usage = new AgentUsage("Opus", 1732.2, 46, null, null, "s1") };
        a.Tracker.Report(new AgentReport(AgentState.Working, AgentSource.Hook, 1, null, null));
        a.Tracker.Update(new AgentObservation(true, default, AgentState.None, 0, 0, false), 1);

        // Act
        a.RefreshText();

        // Assert
        await Assert.That(a.AmountText).IsEqualTo("$1,732");
        await Assert.That(a.ContextText).IsEqualTo("46% ctx");
        await Assert.That(a.UsageText).IsEqualTo("$1,732 · 46% ctx");
        await Assert.That(a.PillText).IsEqualTo(a.PillLead + a.PillStateText);
        await Assert.That(a.PillLead).IsEqualTo("Claude · ");
    }

    [Test]
    public async Task Without_usage_the_texts_are_empty()
    {
        // Arrange
        var a = new AgentPane { Definition = AgentCatalog.ByStatusApp("claude-code") };

        // Act
        a.RefreshText();

        // Assert
        await Assert.That((a.AmountText, a.ContextText, a.UsageText, a.DoingText)).IsEqualTo(("", "", "", ""));
    }

    [Test]
    public async Task What_it_is_doing_is_the_agents_message_else_the_task_in_its_title()
    {
        // Arrange
        var a = new AgentPane { Definition = AgentCatalog.ByStatusApp("claude-code"), Title = "✳ Fix the parser" };

        // Act
        a.RefreshText();
        string fromTitle = a.DoingText;
        a.Tracker.Report(new AgentReport(AgentState.Waiting, AgentSource.Hook, 1, "Claude needs your permission to use Bash", "permission"));
        a.Tracker.Update(new AgentObservation(true, default, AgentState.None, 0, 0, false), 1);
        a.RefreshText();

        // Assert
        await Assert.That(fromTitle).IsEqualTo("Fix the parser");
        await Assert.That(a.DoingText).IsEqualTo("Claude needs your permission to use Bash");
    }

    [Test]
    [Arguments("", null)]
    [Arguments("erikterm", null)]
    [Arguments("✳ Claude", null)]
    [Arguments("✳ claude", null)]
    [Arguments("◐ Fix the parser", "Fix the parser")]
    [Arguments("Review the PR", "Review the PR")]
    public async Task The_title_task_leaves_out_the_glyph_and_the_agents_own_name(string title, string? expected)
    {
        // Act
        string? task = AgentPane.TitleTask(title, AgentCatalog.ByStatusApp("claude-code")!);

        // Assert
        await Assert.That(task).IsEqualTo(expected);
    }

    [Test]
    [Arguments(null, 10, "")]
    [Arguments("  ", 10, "")]
    [Arguments("short", 10, "short")]
    [Arguments("two\nlines", 20, "two lines")]
    [Arguments("a rather long message", 10, "a rather…")]
    public async Task Long_texts_are_cut_to_one_short_line(string? text, int max, string expected)
    {
        // Act
        string line = AgentPane.Shorten(text, max);

        // Assert
        await Assert.That(line).IsEqualTo(expected);
        await Assert.That(line.Length).IsLessThanOrEqualTo(max);
    }
}

/// <summary>agent_status_box and the two actions that change the box.</summary>
public class AgentStatusBoxConfigTests
{
    [Test]
    [Arguments("", AgentStatusBox.Collapsed)]
    [Arguments("agent_status_box = \"expanded\"", AgentStatusBox.Expanded)]
    [Arguments("agent_status_box = \"Hidden\"", AgentStatusBox.Hidden)]
    [Arguments("agent_status_box = \"collapsed\"", AgentStatusBox.Collapsed)]
    public async Task AgentStatusBoxSetting(string toml, AgentStatusBox expected)
    {
        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.AgentStatusBox).IsEqualTo(expected);
        await Assert.That(r.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task UnknownAgentStatusBoxValueIsReported()
    {
        // Act
        var r = SettingsLoader.Parse("agent_status_box = \"big\"", "cfg.toml");

        // Assert
        await Assert.That(r.Settings.AgentStatusBox).IsEqualTo(AgentStatusBox.Collapsed);
        await Assert.That(r.Diagnostics.Single()).Contains("expected \"collapsed\", \"expanded\" or \"hidden\"");
    }

    [Test]
    public async Task AgentStatusBoxIsOnTheSettingsPage()
    {
        // Act
        var info = SettingsCatalog.All.Single(s => s.Key == "agent_status_box");

        // Assert
        await Assert.That(info.Kind).IsEqualTo(SettingKind.Choice);
        await Assert.That(info.Default).IsEqualTo("collapsed");
        await Assert.That(info.Choices).IsEquivalentTo(new[] { "collapsed", "expanded", "hidden" });
    }

    [Test]
    [Arguments("ToggleAgentStatus")]
    [Arguments("ToggleAgentStatusShown")]
    public async Task The_box_actions_are_actions_without_a_default_key(string name)
    {
        // Act
        bool ok = ActionSpec.TryParse(name, out var action, out _);
        bool bound = DefaultKeys.Table.Concat(DefaultKeys.MacTable).Any(k => k.Action.StartsWith(name, StringComparison.Ordinal));

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That(action.Name).IsEqualTo(name);
        await Assert.That(bound).IsFalse();
    }
}
