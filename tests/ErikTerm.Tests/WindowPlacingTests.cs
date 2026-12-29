using System.Net.Sockets;
using System.Text;
using ErikTerm.App.Upgrade;

namespace ErikTerm.Tests;

/// <summary>The windows' titles around a restart, and the talk with the compositor's socket (Upgrade/WindowPlacing.cs).</summary>
[NotInParallel]
public sealed class WindowPlacingTests : IDisposable
{
    /// <summary>For a busy test machine.</summary>
    private const int PatientMs = 30_000;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "et-wp-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<string> _commands = [];
    private Socket? _listener;

    private string SocketPath => Path.Combine(_dir, "s");

    private sealed class Window(string title) : IPlacedWindow
    {
        public string? Held { get; private set; }
        public int Releases { get; private set; }
        public string CompositorTitle => Held ?? title;
        public bool CloseRequested { get; init; }
        public void HoldTitle(string title) => Held = title;

        public void ReleaseTitle()
        {
            Held = null;
            Releases++;
        }
    }

    /// <summary>A pretend compositor, with this process's windows side by side: the title of each and its workspace.</summary>
    private void Serve(Func<IEnumerable<(string Title, int Workspace)>> windows, string answer = "ok")
    {
        Directory.CreateDirectory(_dir);
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        _listener.Listen(4);
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptAsync();
                    var buffer = new byte[1024];
                    string request = Encoding.UTF8.GetString(buffer, 0, await client.ReceiveAsync(buffer, SocketFlags.None));
                    await client.SendAsync(Encoding.UTF8.GetBytes(Reply(request, windows, answer)), SocketFlags.None);
                    client.Shutdown(SocketShutdown.Send);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { /* the test is over */ }
        });
    }

    private string Reply(string request, Func<IEnumerable<(string Title, int Workspace)>> windows, string answer)
    {
        if (request == "j/monitors") return """[{"id":0,"name":"DP-1"}]""";
        if (request == "j/clients") return "[" + string.Join(",", windows().Select((w, i) => Client(i, w.Title, w.Workspace))) + "]";
        lock (_commands) _commands.Add(request);
        return answer;
    }

    private static string Client(int index, string title, int workspace) =>
        $$"""{"address":"0x{{index}}","pid":{{Environment.ProcessId}},"class":"erikterm","title":"{{title}}","mapped":true,"at":[{{index * 600}},0],"size":[600,700],"monitor":0,"workspace":{"id":{{workspace}},"name":"{{workspace}}"},"floating":false,"fullscreen":0,"focusHistoryID":{{index}}}""";

    private static HandoffDesktop Saved(params string?[] workspaces) => new()
    {
        Windows = [.. workspaces.Select(w => w is null ? null : new HandoffPlace { Workspace = w, Monitor = "DP-1", Width = 600, Height = 700 })],
    };

    private static async Task RestoreAsync(WindowPlacing sut, HandoffDesktop desktop, params Window[] windows)
    {
        var done = new TaskCompletionSource();
        sut.Restore(desktop, windows, () => done.TrySetResult());
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public void Dispose()
    {
        _listener?.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Test]
    public async Task WindowsWithTheirOwnTitlesKeepThem()
    {
        // Arrange
        Window[] windows = [new("zsh"), new("vim")];
        Serve(() => [("zsh", 2), ("vim", 5)]);
        int sent = 0;
        var sut = new WindowPlacing(SocketPath, () => sent++) { CaptureTimeoutMs = PatientMs };

        // Act
        var desktop = sut.Capture(windows);

        // Assert
        await Assert.That(desktop!.Windows.Select(w => w!.Workspace)).IsEquivalentTo(new[] { "2", "5" });
        await Assert.That(sent).IsEqualTo(0);
        await Assert.That(windows.Sum(w => w.Releases)).IsEqualTo(0);
    }

    [Test]
    public async Task WindowsWithTheSameTitleGetOneOfTheirOwnForAMoment()
    {
        // Arrange
        Window[] windows = [new("zsh"), new("zsh")];
        Serve(() => [(windows[0].CompositorTitle, 2), (windows[1].CompositorTitle, 5)]);
        int sent = 0;
        var sut = new WindowPlacing(SocketPath, () => sent++) { CaptureTimeoutMs = PatientMs };

        // Act
        var desktop = sut.Capture(windows);

        // Assert
        await Assert.That(desktop!.Windows.Select(w => w!.Workspace)).IsEquivalentTo(new[] { "2", "5" });
        await Assert.That(sent).IsEqualTo(1);
        await Assert.That(windows.Select(w => w.CompositorTitle)).IsEquivalentTo(new[] { "zsh", "zsh" });
    }

    [Test]
    public async Task ACompositorThatIsGoneGivesNoPlacesAndTheTitlesComeBack()
    {
        // Arrange
        Window[] windows = [new("zsh"), new("zsh")];
        var sut = new WindowPlacing(SocketPath, () => { });

        // Act
        var desktop = sut.Capture(windows);

        // Assert
        await Assert.That(desktop).IsNull();
        await Assert.That(windows.Select(w => w.CompositorTitle)).IsEquivalentTo(new[] { "zsh", "zsh" });
    }

    [Test]
    public async Task OffHyprlandNothingHappens()
    {
        // Arrange
        var window = new Window("zsh");
        bool woken = false;
        var sut = new WindowPlacing(null, () => { });

        // Act
        var desktop = sut.Capture([window]);
        sut.Restore(Saved("2"), [window], () => woken = true);
        sut.Tick();

        // Assert
        await Assert.That(desktop).IsNull();
        await Assert.That(sut.MarkFor(Saved("2"), 0)).IsNull();
        await Assert.That(woken).IsFalse();
        await Assert.That(window.Releases).IsEqualTo(0);
    }

    [Test]
    public async Task OnlyAWindowWithASavedPlaceIsMarked()
    {
        // Arrange
        var sut = new WindowPlacing(SocketPath, () => { });
        var desktop = Saved("2", null);

        // Act
        string?[] marks = [sut.MarkFor(desktop, 0), sut.MarkFor(desktop, 1), sut.MarkFor(desktop, 2), sut.MarkFor(null, 0)];

        // Assert
        await Assert.That(marks[0]).IsEqualTo(DesktopPlaces.Mark(0));
        await Assert.That(marks.Skip(1).All(m => m is null)).IsTrue();
    }

    [Test]
    public async Task TheReopenedWindowsAreMovedAndThenGetTheirOwnTitles()
    {
        // Arrange
        Window open = new("zsh"), closing = new("vim") { CloseRequested = true };
        Serve(() => [(DesktopPlaces.Mark(0), 1), (DesktopPlaces.Mark(1), 1)]);
        var sut = new WindowPlacing(SocketPath, () => { });

        // Act
        await RestoreAsync(sut, Saved("3", "4"), open, closing);
        // The wake comes from the task itself, a moment before it counts as completed.
        for (int i = 0; i < 500 && open.Releases == 0; i++)
        {
            sut.Tick();
            await Task.Delay(10);
        }
        sut.Tick();

        // Assert
        await Assert.That(_commands.Count(c => c.Contains("workspace = \"3\"", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(_commands.Count(c => c.Contains("workspace = \"4\"", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(open.Releases).IsEqualTo(1);
        await Assert.That(closing.Releases).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ACompositorThatRefusesOrIsGoneStillWakesTheLoop(bool refuses)
    {
        // Arrange
        if (refuses) Serve(() => [(DesktopPlaces.Mark(0), 1)], answer: "unknown command");
        var window = new Window("zsh");
        var sut = new WindowPlacing(SocketPath, () => { });

        // Act
        await RestoreAsync(sut, Saved("3"), window);
        for (int i = 0; i < 500 && window.Releases == 0; i++)
        {
            sut.Tick();
            await Task.Delay(10);
        }

        // Assert
        await Assert.That(window.Releases).IsEqualTo(1);
        await Assert.That(_commands.Count).IsEqualTo(refuses ? 1 : 0);
    }
}
