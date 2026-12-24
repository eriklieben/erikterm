using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

public class SynchronizedOutputTests
{
    private const string Begin = "\e[?2026h", End = "\e[?2026l";
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    private static Terminal New() => new(40, 5);

    [Test]
    public async Task AnUpdateIsNotVisibleUntilItEnds()
    {
        // Arrange
        var term = New();
        term.Feed(B("before"), 0);

        // Act
        term.Feed(B(Begin + "\rduring"), 10);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("before");
        await Assert.That(term.HoldsSynchronizedOutput).IsTrue();
    }

    [Test]
    public async Task EndingTheUpdateShowsItWhole()
    {
        // Arrange
        var term = New();
        term.Feed(B(Begin + "one"), 0);

        // Act
        term.Feed(B("two" + End), 10);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("onetwo");
        await Assert.That(term.HoldsSynchronizedOutput).IsFalse();
        await Assert.That(term.SynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task TheEndSequenceMaySplitAcrossReads()
    {
        // Arrange
        var term = New();
        term.Feed(B(Begin + "text\e[?20"), 0);

        // Act
        term.Feed(B("26l"), 10);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("text");
        await Assert.That(term.HoldsSynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task TheBeginSequenceMaySplitAcrossReads()
    {
        // Arrange
        var term = New();
        term.Feed(B("\e[?20"), 0);

        // Act
        term.Feed(B("26h"), 10);
        term.Feed(B("held"), 20);

        // Assert
        await Assert.That(term.GetScreenText()).DoesNotContain("held");
    }

    [Test]
    public async Task OutputAfterTheEndIsNotHeld()
    {
        // Arrange
        var term = New();

        // Act
        term.Feed(B(Begin + "a" + End + "b"), 0);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("ab");
        await Assert.That(term.HoldsSynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task TwoUpdatesInOneReadBothApply()
    {
        // Arrange
        var term = New();

        // Act
        term.Feed(B(Begin + "a" + End + Begin + "b" + End), 0);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("ab");
        await Assert.That(term.HoldsSynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task ASecondUpdateAfterOneInTheSameReadIsHeld()
    {
        // Arrange
        var term = New();

        // Act
        term.Feed(B(Begin + "a" + End + Begin + "b"), 0);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("a");
        await Assert.That(term.GetScreenText()).DoesNotContain("b");
    }

    [Test]
    public async Task AnUpdateThatNeverEndsIsReleasedAfterTheTimeout()
    {
        // Arrange
        var term = New();
        term.Feed(B(Begin + "stuck"), 1000);

        // Act
        bool early = term.ReleaseExpiredSynchronizedOutput(1000 + Terminal.SynchronizedOutputTimeoutMs - 1);
        bool due = term.ReleaseExpiredSynchronizedOutput(1000 + Terminal.SynchronizedOutputTimeoutMs);

        // Assert
        await Assert.That(early).IsFalse();
        await Assert.That(due).IsTrue();
        await Assert.That(term.GetScreenText()).Contains("stuck");
        await Assert.That(term.SynchronizedOutput).IsFalse();
    }

    [Test]
    public async Task NewOutputAlsoReleasesAnExpiredUpdate()
    {
        // Arrange
        var term = New();
        term.Feed(B(Begin + "old"), 1000);

        // Act
        term.Feed(B("new"), 1000 + Terminal.SynchronizedOutputTimeoutMs);

        // Assert
        await Assert.That(term.GetScreenText()).Contains("oldnew");
    }

    [Test]
    public async Task TooMuchHeldOutputIsReleased()
    {
        // Arrange
        var term = New();
        term.Feed(B(Begin), 0);
        var flood = new byte[Terminal.SynchronizedOutputMaxHeld];
        flood.AsSpan().Fill((byte)'x');

        // Act
        term.Feed(flood, 1);

        // Assert
        await Assert.That(term.HoldsSynchronizedOutput).IsFalse();
        await Assert.That(term.GetScreenText()).Contains("x");
    }

    [Test]
    public async Task HeldOutputDoesNotMarkTheTerminalDirty()
    {
        // Arrange
        var term = New();
        term.Feed(B(Begin), 0);
        term.Dirty = false;

        // Act
        term.Feed(B("held"), 1);

        // Assert
        await Assert.That(term.Dirty).IsFalse();
    }

    // ---- The cost of a release ----------------------------------------------------------------------

    /// <summary>
    /// Counts what the gate hands to the parser, and switches the mode as the last begin or end sequence in those bytes
    /// would: enough of a terminal to see how often and how much the gate parses.
    /// </summary>
    private sealed class CountingTarget : ISynchronizedOutputTarget
    {
        public bool SynchronizedOutput { get; set; }
        public int Calls;
        public long Bytes;

        public void Parse(ReadOnlySpan<byte> data)
        {
            Calls++;
            Bytes += data.Length;
            int on = data.LastIndexOf("\e[?2026h"u8), off = data.LastIndexOf("\e[?2026l"u8);
            if (on != off) SynchronizedOutput = on > off;
        }
    }

    /// <summary><paramref name="length"/> bytes of begin sequences, one after the other.</summary>
    private static byte[] Begins(int length)
    {
        byte[] begin = B(Begin), all = new byte[length];
        for (int i = 0; i < all.Length; i++) all[i] = begin[i % begin.Length];
        return all;
    }

    [Test]
    public async Task ReleasingTooMuchHeldOutputParsesItInOneGo()
    {
        // Arrange: begin sequences that never end, in reads of 64 KiB; the 129th brings the held bytes to the limit.
        var target = new CountingTarget();
        var gate = new SynchronizedOutputGate(target);
        byte[] read = Begins(64 * 1024);
        int reads = Terminal.SynchronizedOutputMaxHeld / read.Length + 1;

        // Act
        for (int i = 0; i < reads; i++) gate.Feed(read, 0);

        // Assert: two calls, the first begin and then everything held at once. Not one call per begin sequence in the
        // held bytes, each with the megabytes after it held again.
        await Assert.That(target.Calls).IsEqualTo(2);
        await Assert.That(target.Bytes).IsEqualTo((long)reads * read.Length);
        await Assert.That(gate.Holds).IsFalse();
    }

    [Test]
    public async Task AStreamOfUpdatesThatNeverEndIsParsedOncePerByte()
    {
        // Arrange
        var target = new CountingTarget();
        var gate = new SynchronizedOutputGate(target);
        byte[] read = Begins(4096);
        const int limits = 3;
        int reads = limits * Terminal.SynchronizedOutputMaxHeld / read.Length;

        // Act: three times the limit, in small reads.
        for (int i = 0; i < reads; i++) gate.Feed(read, 0);

        // Assert: every byte parsed at most once, in a handful of calls (the first read, then one per release).
        await Assert.That(target.Bytes).IsLessThanOrEqualTo((long)reads * read.Length);
        await Assert.That(target.Bytes).IsGreaterThanOrEqualTo((long)(limits - 1) * Terminal.SynchronizedOutputMaxHeld);
        await Assert.That(target.Calls).IsLessThanOrEqualTo(limits + 2);
    }

    [Test]
    public async Task AfterAReleaseABeginAmongTheHeldBytesHoldsWhatComesNext()
    {
        // Arrange: an update that begins a second time and never ends.
        var term = New();
        term.Feed(B(Begin + "one" + Begin + "two"), 0);

        // Act: the timeout releases it, then the program sends more.
        term.ReleaseExpiredSynchronizedOutput(Terminal.SynchronizedOutputTimeoutMs);
        term.Feed(B("three"), Terminal.SynchronizedOutputTimeoutMs + 1);

        // Assert: what was held shows; the second begin still stands, so the rest waits for its end.
        await Assert.That(term.GetScreenText()).Contains("onetwo");
        await Assert.That(term.GetScreenText()).DoesNotContain("three");
        await Assert.That(term.HoldsSynchronizedOutput).IsTrue();
    }

    [Test]
    public async Task AnEndSplitBetweenHeldBytesAndTheNextReadIsFoundWithEveryCut()
    {
        // Arrange / Act: the end sequence cut after each of its bytes; "tail" follows it in the second read.
        var shown = new List<string>();
        for (int cut = 1; cut < End.Length; cut++)
        {
            var term = New();
            term.Feed(B(Begin + "held" + End[..cut]), 0);
            term.Feed(B(End[cut..] + "tail"), 1);
            shown.Add($"{term.GetScreenText().Trim()} holds={term.HoldsSynchronizedOutput}");
        }

        // Assert
        await Assert.That(shown.Distinct()).IsEquivalentTo(["heldtail holds=False"]);
    }
}
