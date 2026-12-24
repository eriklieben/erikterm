using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// A kitty placement whose row count is far more than the screen and the scrollback hold. The cursor moves to the
/// placement's last row, which used to be one line feed per row: a few bytes of output asking for tens of thousands of
/// rows kept the terminal busy for milliseconds, again and again. These tests bound that work by counting the lines
/// really scrolled, and check that the shortcut leaves the terminal exactly as feeding every line does.
/// </summary>
public class KittyTallPlacementTests
{
    private const string Image = "\e_Ga=t,i=1,f=24,s=1,v=1,q=2;AAAA\e\\";

    private static void Feed(Terminal t, string s) => t.Feed(Encoding.UTF8.GetBytes(s));

    /// <summary>A placement of <paramref name="rows"/> rows at the start of the cursor's line; the cursor goes past it.</summary>
    private static string Place(int rows) => $"\r\e_Ga=p,i=1,c=1,r={rows},q=2\e\\";

    /// <summary>The same placement with the cursor left alone, then the line feeds one by one: the reference.</summary>
    private static string PlaceLineByLine(int rows) =>
        $"\r\e_Ga=p,i=1,c=1,r={rows},C=1,q=2\e\\" + string.Concat(Enumerable.Repeat("\eD", rows - 1)) + "\e[2G";

    [Test]
    public async Task Repeating_a_placement_taller_than_the_scrollback_scrolls_a_bounded_number_of_lines()
    {
        // Arrange
        var term = new Terminal(80, 24, scrollbackLines: 1000);
        Feed(term, Image + "some output\r\n");
        const int placements = 200;
        long before = term.LinesScrolled;

        // Act
        for (int i = 0; i < placements; i++) Feed(term, Place(32768));
        long scrolled = term.LinesScrolled - before;

        // Assert: the first one flushes the scrollback once, each further one counts a screen of lines.
        await Assert.That(scrolled).IsLessThanOrEqualTo(term.LineFeedsThatShow + placements * term.Rows);
        await Assert.That(term.ScreenTopLine).IsGreaterThan(placements * 32000L);
    }

