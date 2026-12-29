using System.Diagnostics;
using System.Text;
using ErikTerm.Core;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>Drives /bin/sh through a Unix98 pty: Linux and macOS (skipped on Windows).</summary>
[RunOn(OS.Linux | OS.MacOS)]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
[NotInParallel(Isolation.Processes)]
public class PtyTests
{
    private static Pty.Pty Shell(string script, int columns = 80, int rows = 24) => PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions
    {
        Program = "/bin/sh",
        Arguments = ["sh", "-c", script],
        Columns = columns,
        Rows = rows,
    }));

    private static string RunToEnd(Pty.Pty pty)
    {
        var output = new StringBuilder();
        var buf = new byte[4096];
        int n;
        while ((n = pty.Read(buf)) > 0) output.Append(Encoding.UTF8.GetString(buf, 0, n));
        return output.ToString();
    }

    // Long enough to outlive any polling deadline; disposing the pty hangs it up (SIGHUP) when the test is done.
    private const string Sleeper = "exec sleep 60";

    /// <summary>Polls until the shell has exec'd sleep — some time after the spawn, longer on a loaded machine.</summary>
    private static Task<string?> ForegroundOnceSleeping(Pty.Pty pty) =>
        Eventually.Value(() => pty.ForegroundProcessName, n => n == "sleep");

    /// <summary>A pty whose child is already running sleep.</summary>
    private static async Task<Pty.Pty> SleepingChild()
    {
        var pty = Shell(Sleeper);
        await ForegroundOnceSleeping(pty);
        return pty;
    }

    [Test]
    public async Task ChildOwnsTheTerminalAsControllingTty()
    {
        // Arrange
        using var pty = Shell("tty; ps -o stat= -p $$");

        // Act
        var lines = RunToEnd(pty).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        int exitCode = pty.WaitForExit();

        // Assert
        // 's' = session leader, '+' = in the tty's foreground process group: job control will work.
        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(lines[0]).IsEqualTo(pty.SlavePath);
        await Assert.That(lines[1]).Contains('s');
        await Assert.That(lines[1]).Contains('+');
    }

    /// <summary>Reads everything, calling <paramref name="idle"/> whenever no output is waiting.</summary>
    private static string RunToEnd(Pty.Pty pty, Func<bool> idle)
    {
        var output = new StringBuilder();
        var buf = new byte[4096];
        int n;
        while ((n = pty.Read(buf, idle)) > 0) output.Append(Encoding.UTF8.GetString(buf, 0, n));
        return output.ToString();
    }

    [Test]
    public async Task IdleWorkRunsWhileTheChildIsQuiet()
    {
        // Arrange
        using var pty = Shell("printf a; sleep 0.3; printf b");
        int calls = 0;

        // Act
        string output = RunToEnd(pty, () => { calls++; return false; });

        // Assert
        await Assert.That(output).IsEqualTo("ab");
        await Assert.That(calls).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task IdleWorkWaitsUntilTheChildHasBeenQuiet()
    {
        // Arrange
        using var pty = Shell("printf a; sleep 0.3; printf b");
        var buf = new byte[64];
        var clock = Stopwatch.StartNew();

        // Act
        long outputAt = -1, idleAt = -1;
        int n;
        while ((n = pty.Read(buf, () => { if (outputAt >= 0 && idleAt < 0) idleAt = clock.ElapsedMilliseconds; return false; })) > 0)
            if (outputAt < 0) outputAt = clock.ElapsedMilliseconds;

        // Assert
        await Assert.That(idleAt).IsGreaterThanOrEqualTo(0L);
        await Assert.That(idleAt - outputAt).IsGreaterThanOrEqualTo((long)Pty.Pty.IdleAfterMs - 5); // clock granularity
    }

    [Test]
    public async Task OutputIsReadBetweenIdleSteps()
    {
        // Arrange
        // Idle work that never runs out (a step a millisecond): output must still come through.
        using var pty = Shell("printf a; sleep 0.2; printf b");
        int steps = 0;

        // Act
        string output = RunToEnd(pty, () => { steps++; Thread.Sleep(1); return true; });

        // Assert
        await Assert.That(output).IsEqualTo("ab");
        await Assert.That(steps).IsGreaterThan(1);
    }

    [Test]
    public async Task ReportsWindowSizeAndTerm()
    {
        // Arrange
        using var pty = Shell("stty size; echo $TERM", columns: 132, rows: 43);

        // Act
        string output = RunToEnd(pty);

        // Assert
        await Assert.That(output).IsEqualTo("43 132\r\nxterm-256color\r\n");
    }

    [Test]
    public async Task ResizeIsVisibleToChild()
    {
        // Arrange
        using var pty = Shell("read x; stty size");

        // Act
        pty.Resize(100, 30);
        pty.Write("go\r"u8);
        string output = RunToEnd(pty);

        // Assert
        await Assert.That(output).EndsWith("30 100\r\n");
    }

    [Test]
    public async Task HeldStartupInputReachesTheChildOnlyAfterItsPrompt()
    {
        // Arrange: what Windows does for every pane (StartupInput), here on a Unix pty, whose echo shows when input arrived.
        using var pty = PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions
        {
            Program = "/bin/sh",
            Arguments = ["sh", "-c", "sleep 0.3; printf 'ready$ '; read x; echo got-$x"],
        }, holdStartupInput: true));

        // Act
        pty.Write("abc\r"u8);
        bool heldAtFirst = pty.HoldingInput;
        string output = RunToEnd(pty);

        // Assert: echoed after the prompt (written straight away, the echo would come first), and read whole.
        await Assert.That(heldAtFirst).IsTrue();
        await Assert.That(output).IsEqualTo("ready$ abc\r\ngot-abc\r\n");
        await Assert.That(pty.HoldingInput).IsFalse();
    }

    [Test]
    public async Task UnixInputIsNotHeldByDefault()
    {
        // Arrange
        using var pty = Shell("read x; echo got-$x");

        // Act
        bool held = pty.HoldingInput;
        pty.Write("now\r"u8);
        string output = RunToEnd(pty);

        // Assert
        await Assert.That(held).IsFalse();
        await Assert.That(output).EndsWith("got-now\r\n");
    }

    /// <summary>A Unix pty that settles resizes the way Windows does for a child on the MSYS2 runtime (ResizeNudge).</summary>
    private static Pty.Pty NudgedShell(string script, bool msys = true, bool holdStartupInput = false) => PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions
    {
        Program = "/bin/sh",
        Arguments = ["sh", "-c", script],
    }, holdStartupInput, nudgeResizes: true, readsThroughMsys: () => msys));

    /// <summary><see cref="RunToEnd(Pty.Pty)"/>, hanging the child up after 10 s: a child waiting for bytes that never come fails the test.</summary>
    private static async Task<string> RunToEndWithin10s(Pty.Pty pty)
    {
        var reading = Task.Run(() => RunToEnd(pty));
        if (await Task.WhenAny(reading, Task.Delay(10_000)) != reading) pty.Hangup();
        return await reading;
    }

    [Test]
    public async Task AChildThatDidNotRedrawAfterResizesGetsOneNulAheadOfWhatIsTyped()
    {
        // Arrange: a child that stays quiet after a resize, as one stuck in the runtime's discarding read does; raw, so
        // the bytes arrive as sent (tr shows the NUL as N).
        using var pty = NudgedShell("stty raw -echo; printf R; head -c 3 | tr '\\000' N");
        bool ready = await ReadUntil(pty, "R");

        // Act: two resizes, then keys typed at once.
        pty.Resize(100, 30);
        pty.Resize(90, 30);
        pty.Write("ab"u8);
        bool heldAfterResize = pty.HoldingInput;
        string output = await RunToEndWithin10s(pty);

        // Assert: one NUL for the burst, then the keys, so a swallowed record is the NUL, never "a".
        await Assert.That(ready).IsTrue();
        await Assert.That(heldAfterResize).IsTrue();
        await Assert.That(output).IsEqualTo("Nab");
        await Assert.That(pty.HoldingInput).IsFalse();
    }

    [Test]
    public async Task AChildThatRedrawsAfterAResizeGetsNoNul()
    {
        // Arrange: a child that keeps writing, as a shell that took the resize redraws its prompt.
        using var pty = NudgedShell("stty raw -echo; printf R; (while :; do printf .; sleep 0.02; done) & head -c 2 | tr '\\000' N; kill $!");
        // Wait for the first dot too: until the loop runs the child is quiet, and a resize then (a slow runner) would
        // rightly get the NUL.
        bool ready = await ReadUntil(pty, "R.");
        // Keep reading from here on, as the app's read loop does: the nudge only sees output that was read, so a pause
        // in reading longer than the settle time (a slow runner) would make the child look quiet.
        var reading = RunToEndWithin10s(pty);
        await Task.Delay(100);

        // Act
        pty.Resize(100, 30);
        pty.Write("ab"u8);
        string output = await reading;

        // Assert: only the typed keys, after the wait.
        await Assert.That(ready).IsTrue();
        await Assert.That(output.Replace(".", "")).IsEqualTo("ab");
    }

    [Test]
    public async Task AChildNotOnTheMsysRuntimeGetsNoNul()
    {
        // Arrange: cmd, PowerShell and other native console programs don't lose a key after a resize.
        using var pty = NudgedShell("stty raw -echo; printf R; head -c 2 | tr '\\000' N", msys: false);
        bool ready = await ReadUntil(pty, "R");

        // Act
        pty.Resize(100, 30);
        pty.Write("ab"u8);
        bool held = pty.HoldingInput;
        string output = await RunToEndWithin10s(pty);

        // Assert: the keys still wait for the resize to settle, and come alone.
        await Assert.That(ready).IsTrue();
        await Assert.That(held).IsTrue();
        await Assert.That(output).IsEqualTo("ab");
    }

    [Test]
    public async Task AResizeWhileTheChildStartsSendsTheNulAndKeepsTheInputForThePrompt()
    {
        // Arrange: input typed into a starting child, then a resize (a split right after the pane opened). The child
        // prints nothing until the first byte reaches it, so it is quiet when the resize settles however late the
        // settle timer runs (a prompt printed before it counts as a redraw, and then rightly gets no NUL).
        // dd reads one byte at a time: head would take all that is waiting and keep one (a child slower to start than
        // the startup hold finds the NUL and the keys together).
        using var pty = NudgedShell("stty raw -echo; dd bs=1 count=1 2>/dev/null | tr '\\000' N; printf 'ready$ '; printf '[%s]' \"$(dd bs=1 count=2 2>/dev/null)\"", holdStartupInput: true);

        // Act
        pty.Write("ab"u8);
        pty.Resize(100, 30);
        string output = await RunToEndWithin10s(pty);

        // Assert: the NUL first (the child was quiet when the resize settled), the typed keys after it, once the prompt was up;
        // the child prints what it read, in brackets. Bytes that arrive before stty has run are echoed first by the
        // still-cooked terminal (a slow macOS runner: "^@ab"); that echo isn't what the child read, so only it may come before.
        int child = output.IndexOf("Nready$ ", StringComparison.Ordinal);
        await Assert.That(child).IsGreaterThanOrEqualTo(0);
        await Assert.That(output[child..]).IsEqualTo("Nready$ [ab]");
        await Assert.That(output[..child].Replace("^@", "", StringComparison.Ordinal).Trim('a', 'b')).IsEmpty();
        await Assert.That(pty.HoldingInput).IsFalse();
    }

    [Test]
    public async Task UnixResizesAreNotNudgedByDefault()
    {
        // Arrange
        using var pty = Shell("stty raw -echo; printf R; head -c 2");
        bool ready = await ReadUntil(pty, "R");

        // Act
        pty.Resize(100, 30);
        bool held = pty.HoldingInput;
        pty.Write("ok"u8);
        string output = await RunToEndWithin10s(pty);

        // Assert
        await Assert.That(ready).IsTrue();
        await Assert.That(held).IsFalse();
        await Assert.That(output).IsEqualTo("ok");
    }

    [Test]
    public async Task ExitCodeIsPropagated()
    {
        // Arrange
        using var pty = Shell("exit 7");

        // Act
        RunToEnd(pty);
        int exitCode = pty.WaitForExit();

        // Assert
        await Assert.That(exitCode).IsEqualTo(7);
    }

    [Test]
    public async Task OutputDrivesTerminal()
    {
        // Arrange
        using var pty = Shell("printf '\\033[2;3Hhi\\033[1;31m!'");
        var term = new Terminal(20, 5);
        var buf = new byte[4096];

        // Act
        int n;
        while ((n = pty.Read(buf)) > 0) term.Feed(buf.AsSpan(0, n));

        // Assert
        await Assert.That(term.GetLineText(1)).IsEqualTo("  hi!");
        await Assert.That(term.CellAt(4, 1).Fg).IsEqualTo(TermColor.Indexed(1));
    }

    [Test]
    public async Task ReportsForegroundProcessName()
    {
        // Arrange
        using var pty = Shell(Sleeper);

        // Act
        string? foreground = await ForegroundOnceSleeping(pty);

        // Assert
        await Assert.That(foreground).IsEqualTo("sleep");
    }

    [Test]
    public async Task HangupEndsTheChildWithSighup()
    {
        // Arrange
        using var pty = await SleepingChild();

        // Act
        pty.Hangup();
        int exitCode = pty.WaitForExit();

        // Assert
        await Assert.That(exitCode).IsEqualTo(129); // 128 + SIGHUP
    }

    [Test]
    public async Task ForegroundProcessNameIsNullAfterDispose()
    {
        // Arrange
        var pty = await SleepingChild();
        pty.Hangup();
        pty.WaitForExit();

        // Act
        pty.Dispose();

        // Assert
        await Assert.That(pty.ForegroundProcessName).IsNull();
    }

    /// <summary>How often this thread has gone to sleep (Linux).</summary>
    private static int SleepsOfThisThread() => int.Parse(File.ReadLines("/proc/thread-self/status")
        .First(l => l.StartsWith("voluntary_ctxt_switches:", StringComparison.Ordinal)).Split('\t')[1],
        System.Globalization.CultureInfo.InvariantCulture);

    [Test]
    [RunOn(OS.Linux)]
    public async Task AReadIsNotWokenWhileTheChildIsQuiet()
    {
        // Arrange
        using var pty = Shell("printf a; sleep 3.5; printf b");
        var buf = new byte[16];
        while (pty.Read(buf) == 1 && buf[0] != 'a') { }

        // Act
        int before = SleepsOfThisThread();
        int n = pty.Read(buf);
        int sleeps = SleepsOfThisThread() - before;

        // Assert
        await Assert.That(Encoding.UTF8.GetString(buf, 0, n)).IsEqualTo("b");
        await Assert.That(sleeps).IsLessThan(3); // one for the output; looking at the child every second made it four
    }

    [Test]
    public async Task ReadingEndsAfterTheChildEvenWhenSomethingItLeftBehindHoldsTheTerminal()
    {
        // Arrange
        using var pty = Shell("trap '' HUP; (printf a; exec sleep 20) & sleep 0.3; exit 3");
        var time = Stopwatch.StartNew();

        // Act
        string output = RunToEnd(pty);
        time.Stop();
        int exitCode = pty.WaitForExit();

        // Assert
        await Assert.That(output).IsEqualTo("a");
        await Assert.That(exitCode).IsEqualTo(3);
        await Assert.That(time.Elapsed).IsLessThan(TimeSpan.FromSeconds(12)); // not when the sleep is done
    }

    [Test]
    [Arguments(0, 1000)]
    [Arguments(4, 1000)]
    [Arguments(5, 5000)]
    [Arguments(10_000, 5000)]
    public async Task AQuietChildIsCheckedOnLessOften(int checks, int expectedMs)
    {
        // Act
        int ms = UnixPty.ChildCheckDelay(checks);

        // Assert
        await Assert.That(ms).IsEqualTo(expectedMs);
    }

    [Test]
    [Arguments(6, true)]   // ENXIO: macOS lost a pty slot to a close at the same moment
    [Arguments(4, true)]   // EINTR
    [Arguments(24, false)] // EMFILE: out of descriptors, which waiting doesn't fix
    [Arguments(13, false)] // EACCES
    public async Task OnlyATransientFailureToOpenAPtyIsTriedAgain(int errno, bool expected)
    {
        // Act
        bool transient = UnixPty.IsTransientOpenError(errno);

        // Assert
        await Assert.That(transient).IsEqualTo(expected);
    }

    [Test]
    public async Task EAGAINOpeningAPtyIsTriedAgain()
    {
        // Act
        bool transient = UnixPty.IsTransientOpenError(Native.EAGAIN);

        // Assert
        await Assert.That(transient).IsTrue();
    }

    [Test]
    public async Task DefaultShellIsNotEmpty()
    {
        // Act
        string shell = Pty.Pty.DefaultShell();

        // Assert
        await Assert.That(string.IsNullOrEmpty(shell)).IsFalse();
    }

    [Test]
    [Arguments("TERM", "xterm-256color")]
    [Arguments("TERM_PROGRAM", "erikterm")]
    [Arguments("COLORTERM", "truecolor")]
    public async Task DefaultEnvironmentDescribesTheTerminal(string variable, string expected)
    {
        // Act
        var env = Pty.Pty.DefaultEnvironment();

        // Assert
        await Assert.That(env[variable]).IsEqualTo(expected);
    }

    // ---- Input backpressure: a child that doesn't read its input -----------------------------------------------

    /// <summary>Reads until <paramref name="marker"/> shows up in the output (feeding <paramref name="term"/> if given). False on timeout.</summary>
    private static Task<bool> ReadUntil(Pty.Pty pty, string marker, Terminal? term = null) => Task.Run(() =>
    {
        var seen = new StringBuilder();
        var buf = new byte[64 * 1024];
        int n;
        while ((n = pty.Read(buf)) > 0)
        {
            term?.Feed(buf.AsSpan(0, n));
            seen.Append(Encoding.Latin1.GetString(buf, 0, n));
            if (seen.ToString().Contains(marker, StringComparison.Ordinal)) return true;
            if (seen.Length > 1 << 20) seen.Remove(0, seen.Length - marker.Length);
        }
        return false;
    });

    [Test]
    public async Task LargeWriteToANonReadingChildReturnsAtOnce()
    {
        // Arrange
        using var pty = await SleepingChild(); // sleep never reads its input
        var paste = new byte[3 * 1024 * 1024];
        paste.AsSpan().Fill((byte)'x');

        // Act
        var sw = Stopwatch.StartNew();
        bool accepted = pty.Write(paste);
        sw.Stop();

        // Assert
        await Assert.That(accepted).IsTrue();
        // Generous on purpose: the bug this guards against is blocking forever, and CI machines stall for hundreds of ms.
        await Assert.That(sw.ElapsedMilliseconds).IsLessThan(5000);
        await Assert.That(pty.Input.Pending).IsGreaterThan(0); // the kernel took a little; the rest waits in the queue
    }

    [Test]
    public async Task DisposeIsPromptWhileANonReadingChildHasInputQueued()
    {
        // Arrange
        var pty = await SleepingChild();
        pty.Write(new byte[1024 * 1024]);

        // Act
        var sw = Stopwatch.StartNew();
        pty.Hangup();
        pty.Dispose();
        sw.Stop();

        // Assert
        // Generous on purpose: the bug this guards against is blocking forever, and CI machines stall for hundreds of ms.
        await Assert.That(sw.ElapsedMilliseconds).IsLessThan(10_000);
    }

    [Test]
    public async Task QueryFloodFromANonReadingChildDoesNotDeadlock()
    {
        // Arrange: a raw-mode program sends 40 000 DA queries, then sleeps without reading a single answer.
        using var pty = Shell(FloodScript);
        var term = new Terminal(80, 24);
        term.Response = data => pty.WriteReply(data);

        // Act
        var reading = ReadUntil(pty, "FLOODDONE", term);
        bool finished = await reading.WaitAsync(TimeSpan.FromSeconds(30));

        // Assert: the reader kept up (no deadlock) and the queued answers stayed bounded.
        await Assert.That(finished).IsTrue();
        await Assert.That(pty.Input.Pending).IsLessThanOrEqualTo(PtyWriter.DefaultReplyLimit);
        await Assert.That(pty.Input.DroppedReplies).IsGreaterThan(0);
    }

    // printf repeats its format for each argument: 40 000 times ESC [ c. The marker is split so the echo can't match.
    private const string FloodScript = "stty raw -echo; printf '\\033[c%.0s' $(seq 40000); printf 'FLOOD''DONE'; exec sleep 60";

    [Test]
    public async Task QueuedInputReachesAReadingChildComplete()
    {
        // Arrange: raw mode first (a canonical-mode line holds 4 KB at most), then count every byte.
        using var pty = Shell("stty raw -echo; printf 'RE''ADY'; head -c 300000 | wc -c");
        await ReadUntil(pty, "READY").WaitAsync(TimeSpan.FromSeconds(30));
        var data = new byte[300_000];
        data.AsSpan().Fill((byte)'a');

        // Act
        pty.Write(data);
        string output = RunToEnd(pty);

        // Assert
        await Assert.That(output.Trim()).IsEqualTo("300000");
    }
}
