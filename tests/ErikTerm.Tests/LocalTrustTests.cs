using System.Collections;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using ErikTerm.App.Agents;
using ErikTerm.App.Cli;
using ErikTerm.App.Compare;
using ErikTerm.App.Host;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Prompt;
using ErikTerm.App.Ui;
using ErikTerm.App.Vim;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Pty;
using ErikTerm.Ui.Recording;

namespace ErikTerm.Tests;

/// <summary>
/// Which caller counts as the review erikterm started itself (WindowFeatures/WindowPaneAccess.cs): the very process,
/// never one that only looks like it.
/// </summary>
public class ReviewTrustRulesTests
{
    [Test]
    [Arguments(100, 100, true, 100, 20L, true)]    // the process erikterm started, connecting after it started
    [Arguments(100, 100, true, 200, 20L, false)]   // another process, whatever it runs
    [Arguments(100, 100, true, 0, 20L, false)]     // a caller the system couldn't name
    [Arguments(100, 100, true, 100, 5L, false)]    // a connection from before the review started: an earlier process with that id
    [Arguments(100, 100, true, 100, 10L, false)]   // ... or from the very moment it started
    [Arguments(100, 100, false, 100, 20L, false)]  // the review has ended: its id may belong to another process by now
    [Arguments(100, 300, true, 100, 20L, false)]   // another program runs in the pane now
    [Arguments(0, 0, true, 0, 20L, false)]         // no process id to go by
    public async Task OnlyTheVeryProcessEriktermStartedIsItsReview(int started, int paneProcess, bool running, int peer, long connectedAt, bool expected)
    {
        // Arrange
        var launch = new ReviewLaunch(started, StartedAt: 10);

        // Act
        bool own = PaneAccessRules.IsOwnReview(launch, paneProcess, running, peer, connectedAt);

        // Assert
        await Assert.That(own).IsEqualTo(expected);
    }

    [Test]
    [Arguments(100, 100, true, 200, 20L, true)]    // Windows: the pane's cmd.exe (100) runs the review (200)
    [Arguments(100, 100, false, 200, 20L, false)]  // the pane's cmd.exe has ended
    [Arguments(100, 300, true, 200, 20L, false)]   // another program runs in the pane now
    [Arguments(100, 100, true, 200, 5L, false)]    // a connection from before the review started
    [Arguments(100, 100, true, 0, 20L, false)]     // a caller the system couldn't name
    public async Task TheProgramThePanesCmdRunsIsItsReviewToo(int started, int paneProcess, bool running, int peer, long connectedAt, bool expected)
    {
        // Arrange
        var launch = new ReviewLaunch(started, StartedAt: 10);

        // Act
        bool own = PaneAccessRules.IsOwnReview(launch, paneProcess, running, peer, connectedAt, peerIsItsTool: true);

        // Assert
        await Assert.That(own).IsEqualTo(expected);
    }

    [Test]
    [Arguments(100, 50L, @"C:\Apps\erikterm\erikterm.exe", true)]    // started by the pane's process, after it, erikterm itself
    [Arguments(100, 50L, @"c:\apps\ERIKTERM\erikterm.exe", true)]    // Windows paths compare without case
    [Arguments(100, 40L, @"C:\Apps\erikterm\erikterm.exe", true)]    // created in the same clock tick as the pane's process
    [Arguments(101, 50L, @"C:\Apps\erikterm\erikterm.exe", false)]   // started by another process
    [Arguments(100, 30L, @"C:\Apps\erikterm\erikterm.exe", false)]   // older than the pane's process: its parent id is an earlier owner's
    [Arguments(100, 50L, @"C:\Temp\erikterm.exe", false)]              // another program of that name
    [Arguments(100, 50L, null, false)]                                    // the system wouldn't say what it runs
    public async Task OnWindowsTheToolIsWhatThePanesProcessStartedFromEriktermsOwnExecutable(int parent, long created, string? image, bool expected)
    {
        // Arrange: the pane's process is 100, created at 40
        var origin = new ProcessOrigin(parent, created, image);

        // Act
        bool tool = origin.IsToolOf(root: 100, rootCreated: 40, self: @"C:\Apps\erikterm\erikterm.exe");

        // Assert
        await Assert.That(tool).IsEqualTo(expected);
    }

    [Test]
    public async Task WithoutThePanesProcessOrEriktermsOwnPathNothingIsItsTool()
    {
        // Arrange
        var origin = new ProcessOrigin(Parent: 100, Created: 50, Image: "erikterm.exe");

        // Act
        bool noRoot = origin.IsToolOf(root: 0, rootCreated: 40, self: "erikterm.exe");
        bool noCreationTime = origin.IsToolOf(root: 100, rootCreated: 0, self: "erikterm.exe");
        bool noSelf = origin.IsToolOf(root: 100, rootCreated: 40, self: null);

        // Assert
        await Assert.That(noRoot).IsFalse();
        await Assert.That(noCreationTime).IsFalse();
        await Assert.That(noSelf).IsFalse();
    }

