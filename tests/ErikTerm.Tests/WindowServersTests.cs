using ErikTerm.App;
using ErikTerm.App.Native;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>Running Servers…: what a server is called, the list's keys and rows, and when it looks (WindowServers with a fake window).</summary>
public class WindowServersTests
{
    private sealed class FakeWindow : IServersWindow
    {
        private readonly Queue<Action> _background = new();
        public Theme Theme { get; } = new();
        public bool SuppressText { get; set; }
        public int Redraws, Closed;
        public readonly List<string> Toasts = [], Links = [], Copies = [];
        public readonly List<int> Jumps = [];
        public bool PaneGone;
        public Dictionary<KeyChord, ActionSpec> ServerKeys { get; } = [];

        public void Redraw() => Redraws++;
        public void Toast(ToastKind kind, string title, string? detail = null) => Toasts.Add(title);
        public string[] ShortcutFor(ActionSpec action) => [];
        public void CloseOverlaysForServers(long now) => Closed++;
        public void RunInBackground<T>(Func<T?> work, Action<T?> then, bool wake = false) where T : class => _background.Enqueue(() => then(work()));
        public List<ServerPane> ServerPanes() => [new(new PaneProcess(7, 70, 70), "Window 1 · Tab 1"), new(new PaneProcess(8, 80, 80), "Window 2 · Tab 3")];
        public void OpenLink(string url) => Links.Add(url);
        public void CopyText(string text, string what) => Copies.Add(text);

        public bool JumpToPane(int paneId)
        {
            Jumps.Add(paneId);
            return !PaneGone;
        }

        public int Pending => _background.Count;

        public void Drain()
        {
            while (_background.TryDequeue(out var job)) job();
        }
    }

    private static readonly PaneServer Vite = new(new PanePort(7, 5173, 71, ListenScope.Loopback), "vite", "~/project");
    private static readonly PaneServer Api = new(new PanePort(8, 8000, 81, ListenScope.AllInterfaces), "python3 http.server", "~/api");

    private sealed class Harness
    {
        public readonly FakeWindow Window = new();
        public readonly List<int[]> Looks = [];
        public List<PaneServer>? Found = [Vite, Api];
        public readonly WindowServers Sut;

        public Harness() => Sut = new WindowServers(Window, panes =>
        {
            Looks.Add([.. panes.Select(p => p.PaneId)]);
            return Found;
        });

        /// <summary>Opens the list and lets the first look finish.</summary>
        public Harness Opened()
        {
            Sut.Open(0);
            Window.Drain();
            return this;
        }

        public void Key(uint key, ushort mod = 0) => Sut.KeyDown(key, mod, 0);
    }

    // ---- Names ------------------------------------------------------------------------------------

    [Test]
    [Arguments("node|/home/u/app/node_modules/.bin/vite|--port|5173", "MainThread", "vite")]
    [Arguments("/usr/bin/node|/home/u/app/node_modules/.pnpm/vite@6.0.1/node_modules/vite/bin/vite.js", "node", "vite")]
    [Arguments("node|/home/u/app/node_modules/@angular/cli/bin/ng.js|serve", "node", "@angular/cli")]
    [Arguments("/home/u/app/node_modules/esbuild/bin/esbuild|--serve", "esbuild", "esbuild")]
    [Arguments("node|--inspect|-r|./setup.js|src/server.js", "node", "node server.js")]
    [Arguments("python3|-m|http.server|8000", "python3", "python3 http.server")]
    [Arguments("/usr/bin/python3.13|-W|ignore|manage.py|runserver", "python3.13", "python3.13 manage.py")]
    [Arguments("python3|-c|import secrets", "python3", "python3")]
    [Arguments("java|-cp|a.jar|-jar|/opt/shop.jar", "java", "java shop.jar")]
    [Arguments(@"C:\Program Files\dotnet\dotnet.exe|C:\src\Shop\bin\Shop.dll", "dotnet", "dotnet Shop.dll")]
    [Arguments("/home/u/shop/bin/Debug/net10.0/Shop|--token=hunter2", "Shop", "Shop")]
    [Arguments("next-server (v15.1.0)", "next-server", "next-server")]
    [Arguments("nginx: master process /usr/sbin/nginx", "nginx", "nginx")]
    [Arguments("/home/u/my tools/server", "server", "server")]
    [Arguments("node", "node", "node")]
    [Arguments(null, "caddy", "caddy")]
    [Arguments(null, null, "unknown program")]
    public async Task A_server_is_named_after_its_package_script_or_program(string? argv, string? processName, string expected)
    {
        // Act
        string name = PaneServers.Name(argv?.Split('|'), processName);

        // Assert
        await Assert.That(name).IsEqualTo(expected);
    }

