using System.Text;
using ErikTerm.App;
using ErikTerm.App.Session;
using ErikTerm.App.Upgrade;
using ErikTerm.Core;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>The terminal snapshot the upgrade restart hands over (Core/TerminalSnapshot.cs) and the handoff file around it.</summary>
public class TerminalSnapshotTests
{
    private static Terminal Feed(Terminal t, string s)
    {
        t.Feed(Encoding.UTF8.GetBytes(s));
        return t;
    }

    /// <summary>A snapshot through the handoff file's JSON, into a new terminal: what the new process does.</summary>
    private static Terminal RoundTrip(Terminal source)
    {
        var file = new HandoffFile { Pid = 42 };
        var window = new SessionWindow();
        window.Tabs.Add(new SessionTab { Layout = new SessionNode { Pane = new SessionPane { Live = new HandoffPane { Id = 7, Fd = 9, Pid = 99, Terminal = source.CaptureSnapshot() } } } });
        file.Windows.Add(new HandoffWindow { Window = window });
        var back = HandoffJson.Deserialize(HandoffJson.Serialize(file), 42, out _)!;
        var snapshot = HandoffJson.LivePanes(back)[0].Terminal;
        var target = new Terminal(snapshot.Columns, snapshot.Rows, 1000);
        target.RestoreSnapshot(snapshot);
        return target;
    }

    /// <summary>Every line from the oldest scrollback line to the screen's last: text, colors and attributes per cell.</summary>
    private static List<string> Cells(Terminal t)
    {
        var lines = new List<string>();
        for (long line = t.FirstLine; line < t.EndLine; line++)
        {
            var row = t.GetLine(line)!;
            var sb = new StringBuilder();
            for (int x = 0; x < t.Columns; x++)
            {
                var c = row.CellAt(x);
                sb.Append(c.Rune == 0 ? '·' : char.ConvertFromUtf32(c.Rune)).Append(c.Fg.ToString("x")).Append('/').Append(c.Bg.ToString("x"))
                    .Append('/').Append(((int)(c.Flags & ~CellAttributes.Cluster)).ToString("x")).Append(' ');
            }
            sb.Append(row.Wrapped ? " wrapped" : "");
            lines.Add(sb.ToString());
        }
        return lines;
    }

