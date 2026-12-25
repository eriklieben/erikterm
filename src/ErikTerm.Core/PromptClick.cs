namespace ErikTerm.Core;

/// <summary>
/// A click in the command being typed at a prompt: the arrow keys that take the shell's cursor to the cell clicked, as
/// kitty, Ghostty and VS Code's terminal do. The terminal knows where typing starts from the prompt's input mark
/// (OSC 133;B) and counts the characters between the cursor and the click along the command's rows; the shell does the
/// moving. Only at a prompt on the live screen, with a program that doesn't take the mouse itself.
/// </summary>
public static class PromptClick
{
    /// <summary>A command line wraps over this many rows at most; past it a click is left alone.</summary>
    private const int MaxRows = 16;

    /// <summary>
    /// The most keys one click types; a click further from the cursor is left alone. Where the command line is comes
    /// from marks that any output can print, so one click must not be worth much to whatever reads the keys. 512 covers
    /// a command line of six rows at 80 columns and four at 120, and the longest ones people edit by hand (a curl call
    /// with its headers, a docker run) are a few hundred characters; past that a click in the line does nothing and the
    /// shell's own keys still move through it.
    /// </summary>
    public const int MaxKeys = 512;

    /// <summary>
    /// The keys to send for a click on screen cell (<paramref name="col"/>, <paramref name="row"/>): "" when the cursor
    /// is there already, null when the click isn't in the command being typed or is more than <see cref="MaxKeys"/>
    /// characters from the cursor (it is then an ordinary click).
    /// </summary>
    public static string? Keys(Terminal t, int col, int row)
    {
        if (t.ViewOffset != 0 || t.MouseTracking != MouseTracking.None || t.PromptRows is not var (first, _)) return null;
        // Where typing starts: the row with the input mark, looking up from the cursor's row.
        int start = t.CursorY;
        while (start >= first && (t.GetScreenRow(start).Marks & SemanticMarks.Input) == 0) start--;
        if (start < first) return null;
        // The command's rows: that row and the ones it wraps onto.
        int end = start;
        while (end + 1 < t.Rows && t.GetScreenRow(end).Wrapped && end - start < MaxRows) end++;
        if (row < start || row > end || t.CursorY > end) return null;

        int startCol = Math.Max(0, t.GetScreenRow(start).CommandColumn);
        int length = Offset(t, start, startCol, RowContent.ContentLength(t.GetScreenRow(end)), end);
        int target = Math.Min(Offset(t, start, startCol, col, row), length); // past the text: its end
        int moves = target - Offset(t, start, startCol, t.CursorX, t.CursorY);
        if (moves == 0) return "";
        if (Math.Abs(moves) > MaxKeys) return null;
        string key = (t.CursorKeysApplication, moves < 0) switch
        {
            (true, true) => "\eOD",
            (true, false) => "\eOC",
            (false, true) => "\e[D",
            _ => "\e[C",
        };
        return string.Concat(Enumerable.Repeat(key, Math.Abs(moves)));
    }

    /// <summary>
    /// Whether nothing is typed yet at the prompt on screen: the row with the input mark is empty from where typing
    /// starts, and the cursor is there. False too when there is no such prompt (a command runs, no marks).
    /// </summary>
    public static bool NothingTyped(Terminal t)
    {
        if (t.ViewOffset != 0 || t.PromptRows is not var (first, _)) return false;
        int start = t.CursorY;
        while (start >= first && (t.GetScreenRow(start).Marks & SemanticMarks.Input) == 0) start--;
        if (start < first || start != t.CursorY) return false;
        var row = t.GetScreenRow(start);
        int from = Math.Max(0, row.CommandColumn);
        return t.CursorX == from && RowContent.ContentWidth(row) <= from;
    }

    /// <summary>Characters from where typing starts up to (not including) the cell: a wide character counts once.</summary>
    private static int Offset(Terminal t, int start, int startCol, int col, int row)
    {
        int n = 0;
        for (int y = start; y <= row; y++)
        {
            var line = t.GetScreenRow(y);
            var cells = line.Cells;
            int from = y == start ? startCol : 0, to = y == row ? Math.Min(col, cells.Length) : cells.Length;
            // The blank left at the end of a row when a wide character didn't fit isn't a character.
            if (to == cells.Length && line.Wrapped && y + 1 < t.Rows && RowContent.IsWidePadding(line, t.GetScreenRow(y + 1))) to--;
            for (int x = from; x < to; x++)
                if ((cells[x].Flags & CellAttributes.WideTrail) == 0) n++;
        }
        return n;
    }
}
