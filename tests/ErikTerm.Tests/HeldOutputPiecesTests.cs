using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// Output held for a synchronized update is released a read's worth at a time when the caller asks for pieces (the
/// pane's reader does, giving up its lock between them): megabytes of held output never reach the parser in one call.
/// An update that ended as it should still shows whole when it is small or quick to apply. And REP, the sequence
/// that made held bytes so slow, writes its run a row at a time with the same result as before.
/// </summary>
public class HeldOutputPiecesTests
{
    private const string Begin = "\e[?2026h", End = "\e[?2026l";
    private const int Piece = Terminal.SynchronizedOutputPiece;

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    /// <summary>
    /// Records how much the gate hands to the parser per call and what, and switches the mode as the last begin or
    /// end sequence in those bytes would. Each call takes <see cref="MsPerCall"/> on the clock the gate is given.
    /// </summary>
    private sealed class RecordingTarget : ISynchronizedOutputTarget
    {
        public bool SynchronizedOutput { get; set; }
        public readonly List<int> Calls = [];
        public readonly MemoryStream Parsed = new();
        public long Clock;
        public int MsPerCall;
        public int FailOnCall = -1;

        public void Parse(ReadOnlySpan<byte> data)
        {
            Calls.Add(data.Length);
            Clock += MsPerCall;
            if (Calls.Count - 1 == FailOnCall) throw new InvalidOperationException("a bug the output reached");
            Parsed.Write(data);
            int on = data.LastIndexOf("\e[?2026h"u8), off = data.LastIndexOf("\e[?2026l"u8);
            if (on != off) SynchronizedOutput = on > off;
        }
    }

    private static (SynchronizedOutputGate Gate, RecordingTarget Target) NewGate(int msPerCall = 0)
    {
        var target = new RecordingTarget { MsPerCall = msPerCall };
        return (new SynchronizedOutputGate(target, () => target.Clock), target);
    }

    /// <summary><paramref name="length"/> bytes that are different all along, so an order mixed up shows.</summary>
    private static byte[] Text(int length, int salt = 0)
    {
        var text = new byte[length];
        for (int i = 0; i < length; i++) text[i] = (byte)('a' + (i * 7 + i / 251 + salt) % 26);
        return text;
    }

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    // ---- An update that was given up on ---------------------------------------------------------------------------