    private static List<string> ScreenCells(Terminal t)
    {
        var lines = new List<string>();
        for (int y = 0; y < t.Rows; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < t.Columns; x++)
            {
                ref readonly var c = ref t.CellAt(x, y);
                sb.Append(c.Rune == 0 ? '·' : char.ConvertFromUtf32(c.Rune)).Append(c.Fg.ToString("x")).Append('/').Append(c.Bg.ToString("x")).Append(' ');
            }
            lines.Add(sb.ToString());
        }
        return lines;
    }

    [Test]
    public async Task ScrollbackWithColorsAndWrappingComesBackCellForCell()
    {
        // Arrange
        var t = new Terminal(20, 5, 1000);
        for (int i = 0; i < 30; i++) Feed(t, $"\e[1;3{i % 8}mline {i}\e[0m \e[4:3;58;2;10;20;30mund\e[0m \e[48;5;100mbg\e[0m\r\n");
        Feed(t, "a long line that wraps over the edge twice at least\r\n");
        Feed(t, "wide: 日本語 ok\r\n\e]8;id=x;https://example.com\e\\link\e]8;;\e\\ after");

        // Act
        var back = RoundTrip(t);

        // Assert
        await Assert.That(back.ScrollbackCount).IsEqualTo(t.ScrollbackCount);
        await Assert.That(Cells(back)).IsEquivalentTo(Cells(t), CollectionOrdering.Matching);
        await Assert.That(back.CursorX).IsEqualTo(t.CursorX);
        await Assert.That(back.CursorY).IsEqualTo(t.CursorY);
        await Assert.That(back.HyperlinkAt(back.ScreenTopLine + t.CursorY, 1)?.Uri).IsEqualTo("https://example.com");
    }

    [Test]
    public async Task ClearedScreenKeepsItsBlankRowsAndCursorAtTheTop()
    {
        // Arrange: output, then `clear` (the prompt at the top, blank rows below)
        var t = new Terminal(30, 8, 1000);
        for (int i = 0; i < 12; i++) Feed(t, $"old {i}\r\n");
        Feed(t, "\e[H\e[2J$ ");

        // Act
        var back = RoundTrip(t);

        // Assert
        await Assert.That(back.GetLineText(0)).IsEqualTo("$");
        await Assert.That(back.GetLineText(7)).IsEqualTo("");
        await Assert.That((back.CursorX, back.CursorY)).IsEqualTo((2, 0));
        await Assert.That(Cells(back)).IsEquivalentTo(Cells(t), CollectionOrdering.Matching);
    }

    [Test]
    public async Task AlternateScreenComesBackWithTheMainScreenUnderIt()
    {
        // Arrange: a shell line, then a full-screen program with its own screen
        var t = new Terminal(20, 6, 1000);
        Feed(t, "$ vim notes\r\n");
        Feed(t, "\e[?1049h\e[H\e[44mtitle bar           \e[0m\e[3;5Hhello\e[6;1H-- INSERT --\e[2;3H");

        // Act
        var back = RoundTrip(t);

        // Assert
        await Assert.That(back.IsAlternateScreen).IsTrue();
        await Assert.That(ScreenCells(back)).IsEquivalentTo(ScreenCells(t), CollectionOrdering.Matching);
        await Assert.That((back.CursorX, back.CursorY)).IsEqualTo((2, 1));
        Feed(back, "\e[?1049l"); // the program exits: the main screen and its cursor are there
        Feed(t, "\e[?1049l");
        await Assert.That(ScreenCells(back)).IsEquivalentTo(ScreenCells(t), CollectionOrdering.Matching);
        await Assert.That((back.CursorX, back.CursorY)).IsEqualTo((t.CursorX, t.CursorY));
    }

    [Test]
    public async Task ModesPenAndProgramStateComeBack()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Feed(t, "\e[?1h\e=\e[?2004h\e[?1002h\e[?1006h\e[?1004h\e[?25l\e[5 q\e[>5u\e[2;8r\e[31;1m");
        Feed(t, "\e]2;my title\a\e]7;file://host/tmp\a\e]1337;SetUserVar=IS_NVIM=dHJ1ZQ==\a");
        Feed(t, "\e]7501;state=working:app=claude-code\e\\");

        // Act
        var back = RoundTrip(t);

        // Assert
        await Assert.That(back.CursorKeysApplication).IsTrue();
        await Assert.That(back.KeypadApplication).IsTrue();
        await Assert.That(back.BracketedPaste).IsTrue();
        await Assert.That(back.MouseTracking).IsEqualTo(MouseTracking.ButtonMotion);
        await Assert.That(back.MouseSgr).IsTrue();
        await Assert.That(back.FocusReporting).IsTrue();
        await Assert.That(back.CursorVisible).IsFalse();
        await Assert.That(back.CursorShape).IsEqualTo(CursorShape.Bar);
        await Assert.That(back.CursorBlink).IsTrue();
        await Assert.That(back.KeyboardFlags).IsEqualTo(t.KeyboardFlags);
        await Assert.That(back.Title).IsEqualTo("my title");
        await Assert.That(back.WorkingDirectoryUri).IsEqualTo("file://host/tmp");
        await Assert.That(back.UserVars["IS_NVIM"]).IsEqualTo("true");
        await Assert.That(back.ProgramStatus.Single().State).IsEqualTo(ProgramState.Working);
        // The scroll region and the pen: text printed now lands and looks the same in both.
        Feed(t, "\e[8;1Hx\nnext");
        Feed(back, "\e[8;1Hx\nnext");
        await Assert.That(ScreenCells(back)).IsEquivalentTo(ScreenCells(t), CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShellIntegrationMarksStayOnTheirRows()
    {
        // Arrange: two prompts, a command that failed
        var t = new Terminal(30, 6, 1000);
        Feed(t, "\e]133;A\a$ \e]133;B\afalse\r\n\e]133;C\a\e]133;D;1\a\e]133;A\a$ ");

        // Act
        var back = RoundTrip(t);

        // Assert
        await Assert.That(back.FindPrompt(back.EndLine, -1)).IsEqualTo(t.FindPrompt(t.EndLine, -1));
        await Assert.That(back.GetLine(back.ScreenTopLine)!.Marks).IsEqualTo(t.GetLine(t.ScreenTopLine)!.Marks);
    }

    [Test]
    public async Task APromptBarStillMovesItsRightSideAfterTheRestart()
    {
        // Arrange: erikterm's prompt bar, which ends by saying where its gap and its right side start
        var t = new Terminal(30, 6, 1000);
        Feed(t, "\e]133;A\a~/app main            node 22\e]7502;right;10;22\e\\\r\n> \e]133;B\a");

        // Act: through the restart, then a narrower pane
        var back = RoundTrip(t);
        back.Resize(24, 6);

        // Assert: one row with the right side at the new edge, not 24 cells and the rest on a second row
        await Assert.That(back.GetLineText(0)).IsEqualTo("~/app main      node 22");
    }

    [Test]
    public async Task ARowCanOnlyPrintNotControlTheTerminal()
    {
        // Arrange: a hand-edited row trying to switch modes and answer queries
        var snapshot = new TerminalSnapshot { Columns = 10, Rows = 2, Lines = ["\e[?1049h\e[6nab\e[1mc\e[3Cd", ""] };
        var t = new Terminal(10, 2, 100);
        var replies = new List<byte>();
        t.Response = data => replies.AddRange(data.ToArray());

        // Act
        t.RestoreSnapshot(snapshot);

        // Assert
        await Assert.That(t.IsAlternateScreen).IsFalse();
        await Assert.That(replies).IsEmpty();
        await Assert.That(t.GetLineText(0)).IsEqualTo("abc   d");
    }
}

