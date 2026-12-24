using System.Text;

namespace ErikTerm.Core;

/// <summary>
/// What a terminal looks like and which modes its program set, as plain data: the upgrade restart hands it to the new
/// erikterm process (App/Upgrade/), which rebuilds the pane from it (<see cref="Terminal.CaptureSnapshot"/>,
/// <see cref="Terminal.RestoreSnapshot"/>). The grid travels as text: each row is its characters with SGR for colors and
/// attributes and OSC 8 for hyperlinks, which the new terminal's own parser prints again, so the format doesn't depend
/// on how rows are stored. Everything else (cursor, pen, modes, margins, saved cursors, kitty keyboard flags, title,
/// directory, user variables, agent status) is set directly.
/// <para>Not carried over: images, the title stack, colors a program changed (OSC 4/10/11/12), the running command's
/// OSC 133 state (row marks are kept), and synchronized output in progress.</para>
/// </summary>
public sealed class TerminalSnapshot
{
    public int Columns { get; set; }
    public int Rows { get; set; }
    /// <summary>The main screen's scrollback (oldest first), then its <see cref="Rows"/> screen rows: each an encoded row.</summary>
    public List<string> Lines { get; set; } = [];
    /// <summary>Indices into <see cref="Lines"/> of rows that wrap onto the next one (soft-wrapped).</summary>
    public List<int>? Wrapped { get; set; }
    /// <summary>Shell integration marks on rows of <see cref="Lines"/> (OSC 133): prompts, commands, exit codes.</summary>
    public List<SnapshotRowMarks>? Marks { get; set; }
    /// <summary>The alternate screen's rows while it is active; null otherwise.</summary>
    public List<string>? AltLines { get; set; }
    public List<int>? AltWrapped { get; set; }

    public int CursorX { get; set; }
    public int CursorY { get; set; }
    public bool PendingWrap { get; set; }
    public SnapshotPen Pen { get; set; } = new();
    /// <summary>DECSC / 1049's saved cursor of the main and the alternate screen (null: none saved).</summary>
    public SnapshotSavedCursor? SavedMain { get; set; }
    public SnapshotSavedCursor? SavedAlt { get; set; }

    public int ScrollTop { get; set; }
    public int ScrollBottom { get; set; }
    /// <summary>Tab stops, when they aren't the default every 8 columns.</summary>
    public List<int>? TabStops { get; set; }
    /// <summary>DEC private modes that differ from a new terminal's, with their state (DECSET true, DECRST false).</summary>
    public Dictionary<int, bool> DecModes { get; set; } = [];
    public bool InsertMode { get; set; }
    public bool NewLineMode { get; set; }
    public bool KeypadApplication { get; set; }
    public bool G0Graphics { get; set; }
    public bool G1Graphics { get; set; }
    public bool UseG1 { get; set; }
    /// <summary>DECSCUSR shape (0 block, 1 underline, 2 bar) when a program set one; null: the default.</summary>
    public int? CursorShape { get; set; }
    public bool? CursorBlink { get; set; }
    /// <summary>The kitty keyboard protocol's flag stacks (bottom first, without the base entry).</summary>
    public List<int>? KeyboardMain { get; set; }
    public List<int>? KeyboardAlt { get; set; }

    public string? Title { get; set; }
    public string? WorkingDirectoryUri { get; set; }
    /// <summary>That report carried the shell's key (<see cref="Terminal.WorkingDirectoryFromShell"/>); the key itself is never in a snapshot.</summary>
    public bool WorkingDirectoryFromShell { get; set; }
    public Dictionary<string, string>? UserVars { get; set; }
    /// <summary>OSC 7501 program status records (coding agents' state).</summary>
    public List<ProgramStatusRecord>? ProgramStatus { get; set; }
}

