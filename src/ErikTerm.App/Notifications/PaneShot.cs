using ErikTerm.App.Rendering;
using ErikTerm.Core;

namespace ErikTerm.App.Notifications;

/// <summary>A run of cells with their own background (not the pane's default).</summary>
internal readonly record struct ShotFill(int Row, int Col, int Length, uint Rgb);

/// <summary>One printed character: where, which, in what color.</summary>
internal readonly record struct ShotGlyph(int Row, int Col, int Rune, uint Rgb, bool Bold);

/// <summary>
/// A pane's screen copied for drawing small (the Notifications panel's detail map): its size in cells, the colors
/// as the palette resolves them (inverse and dim applied), background runs and the printed characters. Taken under
/// the terminal's lock once a second, drawn every frame without touching the terminal (Ui/PaneShotPainter.cs).
/// </summary>
internal sealed class PaneShot
{
    public int Cols, Rows;
    public uint Background, Foreground;
    public readonly List<ShotFill> Fills = [];
    public readonly List<ShotGlyph> Glyphs = [];
    /// <summary>Rows from the top through the last one with anything on it (a prompt at the top of an empty screen: 1).</summary>
    public int UsedRows;

    /// <summary>The terminal's screen as it is shown now (scrolled back too). Call under the terminal's lock.</summary>
    public static PaneShot Take(Terminal term)
    {
        var pal = term.Palette;
        var shot = new PaneShot { Cols = term.Columns, Rows = term.Rows, Background = pal.Background, Foreground = pal.Foreground };
        for (int y = 0; y < term.Rows; y++) shot.AddRow(y, term.GetVisibleRow(y).Cells, pal);
        return shot;
    }

    private void AddRow(int y, Cell[] cells, Palette pal)
    {
        int n = Math.Min(cells.Length, Cols), start = -1;
        uint run = 0;
        for (int x = 0; x < n; x++)
        {
            var (fg, bg) = ColorsOf(in cells[x], pal);
            if (start >= 0 && bg != run) { AddFill(y, start, x, run); start = -1; }
            if (start < 0 && bg != Background) (start, run) = (x, bg);
            int rune = cells[x].Rune;
            if ((cells[x].Flags & CellAttributes.WideTrail) != 0 || rune <= ' ') continue;
            Glyphs.Add(new ShotGlyph(y, x, rune, fg, (cells[x].Flags & CellAttributes.Bold) != 0));
            UsedRows = y + 1;
        }
        if (start >= 0) AddFill(y, start, n, run);
    }

    private void AddFill(int y, int from, int to, uint rgb)
    {
        Fills.Add(new ShotFill(y, from, to - from, rgb));
        UsedRows = Math.Max(UsedRows, y + 1);
    }

    /// <summary>A cell's text and background colors as drawn (without minimum_contrast and inactive-pane dimming).</summary>
    public static (uint Fg, uint Bg) ColorsOf(in Cell c, Palette pal)
    {
        uint fg = pal.ResolveForeground(c.Fg, (c.Flags & CellAttributes.Bold) != 0);
        uint bg = pal.ResolveBackground(c.Bg);
        if ((c.Flags & CellAttributes.Inverse) != 0) (fg, bg) = (bg, fg);
        if ((c.Flags & CellAttributes.Dim) != 0) fg = Colors.Mix(fg, bg, 0.5f);
        return (fg, bg);
    }
}
