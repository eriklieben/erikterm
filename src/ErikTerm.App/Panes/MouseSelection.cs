using ErikTerm.App.Native;

namespace ErikTerm.App.Panes;

/// <summary>
/// What a left press does to the selection, from the click count and the keys held: a double-click selects words, a
/// triple-click lines, Alt+drag a block (the same columns on every line, like vim's Ctrl-v), and Shift+click moves the
/// end of the selection there is to the click instead of starting a new one.
/// </summary>
internal static class MouseSelection
{
    /// <summary>The mode of a selection that starts with this press.</summary>
    public static SelectionMode ModeFor(int clicks, bool alt) => clicks switch
    {
        >= 3 => SelectionMode.Line,
        2 => SelectionMode.Word,
        _ => alt ? SelectionMode.Block : SelectionMode.Cell,
    };

    /// <summary>Whether this press extends <paramref name="current"/>: Shift+click on a pane that has a mouse selection.</summary>
    public static bool Extends(Selection? current, int clicks, bool shift) => shift && clicks == 1 && current is { Vim: false };

    /// <summary>
    /// Moves the selection's end to the press at <paramref name="line"/> (<paramref name="col"/>: the cell,
    /// <paramref name="boundary"/>: the nearest edge between cells) and lets a drag go on from there. The other end
    /// and the mode stay: a word selection grows by words, a block stays a block.
    /// </summary>
    public static void Extend(Selection selection, long line, int col, int boundary)
    {
        selection.HeadLine = line;
        selection.HeadCol = selection.Mode == SelectionMode.Cell ? boundary : col;
        selection.Dragging = true;
    }

    /// <summary>
    /// A block that never left the cell it started in: an Alt+click without a drag. A block's columns are inclusive, so
    /// it would select (and copy) that one cell, where a plain click selects nothing.
    /// </summary>
    public static bool IsBlockClick(Selection selection) =>
        selection is { Mode: SelectionMode.Block, Vim: false } && selection.AnchorLine == selection.HeadLine && selection.AnchorCol == selection.HeadCol;

    /// <summary>The keys a debug script holds for its mouse steps (<c>mods:shift</c>, <c>mods:alt</c>, <c>mods:shift+alt</c>; anything else: none).</summary>
    public static ushort ScriptMods(string arg)
    {
        ushort mods = 0;
        foreach (string part in arg.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("shift", StringComparison.OrdinalIgnoreCase)) mods |= Sdl.KMOD_SHIFT;
            else if (part.Equals("alt", StringComparison.OrdinalIgnoreCase)) mods |= Sdl.KMOD_LALT;
        }
        return mods;
    }
}