/// <summary>The SGR pen: colors (TermColor packing) and attributes.</summary>
public sealed class SnapshotPen
{
    public uint Fg { get; set; }
    public uint Bg { get; set; }
    public uint UnderlineColor { get; set; }
    public int Attributes { get; set; }
}

/// <summary>A saved cursor (DECSC / DECSET 1048 / 1049).</summary>
public sealed class SnapshotSavedCursor
{
    public int X { get; set; }
    public int Y { get; set; }
    public SnapshotPen Pen { get; set; } = new();
    public bool OriginMode { get; set; }
    public bool PendingWrap { get; set; }
    public bool G0Graphics { get; set; }
    public bool G1Graphics { get; set; }
    public bool UseG1 { get; set; }
}

/// <summary>A row's OSC 133 marks (Row.Marks, CommandColumn, ExitCode, CommandLine) and its prompt bar's split.</summary>
public sealed class SnapshotRowMarks
{
    public int Row { get; set; }
    public int Marks { get; set; }
    public int Column { get; set; } = -1;
    public int? ExitCode { get; set; }
    public string? CommandLine { get; set; }
    /// <summary>A prompt bar's split (Row.Split): where its filler and its right-hand part start.</summary>
    public int? Fill { get; set; }
    public int? Right { get; set; }
}

/// <summary>
/// Encodes rows as text a terminal of the same width prints back into the same cells: characters, SGR whenever the
/// style changes, OSC 8 around hyperlinks, and CUF over erased cells (so they stay erased, not printed spaces). A row
/// that wraps is encoded to its last column, so printing it leaves the cursor waiting to wrap.
/// </summary>
internal static class SnapshotRows
{
    private readonly record struct Style(uint Fg, uint Bg, CellAttributes Attr, uint UnderlineColor);

    public static string Encode(Row row, int columns, bool wraps, Func<int, Hyperlink?> link)
    {
        var sb = new StringBuilder();
        // A printed space counts (a prompt's "$ "), and so does a cell that only has a background.
        int width = wraps ? columns : Math.Min(columns, Math.Max(RowContent.ContentLength(row), RowContent.ContentWidth(row)));
        var style = default(Style);
        int linkId = 0, skipped = 0;
        for (int x = 0; x < width; x++)
        {
            var c = row.CellAt(x);
            if ((c.Flags & CellAttributes.WideTrail) != 0) continue;
            if (IsErased(c) && !(wraps && x == width - 1))
            {
                skipped++;
                continue;
            }
            FlushSkipped(sb, ref skipped);
            SetLink(sb, ref linkId, row.LinkIdAt(x), link);
            var s = StyleOf(row, x, in c);
            if (s != style) { AppendSgr(sb, s); style = s; }
            AppendCellText(sb, row, x, in c);
        }
        if (linkId != 0) sb.Append("\e]8;;\e\\");
        if (style != default) sb.Append("\e[0m");
        return sb.ToString();
    }

    /// <summary>Moves over the erased cells skipped so far with one CUF, if there are any.</summary>
    private static void FlushSkipped(StringBuilder sb, ref int skipped)
    {
        if (skipped == 0) return;
        sb.Append("\e[").Append(skipped).Append('C');
        skipped = 0;
    }

    /// <summary>The SGR style of the cell at <paramref name="x"/>: its colors, attributes and underline color.</summary>
    private static Style StyleOf(Row row, int x, in Cell c)
    {
        var attr = c.Flags & CellAttributes.SgrMask;
        uint underline = (attr & CellAttributes.Underline) != 0 ? row.UnderlineColorAt(x) : 0;
        return new Style(c.Fg, c.Bg, attr, underline);
    }

    /// <summary>A cell nothing was printed in, with nothing to show: skipped with CUF.</summary>
    private static bool IsErased(in Cell c) => c.Rune == 0 && c.Bg == TermColor.Default && (c.Flags & ~CellAttributes.WideTrail) == 0;