    [Test]
    [RunOn(OS.Windows)]
    public async Task OnWindowsTheSystemNamesWhoStartedAProcessWhenAndWhatItRuns()
    {
        // Arrange: a child of this process that stays for a moment
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c pause")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true, UseShellExecute = false,
        })!;
        try
        {
            // Act
#pragma warning disable CA1416 // Windows only, as the attribute says
            var own = WindowsProcesses.Origin(Environment.ProcessId);
            var started = WindowsProcesses.Origin(child.Id);
            var none = WindowsProcesses.Origin(0);
#pragma warning restore CA1416

            // Assert
            await Assert.That(own).IsNotNull();
            await Assert.That(started).IsNotNull();
            await Assert.That(started!.Value.Parent).IsEqualTo(Environment.ProcessId);
            await Assert.That(started.Value.Created).IsGreaterThanOrEqualTo(own!.Value.Created);
            await Assert.That(Path.GetFileName(started.Value.Image)).IsEqualTo("cmd.exe");
            await Assert.That(started.Value.IsToolOf(Environment.ProcessId, own.Value.Created, started.Value.Image)).IsTrue();
            await Assert.That(none).IsNull();
        }
        finally
        {
            child.Kill();
        }
    }

    [Test]
    public async Task APaneThatErikTermDidNotStartAReviewInHasNone()
    {
        // Act
        bool own = PaneAccessRules.IsOwnReview(null, paneProcess: 100, running: true, peer: 100, connectedAt: 20);

        // Assert
        await Assert.That(own).IsFalse();
    }

    [Test]
    [Arguments(new[] { "/opt/erikterm", "review" }, "/opt/erikterm", true)]
    [Arguments(new[] { "/opt/erikterm", "review", "--pick-base" }, "/opt/erikterm", true)]
    [Arguments(new[] { "/opt/erikterm", "settings" }, "/opt/erikterm", false)]   // another of erikterm's tools
    [Arguments(new[] { "/tmp/erikterm", "review" }, "/opt/erikterm", false)]     // another program of that name
    [Arguments(new[] { "/opt/erikterm" }, "/opt/erikterm", false)]
    [Arguments(new[] { "/opt/erikterm", "review" }, null, false)]                // erikterm doesn't know its own path
    public async Task OnlyEriktermsOwnExecutableWithReviewStartsItsReview(string[] argv, string? self, bool expected)
    {
        // Act
        bool review = PaneAccessRules.StartsOwnReview(argv, self);

        // Assert
        await Assert.That(review).IsEqualTo(expected);
    }

    [Test]
    public async Task SendingCommentsWaitsForTheQuestionAndOtherRequestsDoNot()
    {
        // Act
        var send = ReviewCommentHost.TimeoutFor(new IpcRequest { Command = "send-to-agent" });
        var list = ReviewCommentHost.TimeoutFor(new IpcRequest { Command = "list" });

        // Assert: a review that is asked about must still be there when the user answers.
        await Assert.That(send).IsGreaterThan(TimeSpan.FromMilliseconds(WindowPaneAccess.AskMs));
        await Assert.That(list).IsEqualTo(TimeSpan.FromSeconds(5));
    }
}

/// <summary>
/// remote_control = "ask" and the review, with real panes: the review erikterm opens sends comments to an agent without
/// the question; anything else that runs <c>erikterm review</c> is asked about like any other program.
/// </summary>
[RunOn(OS.Linux | OS.MacOS)]
[NotInParallel(Isolation.Processes)]
public class ReviewTrustTests
{
    private sealed record Rig(FakeFeatureWindow Window, WindowLaunches Launches, WindowPaneAccess Access, InfoBar Bar) : IDisposable
    {
        /// <summary>The pane an agent would run in: the one comments are sent to.</summary>
        public Pane Agent => Window.Layout.LeafList[0];

        /// <summary>What IpcRequests.IdentifyCaller decides for <paramref name="r"/>, over this window's panes.</summary>
        public IpcRequest Identified(IpcRequest r)
        {
            r.FromReview = IpcRequests.IsFromOwnReview(r, (pid, at) => Window.Tabs.Items.SelectMany(t => t.Layout.LeafList).Any(p => p.IsOwnReview(pid, at)));
            return r;
        }

        /// <summary>send-to-agent as the server hands it on: from process <paramref name="pid"/>, on a connection accepted now.</summary>
        public IpcRequest Send(int pid, int? fromPane = null) => Identified(new IpcRequest
        {
            Command = "send-to-agent", PaneId = Agent.Id, Text = "please fix a.cs:3", Submit = true,
            FromPid = pid, FromPaneId = fromPane, FromName = "erikterm", ConnectedAt = Stopwatch.GetTimestamp(),
        });

        public void Dispose() => Window.Dispose();
    }

    private static Rig New()
    {
        var window = new FakeFeatureWindow(new Settings()); // remote_control = "ask", the default
        var bar = new InfoBar();
        return new Rig(window, new WindowLaunches(window, window, null!), new WindowPaneAccess(window, bar, new PaneAccessPolicy()), bar);
    }

    private static string[] ReviewCommand => [Environment.ProcessPath!, "review"];

    [Test]
    public async Task TheReviewEriktermOpenedSendsToAnAgentWithoutAsking()
    {
        // Arrange
        using var rig = New();
        var review = rig.Launches.SpawnToolTab(ReviewCommand, "/src", "Couldn't open the compare")!.Focused;
        int runs = 0;

        // Act
        var response = rig.Access.Check(rig.Send(review.Pty.ProcessId), rig.Agent, PaneAccessKind.Type, () => { runs++; return IpcResponse.Success(); });

        // Assert
        await Assert.That(response.Later).IsNull();
        await Assert.That(runs).IsEqualTo(1);
        await Assert.That(rig.Bar.Current).IsNull();
    }

