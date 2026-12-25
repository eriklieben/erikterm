using System.Diagnostics;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>
/// On Windows erikterm's own review runs under the pane's cmd.exe, so the pane has to tell which process that is
/// (ErikTerm.Pty/WindowsProcessTree.cs, OwnTool and OwnToolMemory): the first erikterm that cmd.exe started,
/// remembered once, and nothing that turns up under it later. The rule takes the facts as arguments, so it is
/// tested on every system; the last test asks a real Windows for them.
/// </summary>
public class OwnReviewOnWindowsTests
{
    private const string Self = @"C:\Apps\erikterm\erikterm.exe";
    private const string ReviewLine = "\"" + Self + "\" review --base main";

    /// <summary>The pane's cmd.exe in every case: process 100, created at 40.</summary>
    private const int Root = 100;
    private const long RootCreated = 40;

    /// <summary>"200@50" (a child of the pane's process running erikterm), "200@50:other.exe", "200@50^101" (another parent).</summary>
    private static List<StartedProcess> Processes(string spec)
    {
        var list = new List<StartedProcess>();
        foreach (string part in spec.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string rest = part;
            int parent = Root;
            string? image = Self;
            int caret = rest.IndexOf('^');
            if (caret >= 0) { parent = int.Parse(rest[(caret + 1)..]); rest = rest[..caret]; }
            int colon = rest.IndexOf(':');
            if (colon >= 0) { image = rest[(colon + 1)..] is "?" ? null : @"C:\Windows\" + rest[(colon + 1)..]; rest = rest[..colon]; }
            string[] idAndTime = rest.Split('@');
            list.Add(new StartedProcess(int.Parse(idAndTime[0]), new ProcessOrigin(parent, long.Parse(idAndTime[1]), image)));
        }
        return list;
    }

    [Test]
    [Arguments("200@50", 200, 50L)]                          // the one program cmd.exe started
    [Arguments("200@50 300@90", 200, 50L)]                   // a second one that appeared under it later
    [Arguments("300@90 200@50", 200, 50L)]                   // ... in whatever order the list has them
    [Arguments("300@90 400@70 200@50 500@51", 200, 50L)]     // ... or several
    [Arguments("200@40", 200, 40L)]                          // created in the same clock tick as cmd.exe itself
    [Arguments("150@45:conhost.exe 200@50", 200, 50L)]       // an earlier child that is another program doesn't count
    [Arguments("150@45:? 200@50", 200, 50L)]                 // ... nor one the system wouldn't name
    [Arguments("150@30 200@50", 200, 50L)]                   // older than cmd.exe: its parent id is an earlier owner's
    [Arguments("150@45^101 200@50", 200, 50L)]               // started by another process
    [Arguments("100@40 200@50", 200, 50L)]                   // the pane's own process is not its own child
    [Arguments("200@50 200@50", 200, 50L)]                   // the same process listed twice is still one
    public async Task TheToolIsTheFirstEriktermThePanesProcessStarted(string processes, int pid, long created)
    {
        // Arrange
        var list = Processes(processes);

        // Act
        var first = OwnTool.First(list, Root, RootCreated, Self);

        // Assert
        await Assert.That(first).IsEqualTo(new ProcessIdentity(pid, created));
    }

    [Test]
    [Arguments("")]                                  // cmd.exe has started nothing yet
    [Arguments("150@45:conhost.exe")]                // nothing that runs erikterm
    [Arguments("150@45^101")]                        // nothing the pane's process started
    [Arguments("200@50 300@50")]                     // two created at the same moment: no telling which was first
    [Arguments("200@50 300@50 400@90")]
    public async Task WithNoFirstOneThereIsNoTool(string processes)
    {
        // Arrange
        var list = Processes(processes);

        // Act
        var first = OwnTool.First(list, Root, RootCreated, Self);

        // Assert
        await Assert.That(first).IsNull();
    }

    [Test]
    public async Task WithoutThePanesProcessOrEriktermsOwnPathThereIsNoTool()
    {
        // Arrange
        var list = Processes("200@50");

        // Act
        var noRoot = OwnTool.First(list, 0, RootCreated, Self);
        var noCreationTime = OwnTool.First(list, Root, 0, Self);
        var noSelf = OwnTool.First(list, Root, RootCreated, null);

        // Assert
        await Assert.That(noRoot).IsNull();
        await Assert.That(noCreationTime).IsNull();
        await Assert.That(noSelf).IsNull();
    }

    [Test]
    [Arguments(200, 200, 50L, 100, true)]     // the remembered process, as the system describes it now
    [Arguments(300, 300, 90L, 100, false)]    // another process under the same cmd.exe
    [Arguments(200, 200, 90L, 100, false)]    // the same id, created later: the id went to another process
    [Arguments(200, 200, 50L, 101, false)]    // no longer the pane's process's child
    [Arguments(0, 200, 50L, 100, false)]      // a caller the system couldn't name
    public async Task OnlyTheRememberedProcessIsTheTool(int pid, int describedPid, long describedCreated, int describedParent, bool expected)
    {
        // Arrange: remembered as process 200, created at 50
        var remembered = new ProcessIdentity(200, 50);
        ProcessOrigin? now = pid == describedPid ? new ProcessOrigin(describedParent, describedCreated, Self) : null;

        // Act
        bool same = OwnTool.Is(remembered, pid, now, Root);

        // Assert
        await Assert.That(same).IsEqualTo(expected);
    }

    [Test]
    public async Task AProcessThatIsGoneOrWasNeverRememberedIsNotTheTool()
    {
        // Arrange
        var remembered = new ProcessIdentity(200, 50);
        var origin = new ProcessOrigin(Root, 50, Self);

        // Act
        bool gone = OwnTool.Is(remembered, 200, null, Root);
        bool nothingRemembered = OwnTool.Is(null, 200, origin, Root);
        bool noRoot = OwnTool.Is(remembered, 200, new ProcessOrigin(0, 50, Self), 0);

        // Assert
        await Assert.That(gone).IsFalse();
        await Assert.That(nothingRemembered).IsFalse();
        await Assert.That(noRoot).IsFalse();
    }

    [Test]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" review --base main", true)]
    [Arguments(@"""C:\Program Files\erikterm\erikterm.exe""  review", true)]     // as cmd's start writes it, with two spaces
    [Arguments(@"C:\Apps\erikterm\erikterm.exe review", true)]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" ""review"" 12", true)]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" cli send-to-agent --pane-id 1 hello", false)]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" cli review", false)]          // the word has to come first
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" reviewer", false)]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" Review", false)]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" --review", false)]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe""", false)]                     // erikterm itself, no tool
    [Arguments(@"C:\Apps\review", false)]                                        // a program of that name is not the argument
    [Arguments("", false)]
    [Arguments(null, false)]                                                     // the system wouldn't give it
    public async Task TheToolsCommandLineStartsWithTheWordThePaneWasOpenedFor(string? commandLine, bool expected)
    {
        // Act
        bool runs = OwnTool.Runs(commandLine, "review");

        // Assert
        await Assert.That(runs).IsEqualTo(expected);
    }

    [Test]
    public async Task APaneOpenedWithoutAToolWordHasNoToolToRun()
    {
        // Act
        bool empty = OwnTool.Runs(ReviewLine, "");
        bool none = OwnTool.Runs(ReviewLine, null);

        // Assert
        await Assert.That(empty).IsFalse();
        await Assert.That(none).IsFalse();
    }

    /// <summary>A system made of a list of processes and their command lines, which a test changes between looks.</summary>
    private sealed class FakeSystem
    {
        public List<StartedProcess> Running = [];
        public Dictionary<int, string?> CommandLines = [];
        public int Lists;

        public OwnToolMemory Pane(string? verb = "review") => new(Root, RootCreated, Self, verb,
            _ => { Lists++; return Running; },
            pid => Running.Where(p => p.Pid == pid).Select(p => (ProcessOrigin?)p.Origin).FirstOrDefault(),
            pid => CommandLines.GetValueOrDefault(pid));
    }

    [Test]
    public async Task TheFirstOneSeenStaysTheToolWhateverAppearsLater()
    {
        // Arrange: the pane sees its review start
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = ReviewLine } };
        var pane = system.Pane();
        pane.Look();

        // Act: a second erikterm appears under the same cmd.exe, also as a review
        system.Running = Processes("200@50 300@90");
        system.CommandLines[300] = ReviewLine;
        bool first = pane.Is(200);
        bool second = pane.Is(300);

        // Assert
        await Assert.That(first).IsTrue();
        await Assert.That(second).IsFalse();
        await Assert.That(pane.Settled).IsTrue();
    }

    [Test]
    public async Task OnceTheToolHasEndedNothingElseUnderThatCmdBecomesIt()
    {
        // Arrange: the review was seen, then ended while its cmd.exe is still there
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = ReviewLine } };
        var pane = system.Pane();
        pane.Look();
        system.Running = Processes("300@90");
        system.CommandLines = new() { [300] = ReviewLine };

        // Act
        bool later = pane.Is(300);
        bool ended = pane.Is(200);

        // Assert: the only erikterm under the cmd.exe now is not the one that was remembered
        await Assert.That(later).IsFalse();
        await Assert.That(ended).IsFalse();
        await Assert.That(pane.Look()).IsEqualTo(new ProcessIdentity(200, 50));
    }

    [Test]
    public async Task AnotherProcessWithTheToolsIdLaterIsNotTheTool()
    {
        // Arrange: the review was seen as process 200; it ended and the id went to a new process under the same cmd.exe
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = ReviewLine } };
        var pane = system.Pane();
        pane.Look();
        system.Running = Processes("200@90");

        // Act
        bool reused = pane.Is(200);

        // Assert
        await Assert.That(reused).IsFalse();
    }

    [Test]
    public async Task ACallerThatComesBeforeTheToolWasSeenIsJudgedByTheSameRule()
    {
        // Arrange: nothing looked yet; the review and a later process both run
        var system = new FakeSystem { Running = Processes("300@90 200@50"), CommandLines = { [200] = ReviewLine, [300] = ReviewLine } };
        var pane = system.Pane();

        // Act
        bool later = pane.Is(300);
        bool first = pane.Is(200);

        // Assert
        await Assert.That(later).IsFalse();
        await Assert.That(first).IsTrue();
    }

    [Test]
    public async Task BeforeCmdHasStartedAnythingThereIsNoToolAndTheNextLookFindsIt()
    {
        // Arrange
        var system = new FakeSystem();
        var pane = system.Pane();

        // Act
        var nothing = pane.Look();
        bool settledEarly = pane.Settled;
        system.Running = Processes("200@50");
        system.CommandLines[200] = ReviewLine;
        var found = pane.Look();

        // Assert
        await Assert.That(nothing).IsNull();
        await Assert.That(settledEarly).IsFalse();
        await Assert.That(found).IsEqualTo(new ProcessIdentity(200, 50));
        await Assert.That(pane.Settled).IsTrue();
    }

    [Test]
    public async Task OnceTheToolIsKnownTheProcessListIsNotTakenAgain()
    {
        // Arrange
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = ReviewLine } };
        var pane = system.Pane();

        // Act
        pane.Look();
        pane.Look();
        pane.Is(200);
        pane.Is(300);

        // Assert
        await Assert.That(system.Lists).IsEqualTo(1);
    }

    [Test]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" cli send-to-agent --pane-id 1 hello")]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe"" settings")]
    [Arguments(@"""C:\Apps\erikterm\erikterm.exe""")]
    public async Task AFirstProcessThatWasNotStartedAsTheReviewIsNotTheReview(string commandLine)
    {
        // Arrange
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = commandLine } };
        var pane = system.Pane();

        // Act
        bool own = pane.Is(200);

        // Assert: remembered as the first process, and refused for what it runs
        await Assert.That(own).IsFalse();
        await Assert.That(pane.Settled).IsTrue();
    }

    [Test]
    public async Task WhatTheCommandLineSaidWhenFirstReadIsWhatCounts()
    {
        // Arrange: first read while it starts another tool
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = "\"" + Self + "\" cli list" } };
        var pane = system.Pane();
        pane.Look();

        // Act: the same process shows another command line later
        system.CommandLines[200] = ReviewLine;
        bool own = pane.Is(200);

        // Assert
        await Assert.That(own).IsFalse();
    }

    [Test]
    public async Task UntilTheCommandLineCanBeReadTheToolIsRefusedAndThenItIsReadAgain()
    {
        // Arrange: the process is there, the system doesn't give its command line yet
        var system = new FakeSystem { Running = Processes("200@50") };
        var pane = system.Pane();

        // Act
        bool unread = pane.Is(200);
        bool settledUnread = pane.Settled;
        system.CommandLines[200] = ReviewLine;
        bool read = pane.Is(200);

        // Assert
        await Assert.That(unread).IsFalse();
        await Assert.That(settledUnread).IsFalse();
        await Assert.That(read).IsTrue();
    }

    [Test]
    public async Task ACommandLineReadFromAProcessThatIsNoLongerTheToolDoesNotCount()
    {
        // Arrange: the tool was seen without a command line; then it ended and its id went to another process, a review
        var system = new FakeSystem { Running = Processes("200@50") };
        var pane = system.Pane();
        pane.Look();
        system.Running = Processes("200@90");
        system.CommandLines[200] = ReviewLine;

        // Act
        bool own = pane.Is(200);

        // Assert: the line belongs to the later process, so nothing was learned about the tool
        await Assert.That(own).IsFalse();
        await Assert.That(pane.Settled).IsFalse();
    }

    [Test]
    public async Task APaneThatWasNotOpenedForTheReviewHasNoReview()
    {
        // Arrange: a pane opened for erikterm's settings, whose first program is the settings tool
        var system = new FakeSystem { Running = Processes("200@50"), CommandLines = { [200] = "\"" + Self + "\" settings" } };

        // Act
        bool settings = system.Pane(verb: "settings").Is(200);
        bool asReview = system.Pane(verb: "review").Is(200);

        // Assert
        await Assert.That(settings).IsTrue();
        await Assert.That(asReview).IsFalse();
    }

    [Test]
    [RunOn(OS.Windows)]
    public async Task OnWindowsTheSystemListsWhatACmdStartedAndTheEarliestIsTheFirstOneItStarted()
    {
        // Arrange: a cmd.exe that starts two programs one after the other, as a pane's cmd.exe starts its one, and
        // waits. The two are told apart by /q on the second one's command line.
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var parent = Process.Start(new ProcessStartInfo(cmd,
            "/d /s /c \"start \"\" /b cmd.exe /d /c pause & start \"\" /b cmd.exe /d /q /c pause & pause\"")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true, UseShellExecute = false,
        })!;
        try
        {
#pragma warning disable CA1416 // Windows only, as the attribute says
            var own = WindowsProcesses.Origin(parent.Id);
            string? image = own?.Image;
            List<StartedProcess> started = [];
            bool both = await Eventually.True(() =>
            {
                started = WindowsProcesses.StartedBy(parent.Id);
                return started.Count(p => string.Equals(p.Origin.Image, image, StringComparison.OrdinalIgnoreCase)) == 2;
            });

            // Act
            var first = OwnTool.First(started, parent.Id, own?.Created ?? 0, image);
            string? firstLine = first is { } f ? WindowsProcesses.CommandLine(f.Pid) : null;
            var later = started.Where(p => p.Pid != first?.Pid && string.Equals(p.Origin.Image, image, StringComparison.OrdinalIgnoreCase)).ToList();
            string? laterLine = later.Count == 1 ? WindowsProcesses.CommandLine(later[0].Pid) : null;
            var none = WindowsProcesses.StartedBy(0);
            bool firstIsIt = first is { } it && OwnTool.Is(first, it.Pid, WindowsProcesses.Origin(it.Pid), parent.Id);
            bool laterIsIt = later.Count == 1 && OwnTool.Is(first, later[0].Pid, WindowsProcesses.Origin(later[0].Pid), parent.Id);
#pragma warning restore CA1416

            // Assert
            await Assert.That(own).IsNotNull();
            await Assert.That(both).IsTrue();
            await Assert.That(started.All(p => p.Origin.Parent == parent.Id)).IsTrue();
            await Assert.That(first).IsNotNull();
            await Assert.That(later.Count).IsEqualTo(1);
            await Assert.That(later[0].Origin.Created).IsGreaterThan(first!.Value.Created);
            await Assert.That(firstLine).IsNotNull();
            await Assert.That(firstLine!).DoesNotContain("/q");
            await Assert.That(laterLine).IsNotNull();
            await Assert.That(laterLine!).Contains("/q");
            await Assert.That(firstIsIt).IsTrue();
            await Assert.That(laterIsIt).IsFalse();
            await Assert.That(none.Count).IsEqualTo(0);
        }
        finally
        {
            parent.Kill(entireProcessTree: true);
        }
    }
}