    [Test]
    public async Task HeldOutputOverTheLimitIsReleasedAPieceAtATime()
    {
        // Arrange: an update that never ends, in reads of 64 KiB, up to the limit.
        var (gate, target) = NewGate();
        byte[] begin = B(Begin), body = Text(Terminal.SynchronizedOutputMaxHeld);
        gate.Feed(begin, 0, inPieces: true);
        bool more = false;

        // Act
        for (int at = 0; at < body.Length; at += Piece) more = gate.Feed(body.AsSpan(at, Piece), 0, inPieces: true);
        int callsInTheLastFeed = target.Calls.Count - 1;
        bool holdsMeanwhile = gate.Holds;
        int releases = 0;
        while (more) { more = gate.ReleasePiece(); releases++; }

        // Assert: the read that reached the limit parsed one piece; the rest came one piece per call, in order.
        await Assert.That(callsInTheLastFeed).IsEqualTo(1);
        await Assert.That(holdsMeanwhile).IsTrue();
        await Assert.That(target.Calls.Max()).IsLessThanOrEqualTo(Piece);
        await Assert.That(releases).IsEqualTo(Terminal.SynchronizedOutputMaxHeld / Piece - 1);
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(begin, body))).IsTrue();
        await Assert.That(gate.Holds).IsFalse();
        await Assert.That(target.SynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task HeldOutputThatWaitedTooLongIsReleasedAPiecePerPoll()
    {
        // Arrange: 300 KiB held, no end.
        var (gate, target) = NewGate();
        byte[] body = Text(300 * 1024);
        gate.Feed(B(Begin), 0, inPieces: true);
        gate.Feed(body, 0, inPieces: true);

        // Act: the window polls.
        bool early = gate.ReleaseExpired(Terminal.SynchronizedOutputTimeoutMs - 1);
        int polls = 0;
        var perPoll = new List<int>();
        while (gate.Holds && polls < 100)
        {
            int before = target.Calls.Count;
            gate.ReleaseExpired(Terminal.SynchronizedOutputTimeoutMs + polls++);
            perPoll.Add(target.Calls.Count - before);
        }

        // Assert
        await Assert.That(early).IsFalse();
        await Assert.That(polls).IsEqualTo(5); // four pieces of 64 KiB and the 44 KiB left
        await Assert.That(perPoll.Distinct()).IsEquivalentTo([1]);
        await Assert.That(target.Calls.Max()).IsLessThanOrEqualTo(Piece);
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(B(Begin), body))).IsTrue();
    }

    [Test]
    public async Task OutputThatArrivesDuringAReleaseWaitsItsTurn()
    {
        // Arrange: a release under way (the update waited too long), with pieces left.
        var (gate, target) = NewGate();
        byte[] body = Text(200 * 1024), next = Text(1000, salt: 5);
        gate.Feed(B(Begin), 0, inPieces: true);
        gate.Feed(body, 0, inPieces: true);
        gate.ReleaseExpired(Terminal.SynchronizedOutputTimeoutMs);

        // Act: the program's next read comes in.
        bool more = gate.Feed(next, Terminal.SynchronizedOutputTimeoutMs + 1, inPieces: true);
        while (more) more = gate.ReleasePiece();

        // Assert
        await Assert.That(target.Calls.Max()).IsLessThanOrEqualTo(Piece);
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(B(Begin), body, next))).IsTrue();
        await Assert.That(gate.Holds).IsFalse();
    }

    [Test]
    public async Task APieceThatFailsIsNotTriedAgain()
    {
        // Arrange: the second piece of a release throws.
        var (gate, target) = NewGate();
        byte[] body = Text(3 * Piece);
        gate.Feed(B(Begin), 0, inPieces: true);
        gate.Feed(body, 0, inPieces: true);
        target.FailOnCall = 2; // the begin, the first piece, then this one

        // Act
        gate.ReleaseExpired(Terminal.SynchronizedOutputTimeoutMs);
        bool threw = false;
        try { gate.ReleasePiece(); }
        catch (InvalidOperationException) { threw = true; }
        bool more = gate.ReleasePiece();

        // Assert: the third piece follows; the failed one is dropped, not repeated.
        await Assert.That(threw).IsTrue();
        await Assert.That(more).IsFalse();
        await Assert.That(target.Calls).IsEquivalentTo([Begin.Length, Piece, Piece, Piece], CollectionOrdering.Matching);
        await Assert.That(gate.Holds).IsFalse();
    }

    // ---- An update that ended as it should ------------------------------------------------------------------------

    [Test]
    public async Task AnUpdateThatFitsAPieceIsAppliedInOneGo()
    {
        // Arrange: a frame of 40 KiB that arrives in two reads.
        var (gate, target) = NewGate(msPerCall: 1000);
        byte[] frame = Text(40_000);
        gate.Feed(Join(B("before" + Begin), frame.AsSpan(0, 30_000).ToArray()), 0, inPieces: true);
        int callsWhileHeld = target.Calls.Count;

        // Act
        bool more = gate.Feed(Join(frame.AsSpan(30_000).ToArray(), B(End + "after")), 10, inPieces: true);

        // Assert: held, then all of it within the read that brought the end.
        await Assert.That(callsWhileHeld).IsEqualTo(1);
        await Assert.That(more).IsFalse();
        await Assert.That(gate.Holds).IsFalse();
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(B("before" + Begin), frame, B(End + "after")))).IsTrue();
    }

    [Test]
    public async Task ALargeUpdateThatIsQuickToApplyIsAppliedWithinTheReadThatEndsIt()
    {
        // Arrange: a megabyte of frame; parsing takes no time on this clock.
        var (gate, target) = NewGate(msPerCall: 0);
        byte[] frame = Text(1 << 20);
        gate.Feed(B(Begin), 0, inPieces: true);
        for (int at = 0; at < frame.Length; at += Piece) gate.Feed(frame.AsSpan(at, Piece), 1, inPieces: true);
        int callsWhileHeld = target.Calls.Count;

        // Act
        bool more = gate.Feed(B(End + "after"), 20, inPieces: true);

        // Assert: nothing is left for later, so the window never sees it half applied.
        await Assert.That(callsWhileHeld).IsEqualTo(1);
        await Assert.That(more).IsFalse();
        await Assert.That(gate.Holds).IsFalse();
        await Assert.That(target.Calls.Max()).IsLessThanOrEqualTo(Piece);
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(B(Begin), frame, B(End + "after")))).IsTrue();
    }

    [Test]
    public async Task ALargeUpdateThatIsSlowToApplyGoesOnInPiecesAfterItsTime()
    {
        // Arrange: a megabyte of frame; every piece takes 3 ms to parse.
        var (gate, target) = NewGate(msPerCall: 3);
        byte[] frame = Text(1 << 20);
        gate.Feed(B(Begin), 0, inPieces: true);
        for (int at = 0; at < frame.Length; at += Piece) gate.Feed(frame.AsSpan(at, Piece), 1, inPieces: true);
        int before = target.Calls.Count;

        // Act
        bool more = gate.Feed(B(End + "after"), 20, inPieces: true);
        int inTheRead = target.Calls.Count - before;
        int later = 0;
        while (more) { more = gate.ReleasePiece(); later++; }

        // Assert: three pieces reach the 8 ms; the other fourteen and what followed the end come one per call.
        await Assert.That(inTheRead).IsEqualTo(3);
        await Assert.That(later).IsEqualTo(14);
        await Assert.That(target.Calls.Max()).IsLessThanOrEqualTo(Piece);
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(B(Begin), frame, B(End + "after")))).IsTrue();
        await Assert.That(target.SynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task WithoutPiecesEverythingDueIsParsedInTheCall()
    {
        // Arrange: a release under way with pieces left.
        var (gate, target) = NewGate();
        byte[] body = Text(300 * 1024);
        gate.Feed(B(Begin), 0, inPieces: true);
        gate.Feed(body, 0, inPieces: true);
        gate.ReleaseExpired(Terminal.SynchronizedOutputTimeoutMs);

        // Act: a caller that doesn't ask for pieces.
        gate.Feed(B("next"), Terminal.SynchronizedOutputTimeoutMs + 1);

        // Assert
        await Assert.That(gate.Holds).IsFalse();
        await Assert.That(target.Parsed.ToArray().AsSpan().SequenceEqual(Join(B(Begin), body, B("next")))).IsTrue();
    }

    [Test]
    public async Task FeedingInPiecesShowsTheSameAsFeedingAtOnce()
    {
        // Arrange: text, updates that end and one that doesn't, 700 KiB in all; the same bytes into two terminals.
        var output = new MemoryStream();
        var random = new Random(7);
        for (int i = 0; output.Length < 700 * 1024; i++)
        {
            output.Write(B($"line {i} \e[3{i % 8}m"));
            if (i % 50 == 0) output.Write(B(Begin));
            if (i % 50 == 20 && i < 3000) output.Write(B(End));
            output.Write(Text(random.Next(200), i));
            output.Write(B("\r\n"));
        }
        byte[] all = output.ToArray();
        Terminal atOnce = new(60, 20, scrollbackLines: 300), inPieces = new(60, 20, scrollbackLines: 300);

        // Act
        long now = 0;
        for (int at = 0; at < all.Length; at += Piece)
        {
            var read = all.AsSpan(at, Math.Min(Piece, all.Length - at));
            atOnce.Feed(read, now);
            bool more = inPieces.FeedInPieces(read, now);
            while (more) more = inPieces.ReleaseHeldOutput();
            now += 5;
        }
        atOnce.Feed(B(End), now);
        for (bool more = inPieces.FeedInPieces(B(End), now); more;) more = inPieces.ReleaseHeldOutput();

        // Assert
        await Assert.That(inPieces.HoldsSynchronizedOutput).IsFalse();
        await Assert.That(Dump(inPieces)).IsEqualTo(Dump(atOnce));
    }

    // ---- REP ------------------------------------------------------------------------------------------------------

    [Test]
    public async Task RepeatLeavesTheTerminalAsPrintingTheCharacterThatOftenDoes()
    {
        // Arrange / Act
        string? mismatch = null;
        for (int seed = 0; seed < 3000 && mismatch is null; seed++) mismatch = RepeatRun(seed);

        // Assert
        await Assert.That(mismatch).IsNull();
    }

    private static string? RepeatRun(int seed)
    {
        var random = new Random(seed);
        int cols = 2 + random.Next(11), rows = 1 + random.Next(5); // two columns at least: a wide character needs them to get a cell
        Terminal repeated = new(cols, rows, scrollbackLines: 40), printed = new(cols, rows, scrollbackLines: 40);
        var setup = new StringBuilder();
        for (int i = random.Next(8); i > 0; i--) setup.Append(RepeatSetup(random, cols, rows));
        string[] characters = ["x", "~", "q", "é", "─", "中", "👍", "🇳", "e\u0301", "👨\u200d", "\u2764"];
        string character = characters[random.Next(characters.Length)];
        int count = random.Next(4) == 0 ? cols * rows + random.Next(20) : 1 + random.Next(3 * cols);
        string tail = random.Next(2) == 0 ? "Z" : "";

        // The reference prints what REP is clamped to: a screenful; a row without auto-wrap (more lands on one cell)
        // and for a regional indicator (each joins the one before it into a flag, so they go one by one).
        bool autoWrapOff = setup.ToString().LastIndexOf("\e[?7l", StringComparison.Ordinal) > setup.ToString().LastIndexOf("\e[?7h", StringComparison.Ordinal);
        int effective = Math.Min(count, autoWrapOff || character == "🇳" ? cols : cols * rows);
        repeated.Feed(B(setup + character + $"\e[{count}b" + tail));
        printed.Feed(B(setup + character + string.Concat(Enumerable.Repeat(LastCharacter(character), effective)) + tail));

        string a = Dump(repeated), b = Dump(printed);
        return a == b ? null : $"seed {seed}, {cols}x{rows}: {Escape(setup + character)} CSI {count} b {tail}\n--- REP\n{a}\n--- printed\n{b}";
    }

    /// <summary>What REP repeats: the last character that got a cell (a combining mark joins the one before it).</summary>
    private static string LastCharacter(string text) => text switch { "e\u0301" => "e", "👨\u200d" => "👨", _ => text };

    private static string RepeatSetup(Random random, int cols, int rows) => random.Next(12) switch
    {
        0 => "\e[4h",                                         // insert mode
        1 => "\e[?7l",                                        // no auto-wrap
        2 => "\e[?7h\e[4l",
        3 => $"\e[4{random.Next(8)}m\e[3{random.Next(8)}m",
        4 => "\e[4:3m\e[58:5:3m",                             // underline with a colour
        5 => "\e]8;;http://example.com/\e\\",                 // a hyperlink
        6 => "\e]8;;\e\\\e[m",
        7 => $"\e[{1 + random.Next(rows)};{1 + random.Next(cols)}H",
        8 => string.Concat(Enumerable.Repeat("中", random.Next(cols))), // wide characters to land on
        9 => random.Next(2) == 0 ? "\e(0" : "\e(B",           // the line-drawing set
        10 => new string('a', random.Next(cols * 2)),
        _ => $"\e[{1 + random.Next(rows)};{1 + random.Next(rows)}r",
    };

    private static string Escape(string s) => s.Replace("\e", "ESC");

    /// <summary>Every kept row's cells with their colours, attributes, clusters, links and underline colours, and the cursor.</summary>
    private static string Dump(Terminal t)
    {
        var sb = new StringBuilder($"first {t.FirstLine} top {t.ScreenTopLine} cursor {t.CursorX},{t.CursorY}\n");
        for (long line = t.FirstLine; line < t.EndLine; line++)
        {
            Row row = t.GetLine(line)!;
            sb.Append(line).Append(row.Wrapped ? "+|" : " |");
            for (int col = 0; col < row.Width; col++)
            {
                Cell cell = row.CellAt(col);
                string text = row.TryGetCluster(col, out var cluster) ? cluster.ToString() : cell.Rune <= ' ' ? "." : char.ConvertFromUtf32(cell.Rune);
                sb.Append(text);
                if (cell.Fg != 0 || cell.Bg != 0 || cell.Flags != 0) sb.Append($"<{cell.Fg:x},{cell.Bg:x},{(int)cell.Flags:x}>");
                if (row.LinkIdAt(col) != 0) sb.Append('L');
                if ((cell.Flags & CellAttributes.Underline) != 0 && row.UnderlineColorAt(col) != 0) sb.Append('U'); // only read for underlined cells
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