    [Test]
    public async Task AProgramThatRunsEriktermReviewItselfIsAskedLikeAnyOther()
    {
        // Arrange: the same command line, but started in a pane by its program (typed at a prompt, `erikterm cli spawn`),
        // not opened by erikterm.
        using var rig = New();
        var pane = rig.Window.SpawnPane(ReviewCommand, "/src", rig.Window.ContentBounds());
        int runs = 0;

        // Act
        var response = rig.Access.Check(rig.Send(pane.Pty.ProcessId, fromPane: pane.Id), rig.Agent, PaneAccessKind.Type, () => { runs++; return IpcResponse.Success(); });

        // Assert
        await Assert.That(response.Later).IsNotNull();
        await Assert.That(runs).IsEqualTo(0);
        await Assert.That(rig.Bar.Current!.Text).Contains("wants to type into");
        await Assert.That(rig.Bar.Current!.Detail).IsEqualTo("“please fix a.cs:3”");
    }

    [Test]
    public async Task AnotherProcessIsNotTheReviewEvenWhileOneIsOpen()
    {
        // Arrange: erikterm's review is open; the request comes from some other process.
        using var rig = New();
        rig.Launches.SpawnToolTab(ReviewCommand, "/src", "Couldn't open the compare");
        int runs = 0;

        // Act
        var response = rig.Access.Check(rig.Send(Environment.ProcessId), rig.Agent, PaneAccessKind.Type, () => { runs++; return IpcResponse.Success(); });

        // Assert
        await Assert.That(response.Later).IsNotNull();
        await Assert.That(runs).IsEqualTo(0);
    }

    [Test]
    public async Task AConnectionFromBeforeTheReviewStartedIsNotIts()
    {
        // Arrange: a connection accepted first, the review started after it (a process id can come round again).
        using var rig = New();
        long connected = Stopwatch.GetTimestamp();
        var review = rig.Launches.SpawnToolTab(ReviewCommand, "/src", "Couldn't open the compare")!.Focused;

        // Act
        bool before = review.IsOwnReview(review.Pty.ProcessId, connected);
        bool after = review.IsOwnReview(review.Pty.ProcessId, Stopwatch.GetTimestamp());

        // Assert
        await Assert.That(before).IsFalse();
        await Assert.That(after).IsTrue();
    }

    [Test]
    public async Task OtherToolsAndOtherProgramsAreNotMarkedAsTheReview()
    {
        // Arrange
        using var rig = New();

        // Act
        var review = rig.Launches.SpawnToolTab([Environment.ProcessPath!, "review", "--pick-base"], "/src", "x")!.Focused;
        var settings = rig.Launches.SpawnToolTab([Environment.ProcessPath!, "settings"], "/src", "x")!.Focused;
        var lookalike = rig.Launches.SpawnToolTab(["erikterm", "review"], "/src", "x")!.Focused;

        // Assert
        await Assert.That(review.OwnReview?.ProcessId).IsEqualTo(review.Pty.ProcessId);
        await Assert.That(settings.OwnReview).IsNull();
        await Assert.That(lookalike.OwnReview).IsNull();
    }

    [Test]
    public async Task AProgramThatReplacesTheReviewInItsPaneIsNotTheReview()
    {
        // Arrange: tmux's respawn-pane -k puts another program in the review's pane.
        using var rig = New();
        var review = rig.Launches.SpawnToolTab(ReviewCommand, "/src", "Couldn't open the compare")!.Focused;
        var other = PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions { Program = "/bin/sh", Arguments = ["sh", "-c", "exec sleep 60"], Columns = 40, Rows = 6 }));

        // Act
        review.Respawn(other, new Lock(), () => { });
        bool own = review.IsOwnReview(review.Pty.ProcessId, Stopwatch.GetTimestamp());

        // Assert
        await Assert.That(review.OwnReview).IsNull();
        await Assert.That(own).IsFalse();
    }

    [Test]
    public async Task AReviewThatHasEndedIsNoLongerTrusted()
    {
        // Arrange
        using var rig = New();
        var review = rig.Launches.SpawnToolTab(ReviewCommand, "/src", "Couldn't open the compare")!.Focused;
        int pid = review.Pty.ProcessId;
        bool running = review.IsOwnReview(pid, Stopwatch.GetTimestamp());

        // Act: the program ends; nothing has told the pane yet (its reader would), so the pty is asked.
        review.Pty.Hangup();
        bool ended = await Eventually.True(() => !review.IsOwnReview(pid, Stopwatch.GetTimestamp()));

        // Assert
        await Assert.That(running).IsTrue();
        await Assert.That(ended).IsTrue();
    }
}

