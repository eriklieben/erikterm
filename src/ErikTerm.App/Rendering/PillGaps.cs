using ErikTerm.Core;

namespace ErikTerm.App.Rendering;

/// <summary>
/// Room between the pills of a prompt or status line of several rows. A pill is a run of cells with a background between
/// the half circles U+E0B6 and U+E0B4, and rows have no space between them, so one right above another touches it. All
/// pills of both rows are then drawn a little less tall, as much at the top as at the bottom: they stay equally tall and
/// around their text. A row that touches no other keeps its full height. The quads are cached per row (<see cref="RowCache"/>): a row is built again when what it loses changes.
/// </summary>
internal static class PillGaps
{
    private const int Left = 0xE0B6, Right = 0xE0B4;

    /// <summary>The cells <see cref="Start"/> to <see cref="End"/>, both half circles included; <see cref="Less"/>: drawn less tall.</summary>
    internal record struct Pill(int Start, int End, bool Less);

    /// <summary>What a pill loses at the top and at the bottom: two pixels of a row of 38, and so four between them.</summary>
    public static int Cut(int cellHeight) => Math.Max(1, (int)MathF.Round(cellHeight * 0.055f));

    /// <summary>Whether a glyph fills the pill's height, and is cut with it: separators, half circles and (part) blocks.</summary>
    public static bool FillsPill(int codepoint) => codepoint is >= 0xE0B0 and <= 0xE0BF or >= 0x2588 and <= 0x258F;

    /// <summary>Finds a row's pills; how many go in <paramref name="pills"/>.</summary>
    public static int Find(Row row, int columns, Palette palette, ref Pill[] pills)
    {
        var cells = row.Cells;
        int n = Math.Min(cells.Length, columns), count = 0, start = -1;
        for (int x = 0; x < n; x++)
        {
            ref readonly var c = ref cells[x];
            bool bare = (c.Flags & CellAttributes.WideTrail) == 0 && PaneRenderer.BackgroundOf(in c, palette) == palette.Background;
            if (!bare) continue;
            if (c.Rune == Right && start >= 0 && x > start + 1)
            {
                if (count == pills.Length) Array.Resize(ref pills, Math.Max(8, count * 2));
                pills[count++] = new Pill(start, x, false);
            }
            start = c.Rune == Left ? x : -1;
        }
        return count;
    }

    /// <summary>Makes a row's <paramref name="pills"/> less tall when one touches a pill of the row above or below; whether that changed.</summary>
    public static bool Touch(Span<Pill> pills, ReadOnlySpan<Pill> above, ReadOnlySpan<Pill> below)
    {
        bool less = Touches(pills, above) || Touches(pills, below), changed = false;
        foreach (ref var pill in pills)
        {
            changed |= pill.Less != less;
            pill.Less = less;
        }
        return changed;
    }

    /// <summary>What the glyph <paramref name="codepoint"/> loses at the top and at the bottom; <paramref name="pills"/> moves on to the pill of <paramref name="col"/>.</summary>
    public static int CutOf(ref ReadOnlySpan<Pill> pills, int col, int codepoint, int cellHeight)
    {
        while (pills.Length > 0 && pills[0].End < col) pills = pills[1..];
        return pills.Length > 0 && pills[0].Start <= col && pills[0].Less && FillsPill(codepoint) ? Cut(cellHeight) : 0;
    }

    private static bool Touches(ReadOnlySpan<Pill> pills, ReadOnlySpan<Pill> others)
    {
        foreach (ref readonly var pill in pills)
            foreach (ref readonly var other in others)
                if (other.Start <= pill.End && other.End >= pill.Start) return true;
        return false;
    }
}
