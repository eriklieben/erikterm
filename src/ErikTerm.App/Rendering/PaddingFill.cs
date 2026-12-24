using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.Rendering;

/// <summary>
/// window_padding_color = "extend": the room around a pane's cells takes the color of the program in it. A program
/// that paints its own background (Neovim, btop, lazygit) otherwise sits in a frame of the terminal's background: the
/// window padding, and the pixels left over at the right and bottom where no whole cell fits.
/// <para>
/// Each row carries the background of its first cell out to the left and of its last cell out to the right, and the
/// first and last row carry theirs up and down, column by column, so a status line reaches the edge in its own color
/// (ghostty's window-padding-color = extend). Only a row that is painted at both ends counts: a full-screen program
/// paints every cell, while a line of shell output with a colored word, or a prompt, ends in the terminal's own
/// background and leaves the padding alone.
/// </para>
/// </summary>
internal static class PaddingFill
{
    /// <summary>
    /// How far a pane's fill reaches: its own rectangle, and on each side where it lies against the edge of the panes'
    /// area (<paramref name="content"/>) on to the window's edge, through the window padding. Not upward when bars sit
    /// above the panes (the tab bar), nor downward when something is drawn below them or under this pane.
    /// </summary>
    public static RectF Reach(RectF pane, RectI target, RectI content, RectI window, Padding padding, bool stripBelowPane)
    {
        float left = target.X <= content.X ? window.X : pane.X;
        float right = target.Right >= content.Right ? window.Right : pane.Right;
        bool nothingAbove = content.Y - window.Y <= padding.Top, nothingBelow = window.Bottom - content.Bottom <= padding.Bottom;
        float top = target.Y <= content.Y && nothingAbove ? window.Y : pane.Y;
        float bottom = target.Bottom >= content.Bottom && nothingBelow && !stripBelowPane ? window.Bottom : pane.Bottom;
        return new RectF(left, top, right - left, bottom - top);
    }

    /// <summary>The cells of a pane on screen: where the grid starts, and the size of a cell.</summary>
    public readonly record struct Grid(float X, float Y, int CellWidth, int CellHeight);

    /// <summary>
    /// Adds to <paramref name="fills"/> the rectangles between the cells <paramref name="t"/> shows now (its view,
    /// scrolled back or not) and <paramref name="reach"/>, each with the color it gets. Runs of rows or columns with
    /// the same color become one rectangle.
    /// </summary>
    public static void Fills(Terminal t, Palette pal, Grid grid, RectF reach, List<(RectF Rect, uint Color)> fills)
    {
        int rows = t.Rows, cols = t.Columns;
        if (rows <= 0 || cols <= 0) return;
        long top = t.ViewTopLine;
        float right = grid.X + cols * grid.CellWidth, bottom = grid.Y + rows * grid.CellHeight;
        var area = new Area(grid, reach, right, bottom);
        Sides(t, pal, top, in area, fills);
        if (Painted(t.GetLine(top), pal, cols) is { } first) Across(first, pal, cols, in area, reach.Y, grid.Y, fills);
        if (Painted(t.GetLine(top + rows - 1), pal, cols) is { } last) Across(last, pal, cols, in area, bottom, reach.Bottom, fills);
    }

    /// <summary>The grid, how far the fill reaches, and where the cells end.</summary>
    private readonly record struct Area(Grid Cells, RectF Outer, float Right, float Bottom);

    /// <summary>The row when it is painted at both ends (neither its first nor its last cell has the default background); else null.</summary>
    private static Row? Painted(Row? row, Palette pal, int cols)
    {
        if (row is null) return null;
        uint none = pal.Background;
        return PaneRenderer.BackgroundOf(row.CellAt(0), pal) != none && PaneRenderer.BackgroundOf(row.CellAt(cols - 1), pal) != none ? row : null;
    }

    /// <summary>The strips left and right of the cells: every painted row's first and last color, merged over rows that agree.</summary>
    private static void Sides(Terminal t, Palette pal, long top, in Area area, List<(RectF Rect, uint Color)> fills)
    {
        int rows = t.Rows, cols = t.Columns, ch = area.Cells.CellHeight;
        float leftWidth = area.Cells.X - area.Outer.X, rightWidth = area.Outer.Right - area.Right;
        var left = new Run(); var right = new Run();
        for (int y = 0; y <= rows; y++)
        {
            var row = y < rows ? Painted(t.GetLine(top + y), pal, cols) : null;
            uint? l = row is null ? null : PaneRenderer.BackgroundOf(row.CellAt(0), pal);
            uint? r = row is null ? null : PaneRenderer.BackgroundOf(row.CellAt(cols - 1), pal);
            if (left.Ends(l, y, out int from, out uint color)) Add(fills, new RectF(area.Outer.X, area.Cells.Y + from * ch, leftWidth, (y - from) * ch), color);
            if (right.Ends(r, y, out from, out color)) Add(fills, new RectF(area.Right, area.Cells.Y + from * ch, rightWidth, (y - from) * ch), color);
        }
    }

    /// <summary>
    /// The strip above or below the cells (from <paramref name="y0"/> to <paramref name="y1"/>): each column of
    /// <paramref name="row"/> carries its color there, and its two end cells carry theirs on into the corners.
    /// </summary>
    private static void Across(Row row, Palette pal, int cols, in Area area, float y0, float y1, List<(RectF Rect, uint Color)> fills)
    {
        int cw = area.Cells.CellWidth;
        uint none = pal.Background;
        var run = new Run();
        uint previous = none;
        for (int x = 0; x <= cols; x++)
        {
            uint? color = null;
            if (x < cols)
            {
                var cell = row.CellAt(x);
                uint bg = (cell.Flags & CellAttributes.WideTrail) != 0 ? previous : PaneRenderer.BackgroundOf(in cell, pal); // the second half of a wide character
                previous = bg;
                color = bg == none ? null : bg;
            }
            if (!run.Ends(color, x, out int from, out uint ended)) continue;
            // The run at either end goes on to where the fill reaches: the corner beside the row.
            float x0 = from == 0 ? area.Outer.X : area.Cells.X + from * cw;
            float x1 = x == cols ? area.Outer.Right : area.Cells.X + x * cw;
            Add(fills, new RectF(x0, y0, x1 - x0, y1 - y0), ended);
        }
    }

    /// <summary>A run of rows or columns with one color, while walking along an edge.</summary>
    private struct Run
    {
        private uint? _color;
        private int _from;

        /// <summary>
        /// Position <paramref name="at"/> has <paramref name="next"/> (null: nothing to fill). True when that ends a
        /// run: it went from <paramref name="from"/> up to <paramref name="at"/> in <paramref name="color"/>.
        /// </summary>
        public bool Ends(uint? next, int at, out int from, out uint color)
        {
            (from, color) = (_from, _color ?? 0);
            if (next == _color) return false;
            bool ended = _color is not null;
            (_color, _from) = (next, at);
            return ended;
        }
    }

    private static void Add(List<(RectF Rect, uint Color)> fills, RectF rect, uint color)
    {
        if (rect.W > 0 && rect.H > 0) fills.Add((rect, color));
    }
}