/// <summary>
/// Without XDG_RUNTIME_DIR erikterm's folder is in the shared temp directory, where another user can make the name
/// first. What looks there trusts only a folder, or a socket, that is the user's own: the exports vim mode writes, a
/// single-instance launch, and the prompt asking its service.
/// </summary>
[RunOn(OS.Linux)]
[NotInParallel(Isolation.Sockets)]
public class SharedTempFolderTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = ShortTemp.Path("et-shared-");

        public Folder() => Directory.CreateDirectory(Path);

        public string In(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private static Socket Listen(string path)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        return listener;
    }

    /// <summary>A file last written <paramref name="hoursAgo"/> hours before <see cref="Now"/>.</summary>
    private static string Aged(string path, double hoursAgo)
    {
        File.WriteAllText(path, "text");
        File.SetLastWriteTimeUtc(path, Now.AddHours(-hoursAgo));
        return path;
    }

    // ---- Exports ----------------------------------------------------------------------------------

    [Test]
    public async Task ExportsGoToAPrivateFolderAndOldOnesAreRemoved()
    {
        // Arrange
        using var root = new Folder();
        string ipc = root.In("erikterm");
        string exports = Directory.CreateDirectory(System.IO.Path.Combine(ipc, "exports")).FullName;
        UnixModes.Set(ipc, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        UnixModes.Set(exports, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string old = Aged(System.IO.Path.Combine(exports, "output-1.txt"), hoursAgo: 7);
        string recent = Aged(System.IO.Path.Combine(exports, "output-2.txt"), hoursAgo: 1);

        // Act
        string dir = VimFiles.ExportDirectory(ipc, Now);

        // Assert
        await Assert.That(dir).IsEqualTo(exports);
        await Assert.That(File.Exists(old)).IsFalse();
        await Assert.That(File.Exists(recent)).IsTrue();
    }

    [Test]
    public async Task AFreshExportFolderIsMadeForTheUserAlone()
    {
        // Arrange
        using var root = new Folder();

        // Act
        string dir = VimFiles.ExportDirectory(root.In("erikterm"), Now);

        // Assert
        await Assert.That(UnixModes.Of(dir)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await Assert.That(UnixModes.Of(root.In("erikterm"))).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Test]
    public async Task AnExportFolderThatIsALinkIsRefusedAndNothingBehindItIsDeleted()
    {
        // Arrange: "exports" made first by someone else, as a link to a folder of the user's with old text files in it.
        using var root = new Folder();
        string documents = Directory.CreateDirectory(root.In("documents")).FullName;
        string notes = Aged(System.IO.Path.Combine(documents, "notes.txt"), hoursAgo: 48);
        string ipc = root.In("erikterm");
        IpcPaths.EnsureDirectory(ipc);
        File.CreateSymbolicLink(System.IO.Path.Combine(ipc, "exports"), documents);

        // Act
        var export = () => VimFiles.ExportDirectory(ipc, Now);

        // Assert
        await Assert.That(export).ThrowsExactly<IOException>();
        await Assert.That(File.Exists(notes)).IsTrue();
    }

    [Test]
    public async Task AnExportFolderOthersCanWriteToIsRefusedAndNothingInItIsDeleted()
    {
        // Arrange: the folder above "exports" is open to everyone, as one somebody else made would be.
        using var root = new Folder();
        string ipc = Directory.CreateDirectory(root.In("erikterm")).FullName;
        UnixModes.Set(ipc, (UnixFileMode)0x1FF);
        string exports = Directory.CreateDirectory(System.IO.Path.Combine(ipc, "exports")).FullName;
        string old = Aged(System.IO.Path.Combine(exports, "output-1.txt"), hoursAgo: 48);

        // Act
        var export = () => VimFiles.ExportDirectory(ipc, Now);

        // Assert
        await Assert.That(export).ThrowsExactly<IOException>();
        await Assert.That(File.Exists(old)).IsTrue();
    }

    // ---- A single-instance launch -----------------------------------------------------------------

    [Test]
    public async Task ALaunchFindsTheInstancesInThePrivateFolder()
    {
        // Arrange
        using var root = new Folder();
        string dir = root.In("erikterm");
        IpcPaths.EnsureDirectory(dir);
        string first = IpcPaths.SocketFor(dir, 1), second = IpcPaths.SocketFor(dir, 2);
        using var a = Listen(first);
        using var b = Listen(second);
        IpcPaths.WriteMarker(dir, second);

        // Act
        var sockets = IpcPaths.LiveSockets(dir);

        // Assert: the last-focused one first.
        await Assert.That(sockets).IsEquivalentTo([second, first], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ALaunchTrustsNothingInAFolderOthersCanWriteTo()
    {
        // Arrange: a listening socket and a marker naming it, in a folder open to everyone.
        using var root = new Folder();
        string dir = Directory.CreateDirectory(root.In("erikterm")).FullName;
        UnixModes.Set(dir, (UnixFileMode)0x1FF);
        string socket = IpcPaths.SocketFor(dir, 1);
        using var listener = Listen(socket);
        IpcPaths.WriteMarker(dir, socket);

        // Act
        var sockets = IpcPaths.LiveSockets(dir);

        // Assert
        await Assert.That(sockets).IsEmpty();
    }

    [Test]
    public async Task ALaunchTrustsNothingBehindALinkedFolder()
    {
        // Arrange: the folder's name is a link to someone's folder with a listening socket in it.
        using var root = new Folder();
        string elsewhere = root.In("elsewhere");
        IpcPaths.EnsureDirectory(elsewhere);
        using var listener = Listen(IpcPaths.SocketFor(elsewhere, 1));
        string dir = root.In("erikterm");
        File.CreateSymbolicLink(dir, elsewhere);

        // Act
        var sockets = IpcPaths.LiveSockets(dir);

        // Assert
        await Assert.That(sockets).IsEmpty();
    }

    [Test]
    public async Task ALaunchIgnoresAMarkerThatNamesASocketElsewhere()
    {
        // Arrange: our folder, but its marker names a listening socket that isn't one of ours in it.
        using var root = new Folder();
        string dir = root.In("erikterm");
        IpcPaths.EnsureDirectory(dir);
        string elsewhere = root.In("erikterm-1.sock");
        using var listener = Listen(elsewhere);
        IpcPaths.WriteMarker(dir, elsewhere);

        // Act
        var sockets = IpcPaths.LiveSockets(dir);

        // Assert
        await Assert.That(sockets).IsEmpty();
    }

    [Test]
    public async Task ALaunchSkipsALinkWithASocketsName()
    {
        // Arrange: in our folder, a link named like an instance's socket that leads to a listening socket elsewhere.
        using var root = new Folder();
        string dir = root.In("erikterm");
        IpcPaths.EnsureDirectory(dir);
        string elsewhere = root.In("other.sock");
        using var listener = Listen(elsewhere);
        File.CreateSymbolicLink(IpcPaths.SocketFor(dir, 7), elsewhere);

        // Act
        var sockets = IpcPaths.LiveSockets(dir);

        // Assert
        await Assert.That(sockets).IsEmpty();
    }

    // ---- The prompt service -----------------------------------------------------------------------

    private static readonly PromptQuery Query = new() { Shell = "zsh", Cwd = "/", Width = 80 };

    /// <summary>A prompt service stand-in at <paramref name="socket"/> that counts what it is asked.</summary>
    private static IpcServer Service(string socket, Counter asked)
    {
        var server = new IpcServer(socket, r =>
        {
            Interlocked.Increment(ref asked.Count);
            return Task.FromResult(new IpcResponse { Ok = true, RawOutput = "from-the-service\u001f\u001f" });
        });
        server.Start();
        return server;
    }

    private sealed class Counter
    {
        public int Count;
    }

    [Test]
    public async Task ThePromptAsksAServiceSocketOfItsOwn()
    {
        // Arrange
        using var root = new Folder();
        var asked = new Counter();
        string socket = root.In("run", "prompt-1.sock");
        using var service = Service(socket, asked);

        // Act: a prompt waits 100 ms for its answer, which a busy machine can miss the first time.
        string? answer = await Eventually.Value(() => PromptCli.Ask(socket, Query, ownOnly: true), a => a is not null);

        // Assert
        await Assert.That(answer).IsEqualTo("from-the-service\u001f\u001f");
        await Assert.That(asked.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task ThePromptDoesNotAskAServiceSocketThatIsNotItsOwnFile()
    {
        // Arrange: at the service's path, a link somebody made to a socket that answers (and answers in time: asked once
        // directly first, so a slow first answer can't be mistaken for a refusal).
        using var root = new Folder();
        var asked = new Counter();
        string real = root.In("run", "prompt-1.sock");
        using var service = Service(real, asked);
        string planted = root.In("prompt-2.sock");
        File.CreateSymbolicLink(planted, real);
        await Eventually.True(() => PromptCli.Ask(real, Query) is not null);
        int before = asked.Count;

        // Act
        string? answer = PromptCli.Ask(planted, Query, ownOnly: true);
        bool own = IpcPaths.IsSocketOfOurs(planted);

        // Assert: it isn't sent this shell's folder and PATH, and doesn't get to write the prompt.
        await Assert.That(answer).IsNull();
        await Assert.That(asked.Count).IsEqualTo(before);
        await Assert.That(own).IsFalse();
    }

    [Test]
    public async Task PromptPrintDrawsThePromptItselfWhenTheServiceSocketIsNotItsOwn()
    {
        // Arrange
        using var root = new Folder();
        var asked = new Counter();
        using var service = Service(root.In("run", "prompt-1.sock"), asked);
        string planted = root.In("prompt-2.sock");
        File.CreateSymbolicLink(planted, root.In("run", "prompt-1.sock"));
        string config = root.In("erikterm.toml");
        File.WriteAllText(config, "[prompt]\npreset = \"plain\"\nsegments = [\"exit\"]\nglyphs = \"plain\"\n");

        // Act
        string prompt = PromptCli.Print(new PromptQuery { Shell = "zsh", Cwd = "/", Width = 80, Exit = 7 }, local: false, config, _ => null, serve: planted);

        // Assert
        await Assert.That(prompt).Contains("exit 7");
        await Assert.That(prompt).DoesNotContain("from-the-service");
        await Assert.That(asked.Count).IsEqualTo(0);
    }

    [Test]
    public async Task AFileThatIsNotASocketIsNotASocketOfOurs()
    {
        // Arrange
        using var root = new Folder();
        string file = root.In("prompt-1.sock");
        File.WriteAllText(file, "");

        // Act
        bool own = IpcPaths.IsSocketOfOurs(file);
        bool missing = IpcPaths.IsSocketOfOurs(root.In("nothing.sock"));

        // Assert
        await Assert.That(own).IsFalse();
        await Assert.That(missing).IsFalse();
    }

    [Test]
    public async Task TheZshHookAsksTheServiceOnlyThroughASocketTheUserOwns()
    {
        // Act
        string script = PromptInit.Script(PromptShell.Zsh, "/usr/bin/erikterm", "/tmp/erikterm-u/prompt-1.sock");

        // Assert
        await Assert.That(script).Contains("elif __erikterm_prompt_sock_ok \"$__erikterm_prompt_service\"; then");
        await Assert.That(script).Contains("[[ -n $1 && ! -L $1 && -S $1 && -O $1 ]] || return 1");
    }
}

/// <summary>Files erikterm creates outside its own private folders are for the user alone.</summary>
[RunOn(OS.Linux | OS.MacOS)]
public class PrivateFileTests
{
    private const UnixFileMode UserOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode UserOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly CastHeader Header = new() { Width = 80, Height = 24, Timestamp = 1_700_000_000, Title = "make test" };

    [Test]
    public async Task ARecordingIsReadableByTheUserAlone()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("erikterm-cast").FullName;
        string path = Path.Combine(dir, "a.cast");
        try
        {
            // Act
            var recorder = CastRecorder.Create(path, Header);
            recorder.Output("secret\r\n"u8);
            recorder.Stop();

            // Assert
            await Assert.That(UnixModes.Of(path)).IsEqualTo(UserOnlyFile);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task TheRecordingsFolderErikTermMakesIsTheUsersAlone()
    {
        // Arrange
        string root = Directory.CreateTempSubdirectory("erikterm-rec").FullName;
        string folder = Path.Combine(root, "Videos", "erikterm");
        try
        {
            // Act
            RecordingFiles.CreateFolder(folder);

            // Assert
            await Assert.That(UnixModes.Of(folder)).IsEqualTo(UserOnlyFolder);
            await Assert.That(Directory.Exists(Path.Combine(root, "Videos"))).IsTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task ARecordingsFolderThatExistsKeepsItsPermissions()
    {
        // Arrange: a folder the user shares on purpose.
        string root = Directory.CreateTempSubdirectory("erikterm-rec").FullName;
        string folder = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        var shared = UserOnlyFolder | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        UnixModes.Set(folder, shared);
        try
        {
            // Act
            RecordingFiles.CreateFolder(folder);

            // Assert
            await Assert.That(UnixModes.Of(folder)).IsEqualTo(shared);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments("Program.cs", "Program.cs")]
    [Arguments("", "result")]
    public async Task AMergeWorkingCopyIsInAFolderOfItsOwnForTheUserAlone(string name, string expected)
    {
        // Act
        string path = MergeHost.WriteWorkingCopy(name, "<<<<<<< ours\n");
        string dir = Path.GetDirectoryName(path)!;
        try
        {
            // Assert
            await Assert.That(Path.GetFileName(path)).IsEqualTo(expected);
            await Assert.That(File.ReadAllText(path)).IsEqualTo("<<<<<<< ours\n");
            await Assert.That(UnixModes.Of(path)).IsEqualTo(UserOnlyFile);
            await Assert.That(UnixModes.Of(dir)).IsEqualTo(UserOnlyFolder);
            await Assert.That(Directory.EnumerateFileSystemEntries(dir).Count()).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task AnAgentTurnsGitFilesGoIntoAFolderForTheUserAlone()
    {
        // Act
        string first = AgentTurnGit.ScratchDirectory(), second = AgentTurnGit.ScratchDirectory();
        try
        {
            // Assert: each run its own, so one run's index is never another's.
            await Assert.That(UnixModes.Of(first)).IsEqualTo(UserOnlyFolder);
            await Assert.That(second).IsNotEqualTo(first);
        }
        finally
        {
            Directory.Delete(first);
            Directory.Delete(second);
        }
    }
}

/// <summary>
/// The script <c>erikterm ssh</c> runs on the remote host, on a host without <c>mktemp</c>: it never writes to a name in
/// the shared temp directory that was already there.
/// </summary>
[RunOn(OS.Linux | OS.MacOS)]
[NotInParallel(Isolation.Processes)]
public class RemoteTempFileTests
{
    private const UnixFileMode Executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>A host for the script: its own HOME and temp directory, and a PATH with the tools it needs but no mktemp.</summary>
    private sealed class Host : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("et-remote").FullName;

        public string Home => Path.Combine(_root, "home");
        public string Temp => Path.Combine(_root, "tmp");
        private string Bin => Path.Combine(_root, "bin");

        /// <param name="tic">The body of a stand-in <c>tic</c>.</param>
        /// <param name="infocmp">The body of a stand-in <c>infocmp</c> (exit 0: the entry is installed).</param>
        public Host(string tic, string infocmp)
        {
            foreach (string dir in (string[])[Home, Temp, Bin]) Directory.CreateDirectory(dir);
            foreach (string tool in (string[])["cat", "mkdir", "rm", "rmdir", "id", "ls", "dirname", "ln"])
                File.CreateSymbolicLink(Path.Combine(Bin, tool), Find(tool));
            foreach (var (name, body) in new[] { ("tic", tic), ("infocmp", infocmp) })
            {
                File.WriteAllText(Path.Combine(Bin, name), "#!/bin/sh\n" + body + "\n");
                UnixModes.Set(Path.Combine(Bin, name), Executable);
            }
        }

        private static string Find(string tool) =>
            new[] { "/usr/bin", "/bin" }.Select(d => Path.Combine(d, tool)).First(File.Exists);

        /// <summary>Runs <paramref name="script"/> with sh, the terminfo source on its stdin; what it printed.</summary>
        public string Run(string script, Dictionary<string, string>? more = null)
        {
            var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
            psi.Environment["PATH"] = Bin;
            psi.Environment["HOME"] = Home;
            psi.Environment["TMPDIR"] = Temp;
            foreach (var (k, v) in more ?? []) psi.Environment[k] = v;
            using var p = Process.Start(psi)!;
            p.StandardInput.Write("the entry's source\n");
            p.StandardInput.Close();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return output;
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    /// <summary>A tic that keeps what it was given and notes the folder it was in.</summary>
    private const string RecordingTic = "for a; do f=$a; done\ncat \"$f\" > \"$HOME/seen\"\nls -ld \"$(dirname \"$f\")\" > \"$HOME/folder\"";

    [Test]
    public async Task WithoutMktempTheSourceGoesIntoAFolderOfItsOwnThatIsRemovedAgain()
    {
        // Arrange
        using var host = new Host(RecordingTic, infocmp: "exit 0");

        // Act
        string output = host.Run(SshCommand.RemoteScript);

        // Assert
        await Assert.That(SshCommand.ParseInstallOutput(output)).IsEqualTo(SshCommand.InstallResult.Installed);
        await Assert.That(File.ReadAllText(Path.Combine(host.Home, "seen"))).IsEqualTo("the entry's source\n");
        await Assert.That(File.ReadAllText(Path.Combine(host.Home, "folder"))).StartsWith("drwx------");
        await Assert.That(Directory.EnumerateFileSystemEntries(host.Temp)).IsEmpty();
    }

    [Test]
    public async Task WithoutMktempANameThatIsAlreadyThereIsNeverWrittenTo()
    {
        // Arrange: the name the script would use is already there, as a link to a file of the user's. The wrapper makes
        // the link under its own process id and then becomes the script, which keeps that id.
        using var host = new Host(RecordingTic, infocmp: "exit 1");
        string precious = Path.Combine(host.Home, "precious");
        File.WriteAllText(precious, "keep me\n");
        const string Wrapper = "ln -s \"$PRECIOUS\" \"$TMPDIR/erikterm-terminfo.$$\"; exec /bin/sh -c \"$SCRIPT\"";

        // Act
        string output = host.Run(Wrapper, new() { ["PRECIOUS"] = precious, ["SCRIPT"] = SshCommand.RemoteScript });

        // Assert: nothing compiled, the file untouched.
        await Assert.That(SshCommand.ParseInstallOutput(output)).IsEqualTo(SshCommand.InstallResult.Failed);
        await Assert.That(File.ReadAllText(precious)).IsEqualTo("keep me\n");
        await Assert.That(File.Exists(Path.Combine(host.Home, "seen"))).IsFalse();
    }
}

/// <summary>The control socket with clients that send slowly: they keep nobody else from being served (Ipc/IpcServer.cs).</summary>
[NotInParallel(Isolation.Sockets)]
public class SlowSocketClientTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(20);

    private sealed class Rig : IDisposable
    {
        private readonly string _dir = ShortTemp.Path("et-slow-");
        private readonly IpcServer _server;

        public string Socket => Path.Combine(_dir, "erikterm-1.sock");

        public Rig()
        {
            // With a quick answer for prompts, as the control socket has: that is what makes the accept loops read.
            _server = new IpcServer(Socket, r => Task.FromResult(new IpcResponse { Ok = true, Output = "handled " + r.Command }),
                quick: r => r.Command == "prompt" ? new IpcResponse { Ok = true, Output = "quick" } : null);
            _server.Start();
        }

        public Socket Connect()
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(Socket));
            return socket;
        }

        public void Dispose()
        {
            _server.Dispose();
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* a stray temp folder does no harm */ }
        }
    }

    [Test]
    public async Task ClientsThatSendAByteNowAndThenDoNotKeepOthersWaiting()
    {
        // Arrange: more of them than there are accept loops, each sending a byte every 50 ms and never a whole request.
        using var rig = new Rig();
        var slow = Enumerable.Range(0, 6).Select(_ => rig.Connect()).ToList();
        using var stop = new CancellationTokenSource();
        var dripping = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (var s in slow) s.Send("x"u8);
                await Task.Delay(50);
            }
        });
        await Task.Delay(200); // they are connected and under way

        try
        {
            // Act: while they go on, another client asks.
            var answer = await Task.Run(() => IpcClient.Send(rig.Socket, new IpcRequest { Command = "list" }, Generous));
            var prompt = await Task.Run(() => IpcClient.Send(rig.Socket, new IpcRequest { Command = "prompt" }, Generous));

            // Assert
            await Assert.That(answer.Output).IsEqualTo("handled list");
            await Assert.That(prompt.Output).IsEqualTo("quick");
        }
        finally
        {
            await stop.CancelAsync();
            await dripping;
            foreach (var s in slow) s.Dispose();
        }
    }

    [Test]
    public async Task ClientsThatSendNothingDoNotKeepOthersWaiting()
    {
        // Arrange
        using var rig = new Rig();
        var silent = Enumerable.Range(0, 6).Select(_ => rig.Connect()).ToList();

        try
        {
            // Act
            var sw = Stopwatch.StartNew();
            var answer = await Task.Run(() => IpcClient.Send(rig.Socket, new IpcRequest { Command = "list" }, Generous));

            // Assert: not after each silent client's turn has run out.
            await Assert.That(answer.Output).IsEqualTo("handled list");
            await Assert.That(sw.Elapsed).IsLessThan(Generous);
        }
        finally
        {
            foreach (var s in silent) s.Dispose();
        }
    }

    [Test]
    public async Task ARequestThatArrivesInPiecesIsStillAnswered()
    {
        // Arrange
        using var rig = new Rig();
        using var client = rig.Connect();
        byte[] request = Encoding.UTF8.GetBytes(IpcJson.Encode(new IpcRequest { Command = "list" }) + "\n");
        await using var stream = new NetworkStream(client, ownsSocket: false);
        using var limit = new CancellationTokenSource(Generous);

        // Act: half of it, a pause longer than the accepting thread waits, the rest.
        client.Send(request.AsSpan(0, request.Length / 2));
        await Task.Delay(300);
        client.Send(request.AsSpan(request.Length / 2));
        string? line = await new LineReader(stream).ReadLineAsync(limit.Token);

        // Assert
        await Assert.That(IpcJson.DecodeResponse(line!)!.Output).IsEqualTo("handled list");
    }

    [Test]
    public async Task TheServerSaysWhenAConnectionWasAccepted()
    {
        // Arrange
        using var rig = new Rig();
        long before = Stopwatch.GetTimestamp();
        var seen = new TaskCompletionSource<IpcRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        string socket = Path.Combine(Path.GetDirectoryName(rig.Socket)!, "erikterm-2.sock");
        using var server = new IpcServer(socket, r => { seen.TrySetResult(r); return Task.FromResult(IpcResponse.Success()); });
        server.Start();

        // Act
        IpcClient.Send(socket, new IpcRequest { Command = "send-to-agent" }, Generous);
        var request = await seen.Task.WaitAsync(Generous);

        // Assert: what the check of erikterm's own review goes by.
        await Assert.That(request.ConnectedAt).IsGreaterThan(before);
        await Assert.That(request.ConnectedAt).IsLessThanOrEqualTo(Stopwatch.GetTimestamp());
    }
}

/// <summary>erikterm's debugging switches stay with the erikterm they were given to: panes don't inherit them (Pty/Pty.cs).</summary>
public class PaneEnvironmentTests
{
    private static Hashtable Parent() => new()
    {
        ["HOME"] = "/home/u",
        ["ERIKTERM_DEBUG_SCRIPT"] = "type:rm -rf x;key:enter",
        ["ERIKTERM_DEBUG_SCRIPT_FILE"] = "/tmp/steps.txt",
        ["ERIKTERM_SCRIPT_STEP_MS"] = "50",
        ["ERIKTERM_SCREENSHOT"] = "/tmp/shot.bmp",
        ["ERIKTERM_SCREENSHOT_DELAY"] = "100",
        ["ERIKTERM_RECORD_DIR"] = "/tmp/frames",
        ["ERIKTERM_RECORD_MIN_MS"] = "10",
        ["ERIKTERM_LOG_UNHANDLED"] = "/tmp/unhandled.log",
        ["ERIKTERM_FRAME_STATS"] = "1",
        ["ERIKTERM_TMUX_LOG"] = "/tmp/tmux.log",
        ["ERIKTERM_CONFIG_FILE"] = "/home/u/erikterm.toml",
    };

    [Test]
    [Arguments("ERIKTERM_DEBUG_SCRIPT")]
    [Arguments("ERIKTERM_DEBUG_SCRIPT_FILE")]
    [Arguments("ERIKTERM_SCRIPT_STEP_MS")]
    [Arguments("ERIKTERM_SCREENSHOT")]
    [Arguments("ERIKTERM_SCREENSHOT_DELAY")]
    [Arguments("ERIKTERM_RECORD_DIR")]
    [Arguments("ERIKTERM_RECORD_MIN_MS")]
    [Arguments("ERIKTERM_LOG_UNHANDLED")]
    [Arguments("ERIKTERM_FRAME_STATS")]
    public async Task APaneDoesNotInheritADebuggingSwitch(string variable)
    {
        // Act
        var env = Pty.Pty.DefaultEnvironment(Parent());

        // Assert
        await Assert.That(env.ContainsKey(variable)).IsFalse();
        await Assert.That(Pty.Pty.DebugVariables).Contains(variable);
    }

    [Test]
    [Arguments("HOME", "/home/u")]
    [Arguments("ERIKTERM_TMUX_LOG", "/tmp/tmux.log")]              // the tmux shim reads it inside the pane
    [Arguments("ERIKTERM_CONFIG_FILE", "/home/u/erikterm.toml")]   // a setting, for erikterm cli and the prompt too
    public async Task APaneKeepsTheRestOfTheEnvironment(string variable, string expected)
    {
        // Act
        var env = Pty.Pty.DefaultEnvironment(Parent());

        // Assert
        await Assert.That(env[variable]).IsEqualTo(expected);
    }

    [Test]
    public async Task TheUnhandledLogsVariableIsOneOfTheDebuggingSwitches()
    {
        // Assert: Core names it, Pty drops it; the two must not drift apart.
        await Assert.That(Pty.Pty.DebugVariables).Contains(UnhandledLog.Variable);
    }
}

/// <summary>Unix file modes for tests that only run where there are any (the analyzer can't see the tests' <c>RunOn</c>).</summary>
internal static class UnixModes
{
    public static UnixFileMode Of(string path) => OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);

    public static void Set(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }
}
