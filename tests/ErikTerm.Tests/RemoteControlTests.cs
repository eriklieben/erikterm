using System.Net.Sockets;
using ErikTerm.App;
using ErikTerm.App.Ipc;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>remote_control's rules: who may read or type into which pane without asking (WindowFeatures/WindowPaneAccess.cs).</summary>
public class PaneAccessRulesTests
{
    [Test]
    [Arguments("full", false, null, false, false, false, null, null, true)]   // full: anything
    [Arguments("ask", false, 3, false, false, false, null, null, true)]       // its own pane (target 3)
    [Arguments("ask", false, 1, false, false, false, 1, null, true)]          // its teammate
    [Arguments("ask", false, 1, false, false, false, null, 1, true)]          // a pane it opened
    [Arguments("ask", false, 1, false, false, false, null, null, false)]      // another pane: asks
    [Arguments("ask", false, null, false, false, false, null, null, false)]   // from outside erikterm: asks
    [Arguments("ask", false, 1, true, false, false, null, null, false)]       // an agent, agents not allowed: asks
    [Arguments("ask", true, 1, true, false, false, null, null, true)]         // an agent, agents allowed
    [Arguments("ask", true, 1, false, false, false, null, null, false)]       // not an agent, agents allowed: asks
    [Arguments("ask", false, null, false, true, false, null, null, true)]     // erikterm's own review
    [Arguments("ask", false, 1, false, false, true, null, null, true)]        // "Always for …"
    public async Task WhoGoesThroughWithoutAsking(string mode, bool agentsAllowed, int? from, bool fromAgent, bool fromReview, bool trusted,
        int? targetLead, int? targetOpenedBy, bool expected)
    {
        // Act
        bool allowed = PaneAccessRules.Allowed(mode, agentsAllowed, from, fromAgent, fromReview, trusted, new PaneAccessTarget(3, targetLead, targetOpenedBy));

        // Assert
        await Assert.That(allowed).IsEqualTo(expected);
    }

    [Test]
    public async Task TheQuestionSaysWhoWantsWhatOfWhichPane()
    {
        // Act
        string typing = PaneAccessRules.Question("claude", 3, PaneAccessKind.Type, "bash", 1);
        string reading = PaneAccessRules.Question("python3", null, PaneAccessKind.Read, "ssh", 7);

        // Assert
        await Assert.That(typing).IsEqualTo("claude (pane 3) wants to type into bash (pane 1)");
        await Assert.That(reading).IsEqualTo("python3 wants to read ssh (pane 7)");
    }

    [Test]
    public async Task ThePreviewShowsControlCharactersAndStaysShort()
    {
        // Act
        string shown = PaneAccessRules.Preview("rm -rf ~\r\x1b[A");
        string longOne = PaneAccessRules.Preview(new string('x', 100), max: 10);

        // Assert
        await Assert.That(shown).IsEqualTo("“rm -rf ~⏎␛[A”");
        await Assert.That(longOne).IsEqualTo("“xxxxxxxxxx…”");
    }

    [Test]
    public async Task ThePalettesChoiceHoldsUntilTheSettingChanges()
    {
        // Arrange
        var policy = new PaneAccessPolicy();

        // Act
        bool toggled = policy.ToggleAgents(setting: false);
        bool stillOn = policy.AgentsAllowed(setting: false);
        bool afterTheSettingChanged = policy.AgentsAllowed(setting: true);
        bool settingWins = policy.AgentsAllowed(setting: false);

        // Assert
        await Assert.That((toggled, stillOn, afterTheSettingChanged, settingWins)).IsEqualTo((true, true, true, false));
    }

    [Test]
    public async Task Settings()
    {
        // Act
        var parsed = SettingsLoader.Parse("remote_control = \"full\"\nremote_control_agents = true");
        var wrong = SettingsLoader.Parse("remote_control = \"maybe\"");

        // Assert
        await Assert.That(parsed.Diagnostics).IsEmpty();
        await Assert.That((parsed.Settings.RemoteControl, parsed.Settings.RemoteControlAgents)).IsEqualTo(("full", true));
        await Assert.That(wrong.Diagnostics).IsNotEmpty();
        await Assert.That(new Settings().RemoteControl).IsEqualTo("ask");
        await Assert.That(new Settings().RemoteControlAgents).IsFalse();
    }
}

/// <summary>Asking in the window's bar, and what the caller gets for each answer.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[NotInParallel(Isolation.Processes)]
public class WindowPaneAccessTests
{
    private static (FakeFeatureWindow Window, WindowPaneAccess Access, InfoBar Bar, PaneAccessPolicy Policy) New(bool agents = false)
    {
        var window = new FakeFeatureWindow(new Settings { RemoteControlAgents = agents });
        window.SplitActive();
        var bar = new InfoBar();
        var policy = new PaneAccessPolicy();
        return (window, new WindowPaneAccess(window, bar, policy), bar, policy);
    }

    /// <summary>A request from the window's first pane to type into its second.</summary>
    private static IpcRequest FromFirst(FakeFeatureWindow w, bool agent = false) =>
        new() { Command = "send-text", Text = "ls\r", FromPaneId = w.Layout.LeafList[0].Id, FromAgent = agent, FromName = "python3" };

    [Test]
    public async Task AnotherPaneAsksAndTheCallerWaits()
    {
        // Arrange
        var (window, access, bar, _) = New();
        using var _w = window;
        int runs = 0;

        // Act
        var response = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Type, () => { runs++; return IpcResponse.Success(); });