    [Test]
    public async Task Output_between_tall_placements_costs_what_was_printed_not_a_scrollback_each_time()
    {
        // Arrange: a line of text and a line feed before every placement, so the scrollback is never left untouched.
        var term = new Terminal(80, 24, scrollbackLines: 5000);
        Feed(term, Image);
        Feed(term, Place(32768));
        const int placements = 100;
        long before = term.LinesScrolled;

        // Act
        for (int i = 0; i < placements; i++) Feed(term, $"line {i}\r\n" + Place(32768));
        long scrolled = term.LinesScrolled - before;

        // Assert: per placement the one line that was printed and a screen, never the 5000 lines of the scrollback.
        await Assert.That(scrolled).IsLessThanOrEqualTo(placements * (term.Rows + 1));
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task On_a_screen_without_scrollback_a_tall_placement_scrolls_two_screens_at_most(bool alternateScreen)
    {
        // Arrange: the alternate screen, or a region that doesn't start at the top: neither keeps what scrolls off.
        var term = new Terminal(40, 10, scrollbackLines: 1000);
        Feed(term, Image + (alternateScreen ? "\e[?1049h" : "\e[3;8r"));
        long before = term.LinesScrolled, top = term.ScreenTopLine;

        // Act
        Feed(term, Place(32768));

        // Assert
        await Assert.That(term.LinesScrolled - before).IsLessThanOrEqualTo(2 * term.Rows);
        await Assert.That(term.ScreenTopLine).IsEqualTo(top);
    }

    [Test]
    [Arguments(2)]
    [Arguments(24)]
    [Arguments(500)]
    [Arguments(1048)]   // the last row count that is fed line by line on 24 rows with 1000 lines of scrollback
    [Arguments(1049)]
    [Arguments(1050)]
    [Arguments(5000)]
    [Arguments(32768)]
    public async Task The_cursor_ends_on_the_last_row_of_the_placement_however_tall_it_is(int rows)
    {
        // Arrange
        var term = new Terminal(80, 24, scrollbackLines: 1000);
        Feed(term, Image + "one\r\ntwo\r\n");
        long placedAt = term.ScreenTopLine + term.CursorY;

        // Act
        Feed(term, Place(rows));
        long cursorLine = term.ScreenTopLine + term.CursorY;

        // Assert: every row counts in the line numbers, whether it was fed or not.
        await Assert.That(cursorLine).IsEqualTo(placedAt + rows - 1);
        await Assert.That(term.CursorX).IsEqualTo(1);
    }

    [Test]
    public async Task Tall_placements_leave_the_terminal_as_feeding_every_line_does()
    {
        // Arrange / Act: the same random output into two terminals, one placing with the cursor moving, the other
        // placing with the cursor left alone and then feeding the lines itself.
        string? mismatch = null;
        for (int seed = 0; seed < 300 && mismatch is null; seed++) mismatch = Run(seed, steps: 40);

        // Assert
        await Assert.That(mismatch).IsNull();
    }

    private static string? Run(int seed, int steps)
    {
        var random = new Random(seed);
        int cols = 6 + random.Next(10), rows = 3 + random.Next(5), capacity = random.Next(4) == 0 ? 0 : 5 + random.Next(30);
        Terminal fast = new(cols, rows, capacity), reference = new(cols, rows, capacity);
        var log = new StringBuilder($"seed {seed}, {cols}x{rows}, scrollback {capacity}:");
        Feed(fast, Image);
        Feed(reference, Image);
        for (int step = 0; step < steps; step++)
        {
            log.Append(' ').Append(Step(random, fast, reference));
            string a = Snapshot(fast), b = Snapshot(reference);
            if (a != b) return $"{log}\n--- with the placement moving the cursor\n{a}\n--- line by line\n{b}";
        }
        return null;
    }

    private static string Step(Random random, Terminal fast, Terminal reference)
    {
        void Both(string output) { Feed(fast, output); Feed(reference, output); }
        int limit = fast.LineFeedsThatShow;
        switch (random.Next(14))
        {
            case 0 or 1 or 2 or 3:
                int tall = random.Next(8) switch { 0 => limit, 1 => limit + 1, 2 => limit + 2, 3 => 2 * limit + 7, 4 => 32768, 5 => 1 + random.Next(limit), _ => limit + 2 + random.Next(200) };
                Feed(fast, Place(tall));
                Feed(reference, PlaceLineByLine(tall));
                return $"place:{tall}";
            case 4 or 5: Both(string.Concat(Enumerable.Range(0, 1 + random.Next(4)).Select(i => $"t{random.Next(100)}\r\n"))); return "text";
            case 6: Both("\n"); return "lf";
            case 7: string sgr = random.Next(3) == 0 ? "\e[49m" : $"\e[4{1 + random.Next(7)}m"; Both(sgr); return "bg";
            case 8: string region = random.Next(2) == 0 ? "\e[r" : $"\e[{1 + random.Next(2)};{fast.Rows - random.Next(2)}r"; Both(region); return "region";
            case 9: Both(fast.IsAlternateScreen ? "\e[?1049l" : "\e[?1049h"); return "alt";
            case 10: string erase = random.Next(2) == 0 ? "\e[3J" : "\e[2J"; Both(erase); return "erase";
            case 11: Both($"\e[{1 + random.Next(fast.Rows)};1H"); return "move";
            case 12:
                int view = random.Next(-6, 7);
                fast.ScrollView(view);
                reference.ScrollView(view);
                return $"view:{view}";
            default:
                if (random.Next(2) == 0)
                {
                    int columns = 6 + random.Next(10), lines = 3 + random.Next(5);
                    fast.Resize(columns, lines);
                    reference.Resize(columns, lines);
                    return $"resize:{columns}x{lines}";
                }
                fast.CompactScrollback(1000);
                reference.CompactScrollback(1000);
                return "compact";
        }
    }

    /// <summary>Everything a user or a program can tell apart: line numbers, the cursor, every kept row's cells, the placements still in view.</summary>
    private static string Snapshot(Terminal t)
    {
        var sb = new StringBuilder();
        sb.Append($"first {t.FirstLine} top {t.ScreenTopLine} kept {t.ScrollbackCount} cursor {t.CursorX},{t.CursorY} view {t.ViewOffset} alt {t.IsAlternateScreen}\n");
        for (long line = t.FirstLine; line < t.ScreenTopLine + t.Rows; line++)
        {
            var row = t.GetLine(line);
            sb.Append(line).Append(row is { Wrapped: true } ? "+|" : " |");
            for (int col = 0; row is not null && col < t.Columns; col++)
            {
                var cell = row.CellAt(col);
                sb.Append(cell.Rune <= ' ' ? '.' : (char)cell.Rune).Append(cell.Bg == 0 ? "" : $"<{cell.Bg:x}>");
            }
            sb.Append('\n');
        }
        foreach (bool alt in (ReadOnlySpan<bool>)[false, true])
            foreach (var p in t.Images.Placements(alt).Where(p => p.Line + Math.Max(1, p.Rows) > t.FirstLine).OrderBy(p => p.Line).ThenBy(p => p.Rows))
                sb.Append($"placement alt {alt} line {p.Line} rows {p.Rows}\n");
        return sb.ToString();
    }
}