    [Test]
    public async Task Names_and_directories_lose_control_characters_and_are_cut()
    {
        // Act
        string name = PaneServers.Name(["evil\x1b]0;title\a\u202egnp"], null);
        string longName = PaneServers.Name([new string('x', 5000)], null);
        string directory = PaneServers.Directory("/home/u/a\x1b[31m\nb", "/home/u");
        string longDirectory = PaneServers.Directory("/" + new string('d', 5000), "/home/u");

        // Assert
        await Assert.That(name).IsEqualTo("evil ]0;title gnp");
        await Assert.That(longName.Length).IsEqualTo(PaneServers.MaxName);
        await Assert.That(directory).IsEqualTo("~/a [31m b");
        await Assert.That(longDirectory.Length).IsEqualTo(PaneServers.MaxDirectory);
    }

    [Test]
    [Arguments("/home/u", "~")]
    [Arguments("/home/u/project", "~/project")]
    [Arguments("/home/user2/project", "/home/user2/project")]
    [Arguments(null, "")]
    public async Task The_home_directory_is_shown_as_a_tilde(string? path, string expected)
    {
        // Act
        string shown = PaneServers.Directory(path, "/home/u");

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
    }

    // ---- Rows -------------------------------------------------------------------------------------

    [Test]
    public async Task Rows_have_the_place_the_port_and_how_far_a_server_reaches()
    {
        // Arrange
        var one = new PaneServer(new PanePort(8, 9000, 82, ListenScope.OneAddress, "192.0.2.5"), "caddy", "");

        // Act
        var rows = WindowServers.Rows([Vite, Api, one], new FakeWindow().ServerPanes());

        // Assert
        await Assert.That(rows[0]).IsEqualTo(new ServerRow(7, 5173, "vite", "", "Window 1 · Tab 1", "~/project"));
        await Assert.That(rows[0].PortText).IsEqualTo("port 5173");
        await Assert.That(rows[1]).IsEqualTo(new ServerRow(8, 8000, "python3 http.server", "all interfaces", "Window 2 · Tab 3", "~/api"));
        await Assert.That(rows[2].Reach).IsEqualTo("on 192.0.2.5");
    }

    [Test]
    public async Task The_list_says_when_it_is_looking_when_nothing_listens_and_when_the_system_does_not_answer()
    {
        // Arrange
        var h = new Harness { Found = [] };

        // Act
        h.Sut.Open(0);
        string? looking = h.Sut.Overlay.Message;
        h.Window.Drain();
        string? none = h.Sut.Overlay.Message;
        h.Sut.Overlay.SetRows(null);
        string? failed = h.Sut.Overlay.Message;
        h.Sut.Overlay.SetRows([new ServerRow(7, 5173, "vite", "", "Tab 1", "")]);

        // Assert
        await Assert.That(looking).IsEqualTo("Looking for servers…");
        await Assert.That(none).IsEqualTo("No program in your panes is listening on a port");
        await Assert.That(failed).IsEqualTo("Can't read this computer's listening ports");
        await Assert.That(h.Sut.Overlay.Message).IsNull();
    }

    // ---- Keys -------------------------------------------------------------------------------------

    [Test]
    public async Task Enter_opens_localhost_with_the_port_and_closes_the_list()
    {
        // Arrange
        var h = new Harness().Opened();

        // Act
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_RETURN);