        // Assert
        await Assert.That(response.Later).IsNotNull();
        await Assert.That(runs).IsEqualTo(0);
        await Assert.That(bar.Current!.Text).Contains("python3");
        await Assert.That(bar.Current!.Detail).IsEqualTo("“ls⏎”");
    }

    [Test]
    public async Task AllowRunsTheRequestAndAnswersTheCaller()
    {
        // Arrange
        var (window, access, bar, _) = New();
        using var _w = window;
        var response = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Type, () => new IpcResponse { Ok = true, Output = "done" });

        // Act
        bar.Current!.Buttons.Single(b => b.Label == "Allow").Run();

        // Assert
        var answer = await response.Later!.Task;
        await Assert.That(answer.Output).IsEqualTo("done");
        await Assert.That(bar.Current).IsNull();
    }

    [Test]
    public async Task DenyAndTheCrossRefuse()
    {
        // Arrange
        var (window, access, bar, _) = New();
        using var _w = window;
        int runs = 0;
        var denied = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Type, () => { runs++; return IpcResponse.Success(); });
        bar.Current!.Buttons.Single(b => b.Label == "Deny").Run();
        var crossed = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Read, () => { runs++; return IpcResponse.Success(); });

        // Act
        bar.Current!.Dismissed!();

        // Assert
        await Assert.That((await denied.Later!.Task).Ok).IsFalse();
        await Assert.That((await crossed.Later!.Task).Ok).IsFalse();
        await Assert.That(runs).IsEqualTo(0);
    }

    [Test]
    public async Task AlwaysTrustsThatPaneFromThenOn()
    {
        // Arrange
        var (window, access, bar, _) = New();
        using var _w = window;
        var first = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Type, IpcResponse.Success);
        bar.Current!.Buttons.Single(b => b.Label.StartsWith("Always", StringComparison.Ordinal)).Run();

        // Act
        var second = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Read, IpcResponse.Success);

        // Assert
        await Assert.That((await first.Later!.Task).Ok).IsTrue();
        await Assert.That(second.Later).IsNull();
        await Assert.That(second.Ok).IsTrue();
    }

    [Test]
    public async Task NobodyAnsweringRefusesAfterAWhile()
    {
        // Arrange
        var (window, access, bar, _) = New();
        using var _w = window;
        var response = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Type, IpcResponse.Success);

        // Act
        access.Tick(Environment.TickCount64 + WindowPaneAccess.AskMs + 1);

        // Assert
        await Assert.That((await response.Later!.Task).Ok).IsFalse();
        await Assert.That(bar.Current).IsNull();
    }

    [Test]
    public async Task ThePaletteLetsAgentsThroughWithoutAsking()
    {
        // Arrange
        var (window, access, _, _) = New();
        using var _w = window;
        var commands = new List<Command>();
        access.AddCommands(commands);

        // Act
        commands.Single(c => c.Id == "remote-control-agents").Run!();
        var response = access.Check(FromFirst(window, agent: true), window.Layout.LeafList[1], PaneAccessKind.Type, IpcResponse.Success);

        // Assert
        await Assert.That(response.Later).IsNull();
        await Assert.That(response.Ok).IsTrue();
        await Assert.That(window.Toasts.Single().Title).IsEqualTo("Agents may use other panes");
    }

    [Test]
    public async Task WithFullNothingAsks()
    {
        // Arrange
        var window = new FakeFeatureWindow(new Settings { RemoteControl = "full" });
        using var _w = window;
        window.SplitActive();
        var access = new WindowPaneAccess(window, new InfoBar(), new PaneAccessPolicy());
        var commands = new List<Command>();

        // Act
        var response = access.Check(FromFirst(window), window.Layout.LeafList[1], PaneAccessKind.Type, IpcResponse.Success);
        access.AddCommands(commands);

        // Assert
        await Assert.That(response.Later).IsNull();
        await Assert.That(commands).IsEmpty(); // the agents' toggle only means something with "ask"
    }
}

/// <summary>Knowing who is calling: the socket's peer and the process's ancestry (Ipc/IpcServer.cs, Pty/ProcessInfo.cs).</summary>
[RunOn(OS.Linux | OS.MacOs)]
public class RemoteControlCallerTests
{
    [Test]
    public async Task TheSocketSaysWhichProcessIsAtTheOtherEnd()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("et-peer").FullName;
        string path = Path.Combine(dir, "s.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(new UnixDomainSocketEndPoint(path));
        using var server = await listener.AcceptAsync();

        // Act
        int pid = IpcServer.PeerPid(server);

        // Assert
        await Assert.That(pid).IsEqualTo(Environment.ProcessId);
        Directory.Delete(dir, recursive: true);
    }

    [Test]
    public async Task AProcessHasASessionAndAParent()
    {
        // Act
        int sid = ErikTerm.Pty.ProcessInfo.SessionOf(Environment.ProcessId);
        int parent = ErikTerm.Pty.ProcessInfo.ParentOf(Environment.ProcessId);

        // Assert
        await Assert.That(sid).IsGreaterThan(0);
        await Assert.That(parent).IsGreaterThan(0);
        await Assert.That(parent).IsNotEqualTo(Environment.ProcessId);
    }

    [Test]
    [Arguments("1234 (bash) S 1200 1234 1234 34816", 1200)]
    [Arguments("99 (a) b) R 42 99 99 0", 42)]
    [Arguments("garbage", 0)]
    public async Task TheParentComesAfterTheLastParenthesis(string stat, int expected)
    {
        // Act
        int parent = ErikTerm.Pty.ProcessInfo.ParseStatParent(stat);

        // Assert
        await Assert.That(parent).IsEqualTo(expected);
    }
}