    private static void SetLink(StringBuilder sb, ref int current, int id, Func<int, Hyperlink?> link)
    {
        if (id == current) return;
        var h = id == 0 ? null : link(id);
        if (h is null)
        {
            if (current != 0) sb.Append("\e]8;;\e\\");
            current = 0;
            return;
        }
        sb.Append("\e]8;");
        if (h.Key is { } key) sb.Append("id=").Append(key);
        sb.Append(';').Append(h.Uri).Append("\e\\");
        current = id;
    }

    private static void AppendSgr(StringBuilder sb, Style s)
    {
        sb.Append("\e[");
        SgrText.AppendParams(sb, s.Fg, s.Bg, s.Attr, s.UnderlineColor, colon: false);
        sb.Append('m');
    }

    /// <summary>A cell's text: its cluster or code point; controls (never printable) and empty cells as spaces.</summary>
    private static void AppendCellText(StringBuilder sb, Row row, int x, in Cell c)
    {
        if ((c.Flags & CellAttributes.Cluster) != 0 && row.TryGetCluster(x, out var cluster))
        {
            foreach (char ch in cluster) sb.Append(ch < 0x20 || ch is >= '\x7f' and < '\xa0' ? ' ' : ch);
        }
        else if (c.Rune is 0 or < 0x20 or (>= 0x7F and < 0xA0)) sb.Append(' ');
        else if (c.Rune < 0x10000) sb.Append((char)c.Rune);
        else sb.Append(char.ConvertFromUtf32(c.Rune));
    }

    /// <summary>The bytes that print <paramref name="lines"/> from the cursor on: CR LF after each row that doesn't wrap, none after the last.</summary>
    public static byte[] Replay(List<string> lines, List<int>? wrapped)
    {
        var wraps = wrapped is null ? [] : new HashSet<int>(wrapped);
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            sb.Append(Clean(lines[i]));
            if (i < lines.Count - 1 && !wraps.Contains(i)) sb.Append("\e[0m\r\n");
        }
        sb.Append("\e[0m");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>
    /// What a row may hold: printable text, SGR, CUF and OSC 8. Anything else (a handoff file is ours, but it is read
    /// from disk) is dropped, so replaying a row can't move the cursor elsewhere, switch modes or send replies.
    /// </summary>
    internal static string Clean(string line)
    {
        if (line.AsSpan().IndexOfAnyInRange('\0', '\x1f') < 0) return line;
        var sb = new StringBuilder(line.Length);
        int i = 0;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == '\e')
            {
                int end = SequenceEnd(line, i);
                if (end > i) sb.Append(line, i, end - i);
                i = Math.Max(end, i + 1);
                continue;
            }
            if (c >= ' ') sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>The end (exclusive) of an allowed sequence at <paramref name="i"/>, or <paramref name="i"/> when it isn't one.</summary>
    private static int SequenceEnd(string s, int i)
    {
        if (i + 1 >= s.Length) return i;
        if (s[i + 1] == '[') return CsiEnd(s, i);
        if (s[i + 1] == ']' && s.AsSpan(i).StartsWith("\e]8;")) return HyperlinkEnd(s, i);
        return i;
    }

    /// <summary>The end of an SGR or CUF sequence at <paramref name="i"/>, or <paramref name="i"/> for any other CSI.</summary>
    private static int CsiEnd(string s, int i)
    {
        int j = i + 2;
        while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] is ';' or ':')) j++;
        return j < s.Length && s[j] is 'm' or 'C' ? j + 1 : i;
    }

    /// <summary>The end of the OSC 8 at <paramref name="i"/>, or <paramref name="i"/> when it is unterminated or holds a control.</summary>
    private static int HyperlinkEnd(string s, int i)
    {
        int st = s.IndexOf("\e\\", i + 2, StringComparison.Ordinal);
        if (st < 0) return i;
        for (int k = i + 4; k < st; k++) if (s[k] < ' ') return i;
        return st + 2;
    }
}
