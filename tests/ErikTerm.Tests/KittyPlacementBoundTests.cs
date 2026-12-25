using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// The work a kitty placement costs follows the screen, whatever its row count is and whatever happened in between:
/// a placement exactly as tall as everything kept, a background colour that changes between placements, a scrollback
/// cleared before each. The tests count the lines really scrolled and the scrollback rows really written, and compare
/// the result with feeding every line.
/// </summary>
public class KittyPlacementBoundTests
{
    private const string Image = "\e_Ga=t,i=1,f=24,s=1,v=1,q=2;AAAA\e\\";

    private static void Feed(Terminal t, string s) => t.Feed(Encoding.UTF8.GetBytes(s));

    private static string Place(int rows) => $"\r\e_Ga=p,i=1,c=1,r={rows},q=2\e\\";

    /// <summary>The same placement with the cursor left alone, then the line feeds one by one: the reference.</summary>
    private static string PlaceLineByLine(int rows) =>
        $"\r\e_Ga=p,i=1,c=1,r={rows},C=1,q=2\e\\" + string.Concat(Enumerable.Repeat("\eD", rows - 1)) + "\e[2G";

    [Test]
    [Arguments("")]              // nothing in between
    [Arguments("\e[41m|\e[42m")] // another background colour for every placement
    [Arguments("\e[3J")]         // the scrollback cleared before every placement
    [Arguments("\e[3J\e[41m|\e[3J\e[42m")]
    public async Task A_placement_scrolls_a_screen_at_most_whatever_its_height_and_whatever_came_before(string between)
    {
        // Arrange
        var term = new Terminal(80, 24, scrollbackLines: 1000);
        Feed(term, Image + "some output\r\n");
        string[] prefix = between.Split('|');
        int[] heights = [term.LineFeedsThatShow + 1, term.LineFeedsThatShow, 1000, 500, 32768, 2 * term.Rows + 1];
        const int placements = 120;
        long before = term.LinesScrolled;

        // Act
        for (int i = 0; i < placements; i++) Feed(term, prefix[i % prefix.Length] + Place(heights[i % heights.Length]));
        long scrolled = term.LinesScrolled - before;

        // Assert: a screen per placement (and the line the cursor wraps to), never the rows it asked for.
        await Assert.That(scrolled).IsLessThanOrEqualTo(placements * (term.Rows + 1L));
        await Assert.That(term.BlankRowsWritten).IsEqualTo(0);
    }

    [Test]
    public async Task Blank_rows_of_a_tall_placement_are_written_when_they_are_read_and_only_those()
    {
        // Arrange
        var term = new Terminal(80, 24, scrollbackLines: 5000);
        Feed(term, Image + "\e[44m" + Place(4000));

        // Act: the user scrolls up one screen and the window draws it.
        term.ScrollView(24);
        for (int y = 0; y < term.Rows; y++) _ = term.GetVisibleRow(y);
        long written = term.BlankRowsWritten;
        Row row = term.GetVisibleRow(0);

        // Assert
        await Assert.That(written).IsEqualTo(24);
        await Assert.That(row.Cells.Length).IsEqualTo(80);
        await Assert.That(row.CellAt(79).Bg).IsEqualTo(TermColor.Indexed(4));
        await Assert.That(ReferenceEquals(row, term.GetVisibleRow(0))).IsTrue(); // the row stays the same object once read
    }

    [Test]
    [Arguments(23)]
    [Arguments(24)]
    [Arguments(25)]
    [Arguments(26)]
    [Arguments(48)]
    [Arguments(49)]
    [Arguments(600)]
    [Arguments(1047)]
    [Arguments(1048)]
    [Arguments(1049)]
    [Arguments(4000)]
    public async Task Colours_and_clears_between_placements_leave_the_terminal_as_feeding_every_line_does(int rows)
    {
        // Arrange
        Terminal fast = new(40, 24, scrollbackLines: 1000), reference = new(40, 24, scrollbackLines: 1000);
        string start = Image + "one\r\ntwo\r\n";
        Feed(fast, start);
        Feed(reference, start);

        // Act
        foreach (string between in (string[])["\e[41m", "", "three\r\n\e[42m", "\e[3J", "\e[49m\e[3Jfour\r\n", "\e[2;20r\e[5;1H", "\e[r\e[45m"])
        {
            Feed(fast, between + Place(rows));
            Feed(reference, between + PlaceLineByLine(rows));
        }

        // Assert
        await Assert.That(Snapshot(fast)).IsEqualTo(Snapshot(reference));
    }