/// <summary>The replay of a snapshot is silent: it rebuilds the screen and sets state, it doesn't act like a program's output.</summary>
public class SnapshotReplaySilenceTests
{
    private static readonly string[] Loud =
    [
        "bell\a", "\e]9;notify me\a", "\e]777;notify;T;body\a", "\e]99;;kitty\e\\", "\e]2;hijacked\a", "\e]7;file://x/etc\a",
        "\e]7501;state=blocked:app=claude-code\e\\", "\e[c", "\e[6n", "\e]10;?\a", "\e]52;c;?\a", "\e[>q",
    ];

    [Test]
    public async Task RowsThatWouldRingNotifyOrAskDoNothing()
    {
        // Arrange: every row tries something a program could do, the pty writer is attached as in a pane
        var lines = Loud.ToList();
        var snapshot = new TerminalSnapshot { Columns = 40, Rows = lines.Count, Lines = lines, Title = "kept title", WorkingDirectoryUri = "file://h/home/u" };
        var t = new Terminal(40, lines.Count, 100);
        var replies = new List<byte>();
        t.Response = data => replies.AddRange(data.ToArray());
        var clipboard = new List<string>();
        t.ClipboardRequested += (_, text) => clipboard.Add(text);
        int signals = t.AgentSignalVersion;

        // Act
        t.RestoreSnapshot(snapshot);

        // Assert
        await Assert.That(replies).IsEmpty();
        await Assert.That(clipboard).IsEmpty();
        await Assert.That(t.BellCount).IsEqualTo(0);
        await Assert.That(t.PendingNotificationCount).IsEqualTo(0);
        await Assert.That(t.AgentSignalVersion).IsEqualTo(signals);
        await Assert.That(t.ProgramStatus).IsEmpty();
        await Assert.That(t.Title).IsEqualTo("kept title");
        await Assert.That(t.WorkingDirectoryUri).IsEqualTo("file://h/home/u");
        await Assert.That(t.GetLineText(0)).IsEqualTo("bell");
    }