        // Assert
        await Assert.That(h.Window.Links).IsEquivalentTo(["http://localhost:8000"]);
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    [Arguments("192.0.2.5", "http://192.0.2.5:9000")]
    [Arguments("127.0.0.2", "http://127.0.0.2:9000")]
    [Arguments("[fd00::5]", "http://[fd00::5]:9000")]
    public async Task A_server_that_is_not_on_localhost_is_opened_and_copied_with_its_address(string host, string url)
    {
        // Arrange
        var h = new Harness { Found = [new PaneServer(new PanePort(7, 9000, 72, ListenScope.OneAddress, "", host), "caddy", "")] }.Opened();

        // Act
        h.Key('c');
        h.Key(Sdl.K_RETURN);

        // Assert
        await Assert.That(h.Window.Copies).IsEquivalentTo([url]);
        await Assert.That(h.Window.Links).IsEquivalentTo([url]);
        await Assert.That(ErikTerm.App.LinkOpener.Normalize(url)).IsEqualTo(url);
    }

    [Test]
    public async Task A_link_local_address_is_copied_but_not_opened()
    {
        // Arrange
        var h = new Harness { Found = [new PaneServer(new PanePort(7, 9000, 72, ListenScope.OneAddress, "fe80::1", "[fe80::1]"), "caddy", "")] }.Opened();

        // Act
        h.Key(Sdl.K_RETURN);
        h.Key('c');

        // Assert
        await Assert.That(h.Window.Links).IsEmpty();
        await Assert.That(h.Window.Toasts).IsEquivalentTo(["A browser can't open a link-local address"]);
        await Assert.That(h.Window.Copies).IsEquivalentTo(["http://[fe80::1]:9000"]);
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task G_goes_to_the_pane_and_says_so_when_it_is_gone()
    {
        // Arrange
        var h = new Harness().Opened();

        // Act
        h.Key('g');
        bool closed = !h.Sut.IsOpen;
        h.Window.PaneGone = true;
        h.Opened();
        h.Key('g');

        // Assert
        await Assert.That(closed).IsTrue();
        await Assert.That(h.Window.Jumps).IsEquivalentTo([7, 7]);
        await Assert.That(h.Window.Toasts).IsEquivalentTo(["That pane is closed"]);
    }

    [Test]
    public async Task C_copies_the_address_and_ctrl_c_does_not()
    {
        // Arrange
        var h = new Harness().Opened();

        // Act
        h.Key('c', Sdl.KMOD_CTRL);
        int withCtrl = h.Window.Copies.Count;
        h.Key('c');

        // Assert
        await Assert.That(withCtrl).IsEqualTo(0);
        await Assert.That(h.Window.Copies).IsEquivalentTo(["http://localhost:5173"]);
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task The_selection_goes_round_with_keys_and_stops_at_the_ends_with_the_wheel()
    {
        // Arrange
        var h = new Harness().Opened();

        // Act
        h.Key('k');
        int up = h.Sut.Overlay.Selected!.Port;
        h.Key('j');
        int down = h.Sut.Overlay.Selected!.Port;
        h.Sut.Wheel(1, 0);
        int top = h.Sut.Overlay.Selected!.Port;
        h.Sut.Wheel(-5, 0);
        int bottom = h.Sut.Overlay.Selected!.Port;

        // Assert
        await Assert.That((up, down, top, bottom)).IsEqualTo((8000, 5173, 5173, 8000));
    }

    [Test]
    public async Task Without_rows_the_keys_do_nothing_and_without_the_list_they_are_not_taken()
    {
        // Arrange
        var h = new Harness { Found = [] };

        // Act
        bool before = h.Sut.KeyDown('g', 0, 0) || h.Sut.TextInput() || h.Sut.MouseDown(1, 1, 0) || h.Sut.MouseMove(1, 1, 0) || h.Sut.Wheel(1, 0);
        h.Opened();
        foreach (uint key in new uint[] { Sdl.K_RETURN, 'g', 'c', Sdl.K_DOWN, 'x' }) h.Key(key);
        bool taken = h.Sut.KeyDown('x', 0, 0) && h.Sut.TextInput() && h.Window.SuppressText;

        // Assert
        await Assert.That(before).IsFalse();
        await Assert.That(taken).IsTrue();
        await Assert.That(h.Window.Links.Count + h.Window.Copies.Count + h.Window.Jumps.Count).IsEqualTo(0);
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task Escape_and_the_lists_own_key_close_it()
    {
        // Arrange
        var h = new Harness();
        ActionSpec.TryParse(WindowServers.Action, out var action, out _);
        h.Window.ServerKeys[KeyNames.Chord('p', Sdl.KMOD_CTRL)!.Value] = action;

        // Act
        h.Opened();
        h.Key('p', Sdl.KMOD_CTRL);
        bool own = h.Sut.IsOpen;
        h.Opened();
        h.Key(Sdl.K_ESCAPE);
        bool escape = h.Sut.IsOpen;

        // Assert
        await Assert.That(own).IsFalse();
        await Assert.That(escape).IsFalse();
    }

    // ---- When it looks ----------------------------------------------------------------------------

    [Test]
    public async Task It_looks_only_while_open_one_look_at_a_time_and_again_after_a_while()
    {
        // Arrange
        var h = new Harness();
        long now = Environment.TickCount64;

        // Act
        h.Sut.Tick(now);
        int closedWake = h.Sut.WakeMs(now), closedLooks = h.Window.Pending;
        h.Sut.Open(now);
        h.Sut.Tick(now + 60_000); // the first look hasn't finished
        int atOnce = h.Window.Pending, busyWake = h.Sut.WakeMs(now);
        h.Window.Drain();
        now = Environment.TickCount64;
        int wake = h.Sut.WakeMs(now);
        h.Sut.Tick(now);
        int early = h.Window.Pending;
        h.Sut.Tick(now + WindowServers.RefreshMs);
        int later = h.Window.Pending;
        h.Window.Drain();
        h.Key(Sdl.K_ESCAPE);
        h.Sut.Tick(now + 60_000);

        // Assert
        await Assert.That((closedWake, closedLooks)).IsEqualTo((int.MaxValue, 0));
        await Assert.That((atOnce, busyWake)).IsEqualTo((1, int.MaxValue));
        await Assert.That(wake).IsBetween(1, WindowServers.RefreshMs);
        await Assert.That((early, later)).IsEqualTo((0, 1));
        await Assert.That(h.Window.Pending).IsEqualTo(0);
        await Assert.That(h.Looks.Count).IsEqualTo(2);
        await Assert.That(h.Looks[0]).IsEquivalentTo([7, 8]);
    }

    [Test]
    public async Task R_looks_again_now_and_the_selection_stays_on_its_server()
    {
        // Arrange
        var h = new Harness().Opened();
        h.Key('j');
        h.Found = [new PaneServer(new PanePort(7, 3000, 72, ListenScope.Loopback), "node", ""), Vite, Api];

        // Act
        h.Key('r');
        h.Sut.Tick(Environment.TickCount64);
        h.Window.Drain();
        int kept = h.Sut.Overlay.Selected!.Port;
        h.Sut.Overlay.SetRows([new ServerRow(7, 3000, "node", "", "", "")]);

        // Assert
        await Assert.That(h.Looks.Count).IsEqualTo(2);
        await Assert.That(kept).IsEqualTo(8000);
        await Assert.That(h.Sut.Overlay.Selected!.Port).IsEqualTo(3000);
    }

    [Test]
    public async Task An_answer_after_closing_is_dropped()
    {
        // Arrange
        var h = new Harness();
        h.Sut.Open(0);
        h.Sut.Close(0);

        // Act
        h.Window.Drain();

        // Assert
        await Assert.That(h.Sut.Overlay.Selected).IsNull();
    }

    [Test]
    public async Task The_palette_offers_it_and_the_action_takes_no_argument()
    {
        // Arrange
        var list = new List<Command>();

        // Act
        new Harness().Sut.AddCommands(list);
        bool argument = ActionSpec.TryParse("RunningServers(1)", out _, out _);

        // Assert
        await Assert.That(list.Select(c => (c.Title, c.Action!.Value.Name))).IsEquivalentTo([("Running Servers…", "RunningServers")]);
        await Assert.That(argument).IsFalse();
        await Assert.That(DefaultKeys.Table.Concat(DefaultKeys.MacTable).Any(k => k.Action.Contains("RunningServers", StringComparison.Ordinal))).IsFalse();
    }
}