    [Test]
    public async Task Compaction_ends_after_a_tall_placement_and_lets_go_of_the_rows_under_its_blank_rows()
    {
        // Arrange: a full scrollback of text, then a placement that pushes it all out.
        var term = new Terminal(80, 24, scrollbackLines: 2000);
        Feed(term, Image + string.Concat(Enumerable.Range(0, 2100).Select(i => $"line {i}\r\n")));
        Feed(term, Place(32768));

        // Act
        int steps = 0;
        while (term.CompactScrollback(256) && steps < 10_000) steps++;

        // Assert
        await Assert.That(term.NeedsCompaction).IsFalse();
        await Assert.That(term.BlankRowsWritten).IsEqualTo(0);
        await Assert.That(term.ScrollbackCount).IsEqualTo(2000);
        await Assert.That(term.GetLine(term.FirstLine)!.CellAt(0).Rune).IsLessThanOrEqualTo(' ');
    }

    [Test]
    public async Task Pushing_blank_rows_as_a_block_leaves_the_scrollback_as_pushing_each_does()
    {
        // Arrange / Act
        string? mismatch = null;
        for (int seed = 0; seed < 400 && mismatch is null; seed++) mismatch = RunRing(seed);

        // Assert
        await Assert.That(mismatch).IsNull();
    }

    private static string? RunRing(int seed)
    {
        var random = new Random(seed);
        int capacity = random.Next(5) == 0 ? 0 : 1 + random.Next(40);
        Scrollback block = new(capacity), each = new(capacity);
        var log = new StringBuilder($"seed {seed}, capacity {capacity}:");
        for (int step = 0; step < 60; step++)
        {
            log.Append(' ').Append(RingStep(random, block, each));
            string a = Rows(block), b = Rows(each);
            if (a != b) return $"{log}\n--- as a block\n{a}\n--- each\n{b}";
        }
        return null;
    }

    private static string RingStep(Random random, Scrollback block, Scrollback each)
    {
        switch (random.Next(10))
        {
            case 0 or 1 or 2:
                int count = random.Next(3) == 0 ? 1 + random.Next(4) : 1 + random.Next(100);
                uint bg = (uint)random.Next(3);
                int columns = 4 + random.Next(2);
                block.PushBlankRows(count, bg, columns);
                for (int i = 0; i < count; i++)
                {
                    var blank = new Row(columns);
                    blank.Clear(bg);
                    each.Push(blank);
                }
                return $"blank:{count}/{bg}/{columns}";
            case 3 or 4 or 5:
                int n = 1 + random.Next(6);
                for (int i = 0; i < n; i++)
                {
                    int rune = 'a' + random.Next(26);
                    block.Push(TextRow(rune));
                    each.Push(TextRow(rune));
                }
                return $"text:{n}";
            case 6:
                if (block.Count == 0) return "read:-";
                int index = random.Next(block.Count);
                _ = block[index];
                _ = each[index];
                return $"read:{index}";
            case 7:
                block.PopNewest();
                each.PopNewest();
                return "pop";
            case 8:
                if (random.Next(2) == 0) { block.ClearKeepingPinnedRows(); each.ClearKeepingPinnedRows(); return "clear-keeping"; }
                int capacity = 1 + random.Next(40);
                block.SetCapacity(capacity);
                each.SetCapacity(capacity);
                return $"capacity:{capacity}";
            default:
                for (int i = 0; i < 200 && block.NextToCompact(out _) is not null; i++) { }
                for (int i = 0; i < 200 && each.NextToCompact(out _) is not null; i++) { }
                return "compact";
        }
    }

    private static Row TextRow(int rune)
    {
        var row = new Row(5);
        row.Cells[0] = new Cell { Rune = rune };
        return row;
    }

    private static string Rows(Scrollback s)
    {
        var sb = new StringBuilder($"dropped {s.Dropped} count {s.Count}\n");
        for (int i = 0; i < s.Count; i++)
        {
            Row row = s[i];
            sb.Append(row.Width).Append('|');
            for (int col = 0; col < row.Width; col++)
            {
                var cell = row.CellAt(col);
                sb.Append(cell.Rune <= ' ' ? '.' : (char)cell.Rune).Append(cell.Bg == 0 ? "" : $"<{cell.Bg:x}>");
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Everything a user or a program can tell apart: line numbers, the cursor, every kept row's cells, the placements still in view.</summary>
    private static string Snapshot(Terminal t)
    {
        var sb = new StringBuilder();
        sb.Append($"first {t.FirstLine} top {t.ScreenTopLine} kept {t.ScrollbackCount} cursor {t.CursorX},{t.CursorY} view {t.ViewOffset}\n");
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
        foreach (var p in t.Images.Placements(false).Where(p => p.Line + Math.Max(1, p.Rows) > t.FirstLine).OrderBy(p => p.Line).ThenBy(p => p.Rows))
            sb.Append($"placement line {p.Line} rows {p.Rows}\n");
        return sb.ToString();
    }
}