    [Test]
    public async Task ACapturedTerminalThatRangAndNotifiedComesBackQuiet()
    {
        // Arrange: a pane where the program rang, notified and set a status before the restart
        var source = new Terminal(30, 5, 100);
        source.Feed(Encoding.UTF8.GetBytes("done\a\e]9;build finished\a\e]777;notify;make;ok\a\r\n$ "));
        source.Feed(Encoding.UTF8.GetBytes("\e]7501;state=idle:app=claude-code\e\\"));
        var target = new Terminal(30, 5, 100);
        var replies = new List<byte>();
        target.Response = data => replies.AddRange(data.ToArray());

        // Act
        target.RestoreSnapshot(source.CaptureSnapshot());

        // Assert: the state is there (the agent's status), the events are not
        await Assert.That(target.BellCount).IsEqualTo(0);
        await Assert.That(target.PendingNotificationCount).IsEqualTo(0);
        await Assert.That(replies).IsEmpty();
        await Assert.That(target.ProgramStatus.Single().State).IsEqualTo(ProgramState.Idle);
        await Assert.That(target.GetLineText(0)).IsEqualTo("done");
    }
}

/// <summary>The handoff file holds the scrollback: private, read once, never left behind.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public class HandoffFileLifecycleTests
{
    private static string NewDir()
    {
        string dir = ShortTemp.Path("ethf-");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task TheFileIsTheUsersAloneEvenWhereAWiderOneWas()
    {
        // Arrange: a stale file at the path that others could read
        string dir = NewDir();
        try
        {
            string path = HandoffStore.PathFor(dir, Environment.ProcessId);
            File.WriteAllText(path, "stale");
            File.SetUnixFileMode(path, (UnixFileMode)0b110_100_100);

            // Act
            HandoffStore.Write(path, new HandoffFile { Pid = Environment.ProcessId });

            // Assert
            await Assert.That(File.GetUnixFileMode(path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await Assert.That(File.ReadAllText(path)).DoesNotContain("stale");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task TakingDeletesTheFileWhetherItCouldBeUsedOrNot()
    {
        // Arrange
        string dir = NewDir();
        try
        {
            string good = Path.Combine(dir, "good.json"), broken = Path.Combine(dir, "broken.json"), other = Path.Combine(dir, "other.json");
            HandoffStore.Write(good, new HandoffFile { Pid = Environment.ProcessId });
            File.WriteAllText(broken, "{ not json");
            HandoffStore.Write(other, new HandoffFile { Pid = Environment.ProcessId + 1 });

            // Act
            var g = HandoffStore.Take(good, out _);
            var b = HandoffStore.Take(broken, out string? brokenProblem);
            var o = HandoffStore.Take(other, out string? otherProblem);

            // Assert
            await Assert.That(g).IsNotNull();
            await Assert.That(b).IsNull();
            await Assert.That(brokenProblem).IsNotNull();
            await Assert.That(o).IsNull();
            await Assert.That(otherProblem).IsNotNull();
            await Assert.That(Directory.GetFiles(dir)).IsEmpty();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task OnlyThePredecessorsPathCountsNotOneGivenByHand()
    {
        // Act
        bool own = HandoffStore.IsExpected("/run/user/1000/erikterm/../erikterm/erikterm-42.handoff.json", "/run/user/1000/erikterm", 42);
        bool otherPid = HandoffStore.IsExpected("/run/user/1000/erikterm/erikterm-41.handoff.json", "/run/user/1000/erikterm", 42);
        bool elsewhere = HandoffStore.IsExpected("/home/u/notes.txt", "/run/user/1000/erikterm", 42);

        // Assert
        await Assert.That(own).IsTrue();
        await Assert.That(otherPid).IsFalse();
        await Assert.That(elsewhere).IsFalse();
    }
}

/// <summary>The handoff file and the command line that carries it (App/Upgrade/).</summary>
public class HandoffFileTests
{
    [Test]
    public async Task AnotherProcessesOrVersionsFileIsRefused()
    {
        // Arrange
        string json = HandoffJson.Serialize(new HandoffFile { Pid = 10 });
        string future = json.Replace($"\"version\":{HandoffFile.CurrentVersion}", "\"version\":99");

        // Act
        var other = HandoffJson.Deserialize(json, 11, out string? otherProblem);
        var newer = HandoffJson.Deserialize(future, 10, out string? newerProblem);
        var mine = HandoffJson.Deserialize(json, 10, out _);

        // Assert
        await Assert.That(other).IsNull();
        await Assert.That(otherProblem).Contains("process 10");
        await Assert.That(newer).IsNull();
        await Assert.That(newerProblem).Contains("version 99");
        await Assert.That(mine).IsNotNull();
    }

    [Test]
    public async Task ExecArgumentsCarryTheHandoffAndTheWindowOptionsButNotDashE()
    {
        // Arrange
        string[] original = ["--config-file", "/c.toml", "--handoff", "/old", "--class", "drop", "-e", "htop", "-d"];

        // Act
        var argv = HandoffArguments.ExecArgv("/usr/bin/erikterm", original, "/run/h.json", [(5, 100), (7, 101)]);

        // Assert
        await Assert.That(argv).IsEquivalentTo(
            ["/usr/bin/erikterm", "--handoff", "/run/h.json", "--handoff-panes", "5:100,7:101", "--config-file", "/c.toml", "--class", "drop"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task PaneListSkipsWhatCantBeAPane()
    {
        // Act
        var panes = HandoffArguments.ParsePanes("5:100, 2:300,x:1,7:1,9:200,");

        // Assert
        await Assert.That(panes).IsEquivalentTo([(5, 100), (9, 200)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task HandoffFormatIsItsOwnEntry()
    {
        // Act
        var kind = EntryCommand.Classify(["--handoff-format"], false, "--x");
        var window = EntryCommand.Classify(["--handoff", "/f", "--handoff-panes", "5:1"], false, "--x");

        // Assert
        await Assert.That(kind).IsEqualTo(EntryKind.HandoffFormat);
        await Assert.That(window).IsEqualTo(EntryKind.Window);
    }

}

/// <summary>Noticing a new binary (BinaryWatch) and checking it before exec (UpgradeProbe): real files, fake binaries.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public class UpgradeDetectionTests
{
    private static string NewDir()
    {
        string dir = ShortTemp.Path("etup-");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Script(string dir, string name, string body)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Test]
    public async Task LaunchPathIsArgvZeroOnPathNotWhereTheSymlinkLeads()
    {
        // Arrange
        var executables = new HashSet<string> { "/home/u/.local/bin/erikterm", "/opt/x/erikterm" };

        // Act
        string? bare = LaunchPath.Resolve("erikterm", "/tmp", "relative:/usr/bin:/home/u/.local/bin", executables.Contains, "/proc-path");
        string? relative = LaunchPath.Resolve("../x/erikterm", "/opt/y", null, executables.Contains, "/proc-path");
        string? missing = LaunchPath.Resolve("nothere", "/tmp", "/usr/bin", executables.Contains, "/proc-path");
        string? noBase = LaunchPath.Resolve("./erikterm", "relative", null, executables.Contains, "/proc-path");

        // Assert
        await Assert.That(bare).IsEqualTo("/home/u/.local/bin/erikterm");
        await Assert.That(relative).IsEqualTo("/opt/x/erikterm");
        await Assert.That(missing).IsEqualTo("/proc-path");
        await Assert.That(noBase).IsEqualTo("/proc-path");
    }

    [Test]
    public async Task ASwappedSymlinkIsANewBinaryReportedOnce()
    {
        // Arrange: ~/.local/lib/erikterm/current -> v1, the launch path through it
        string dir = NewDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "v1"));
            Directory.CreateDirectory(Path.Combine(dir, "v2"));
            File.WriteAllText(Path.Combine(dir, "v1", "erikterm"), "one");
            File.WriteAllText(Path.Combine(dir, "v2", "erikterm"), "two");
            string current = Path.Combine(dir, "current");
            File.CreateSymbolicLink(current, Path.Combine(dir, "v1"));
            var watch = new BinaryWatch(Path.Combine(current, "erikterm"), BinaryIdentity.Of);
            bool before = watch.CheckChanged(0);

            // Act
            File.Delete(current);
            File.CreateSymbolicLink(current, Path.Combine(dir, "v2"));
            bool after = watch.CheckChanged(BinaryWatch.CheckEveryMs);
            bool again = watch.CheckChanged(2 * BinaryWatch.CheckEveryMs);

            // Assert
            await Assert.That(before).IsFalse();
            await Assert.That(after).IsTrue();
            await Assert.That(again).IsFalse();
            await Assert.That(watch.DiffersNow).IsTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task AFileReplacedInPlaceIsANewBinaryButNotWithinTheRateLimit()
    {
        // Arrange: /usr/bin/erikterm replaced by a package
        string dir = NewDir();
        try
        {
            string bin = Path.Combine(dir, "erikterm");
            File.WriteAllText(bin, "old");
            var watch = new BinaryWatch(bin, BinaryIdentity.Of);
            watch.CheckChanged(0);

            // Act
            File.Delete(bin);
            File.WriteAllText(bin, "a newer, longer build");
            bool soon = watch.CheckChanged(1000);
            bool later = watch.CheckChanged(BinaryWatch.CheckEveryMs + 1);

            // Assert
            await Assert.That(soon).IsFalse();
            await Assert.That(later).IsTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task AnUnchangedOrMissingBinaryIsNotReported()
    {
        // Arrange
        string dir = NewDir();
        try
        {
            string bin = Path.Combine(dir, "erikterm");
            File.WriteAllText(bin, "same");
            var watch = new BinaryWatch(bin, BinaryIdentity.Of);
            var unknown = new BinaryWatch(null, BinaryIdentity.Of);

            // Act
            bool same = watch.CheckChanged(0);
            File.Delete(bin); // an install in progress
            bool gone = watch.CheckChanged(BinaryWatch.CheckEveryMs);

            // Assert
            await Assert.That(same).IsFalse();
            await Assert.That(gone).IsFalse();
            await Assert.That(unknown.CheckChanged(0)).IsFalse();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task ABinaryThatAnswersBothChecksMayTakeOver()
    {
        // Arrange
        string dir = NewDir();
        try
        {
            string bin = Script(dir, "erikterm", $"case \"$1\" in --version) echo 'erikterm 9.9.9 (abc)';; --handoff-format) echo {HandoffFile.CurrentVersion};; *) exit 2;; esac");

            // Act
            var result = UpgradeProbe.Check(bin);

            // Assert
            await Assert.That(result.Ok).IsTrue();
            await Assert.That(result.Version).IsEqualTo("erikterm 9.9.9 (abc)");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task ABrokenOlderOrHangingBinaryIsRefused()
    {
        // Arrange
        string dir = NewDir();
        try
        {
            string broken = Script(dir, "broken", "echo 'error while loading shared libraries' >&2; exit 127");
            string older = Script(dir, "older", "case \"$1\" in --version) echo 'erikterm 1.0.0';; *) echo usage >&2; exit 2;; esac");
            string other = Script(dir, "other", "case \"$1\" in --version) echo 'erikterm 9';; *) echo 99;; esac");
            string hangs = Script(dir, "hangs", "exec sleep 30");
            string notErikterm = Script(dir, "imposter", "echo 'something else 1.0'");

            // Act
            var b = UpgradeProbe.Check(broken);
            var o = UpgradeProbe.Check(older);
            var f = UpgradeProbe.Check(other);
            var h = UpgradeProbe.Check(hangs, timeoutMs: 300);
            var i = UpgradeProbe.Check(notErikterm);
            var missing = UpgradeProbe.Check(Path.Combine(dir, "nothing"));

            // Assert
            await Assert.That(b.Ok).IsFalse();
            await Assert.That(b.Problem).Contains("exited 127");
            await Assert.That(o.Problem).Contains("can't take over");
            await Assert.That(f.Problem).Contains("format 99");
            await Assert.That(h.Problem).Contains("didn't answer within");
            await Assert.That(i.Problem).Contains("didn't answer like erikterm");
            await Assert.That(missing.Ok).IsFalse();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

/// <summary>Adopting a pty another Pty object (in the real case: the previous process) handed over.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
[NotInParallel(Isolation.Processes)]
public class PtyHandoffTests
{
    private static async Task<string> ReadUntil(Pty.Pty pty, string expected)
    {
        var output = new StringBuilder();
        var buf = new byte[4096];
        var read = Task.Run(() =>
        {
            int n;
            while (!output.ToString().Contains(expected, StringComparison.Ordinal) && (n = pty.Read(buf)) > 0)
                output.Append(Encoding.UTF8.GetString(buf, 0, n));
        });
        await read.WaitAsync(TimeSpan.FromSeconds(20));
        return output.ToString();
    }

    [Test]
    public async Task TheSameShellAnswersThroughTheAdoptedCopy()
    {
        // Arrange: a shell, its pty copied for the handoff and the original closed
        // The default environment, as a pane gets: on macOS the child starts as the spawn helper (this test app's
        // host), which needs DOTNET_ROOT to find the runtime (Support/MacSpawnHelper.cs).
        var env = Pty.Pty.DefaultEnvironment();
        env["PS1"] = "$ ";
        env["ENV"] = "/dev/null";
        var first = PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions { Program = "/bin/sh", Arguments = ["sh"], Environment = env }));
        int pid = first.ProcessId;
        int fd = first.DuplicateForHandoff();
        first.Dispose();

        // Act
        using var adopted = Pty.Pty.Adopt(fd, pid);
        adopted.Write("echo pid=$$\r"u8);
        string output = await ReadUntil(adopted, $"pid={pid}");

        // Assert
        await Assert.That(adopted.ProcessId).IsEqualTo(pid);
        await Assert.That(output).Contains($"pid={pid}");
        await Assert.That(adopted.TryGetExitCode(out _)).IsFalse();
        adopted.Hangup();
    }

    [Test]
    public async Task ADescriptorThatIsNoPtyOrAProcessThatIsNoChildIsRefused()
    {
        // Arrange
        string file = Path.GetTempFileName();
        try
        {
            using var stream = File.OpenRead(file);
            int fd = (int)stream.SafeFileHandle.DangerousGetHandle();
            var pty = PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions { Program = "/bin/sh", Arguments = ["sh", "-c", "exec sleep 30"] }));
            int ptyFd = pty.DuplicateForHandoff();

            // Act
            var notPty = Assert.Throws<IOException>(() => Pty.Pty.Adopt(fd, pty.ProcessId));
            var notChild = Assert.Throws<IOException>(() => Pty.Pty.Adopt(ptyFd, 1));

            // Assert
            await Assert.That(notPty!.Message).Contains("isn't a pseudo-terminal");
            await Assert.That(notChild!.Message).Contains("isn't a child");
            Pty.Pty.HangupProcess(0, ptyFd);
            pty.Hangup();
            pty.Dispose();
        }
        finally { File.Delete(file); }
    }
}
