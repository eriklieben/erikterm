using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App.Upgrade;

namespace ErikTerm.Tests;

public partial class DesktopPlacesTests
{
    private const int Pid = 42, Stranger = 7;

    /// <summary>A pretend Hyprland: windows in rows per workspace, and the commands the restart uses.</summary>
    private sealed partial class Desktop
    {
        public sealed class Window
        {
            public required string Address, Title, Workspace;
            public int Pid = DesktopPlacesTests.Pid, X, Y, Width = 600, Height = 700, Fullscreen, Focus = 1, Monitor;
            public bool Floating, Mapped = true;
        }

        public List<Window> Windows { get; } = [];
        public List<string> Commands { get; } = [];
        public string Answer { get; set; } = "ok";

        public Window Add(string address, string title, string workspace, int x = 0)
        {
            var window = new Window { Address = address, Title = title, Workspace = workspace, X = x };
            Windows.Add(window);
            return window;
        }

        public Task<string> Request(string request)
        {
            if (request == "j/monitors") return Task.FromResult("""[{"id":0,"name":"DP-1"},{"id":1,"name":"HDMI-A-1"}]""");
            if (request == "j/clients") return Task.FromResult("[" + string.Join(",", Windows.Select(Json)) + "]");
            Commands.Add(request["dispatch ".Length..]);
            if (Answer == "ok") Run(Commands[^1]);
            return Task.FromResult(Answer);
        }

        private static string Json(Window w)
        {
            string id = int.TryParse(w.Workspace, out int n) ? $"\"id\":{n}," : "";
            string name = (w.Workspace.StartsWith("name:", StringComparison.Ordinal) ? w.Workspace[5..] : w.Workspace).Replace("\"", "\\\"");
            return new StringBuilder("{").Append($"\"address\":\"{w.Address}\",\"pid\":{w.Pid},\"class\":\"erikterm\",\"title\":\"{w.Title}\",")
                .Append($"\"mapped\":{(w.Mapped ? "true" : "false")},\"at\":[{w.X},{w.Y}],\"size\":[{w.Width},{w.Height}],\"monitor\":{w.Monitor},")
                .Append($"\"workspace\":{{{id}\"name\":\"{name}\"}},\"floating\":{(w.Floating ? "true" : "false")},\"fullscreen\":{w.Fullscreen},\"focusHistoryID\":{w.Focus}}}").ToString();
        }

        private void Run(string command)
        {
            var target = Windows.Find(w => command.Contains($"window = \"address:{w.Address}\"", StringComparison.Ordinal));
            var point = PointPattern().Match(command);
            string name = command[..command.IndexOf('(')];
            if (name == "hl.dsp.workspace.move") Windows.FindAll(w => w.Workspace == Text(command, "workspace")).ForEach(w => w.Monitor = 1);
            else if (name == "hl.dsp.window.float") target!.Floating = command.Contains("\"on\"", StringComparison.Ordinal);
            else if (name == "hl.dsp.window.fullscreen") target!.Fullscreen = command.Contains("maximized", StringComparison.Ordinal) ? 1 : 2;
            else if (name == "hl.dsp.window.resize") (target!.Width, target.Height) = (Int(point, 1), Int(point, 2));
            else if (name == "hl.dsp.window.move" && point.Success) (target!.X, target.Y) = (Int(point, 1), Int(point, 2));
            else if (name == "hl.dsp.window.move") target!.Workspace = Text(command, "workspace");
            else if (name == "hl.dsp.window.swap")
            {
                var other = Windows.Find(w => "address:" + w.Address == Text(command, "target"))!;
                (target!.X, other.X) = (other.X, target.X);
            }
            else if (name == "hl.dsp.focus") Windows.ForEach(w => w.Focus = w == target ? 0 : 1);
        }

        private static int Int(Match m, int group) => int.Parse(m.Groups[group].Value);

        private static string Text(string command, string key) =>
            Regex.Match(command, key + " = \"((?:\\\\.|[^\"])*)\"").Groups[1].Value.Replace("\\\"", "\"");

        [GeneratedRegex(@"\bx = (-?\d+), y = (-?\d+)")]
        private static partial Regex PointPattern();
    }

    private static Task<bool> Restore(Desktop desktop, HandoffDesktop saved) => DesktopPlaces.RestoreAsync(desktop.Request, Pid, saved, tries: 3, pauseMs: 1);

    private static HandoffPlace Place(string workspace) => new() { Workspace = workspace, Monitor = "DP-1", Width = 600, Height = 700 };

    [Test]
    [Arguments("3")]
    [Arguments("name:dev")]
    [Arguments("name:my \"dev\"")]
    [Arguments("special:notes")]
    public async Task AWindowGoesBackToItsWorkspaceWithoutTheUserFollowing(string workspace)
    {
        // Arrange
        var before = new Desktop();
        before.Add("0xa", "zsh", workspace);
        var saved = await DesktopPlaces.CaptureAsync(before.Request, Pid, ["zsh"]);
        var after = new Desktop();
        var window = after.Add("0xb", DesktopPlaces.Mark(0), "1");

        // Act
        bool placed = await Restore(after, saved!);

        // Assert
        await Assert.That(placed).IsTrue();
        await Assert.That(window.Workspace).IsEqualTo(workspace);
        await Assert.That(after.Commands.Single()).Contains("follow = false");
    }

    [Test]
    public async Task AFloatingWindowGetsItsSizeAndPositionBack()
    {
        // Arrange
        var before = new Desktop();
        var old = before.Add("0xa", "zsh", "2");
        (old.Floating, old.X, old.Y, old.Width, old.Height) = (true, -40, 222, 640, 410);
        var saved = await DesktopPlaces.CaptureAsync(before.Request, Pid, ["zsh"]);
        var after = new Desktop();
        var window = after.Add("0xb", DesktopPlaces.Mark(0), "2");

        // Act
        await Restore(after, saved!);

        // Assert
        await Assert.That((window.Floating, window.X, window.Y, window.Width, window.Height)).IsEqualTo((true, -40, 222, 640, 410));
    }

    [Test]
    public async Task TiledWindowsComeBackInTheirOrderAroundAnotherPrograms()
    {
        // Arrange: ours, the browser, ours; the browser keeps its address
        var before = new Desktop();
        before.Add("0x1", "one", "1", x: 0).Width = 900;
        before.Add("0xbeef", "browser", "1", x: 900).Pid = Stranger;
        before.Add("0x2", "two", "1", x: 1500);
        var saved = await DesktopPlaces.CaptureAsync(before.Request, Pid, ["one", "two"]);
        var after = new Desktop();
        after.Add("0xbeef", "browser", "1", x: 0).Pid = Stranger;
        after.Add("0x4", DesktopPlaces.Mark(1), "1", x: 600);
        after.Add("0x3", DesktopPlaces.Mark(0), "1", x: 1200);

        // Act
        await Restore(after, saved!);

        // Assert
        await Assert.That(after.Windows.OrderBy(w => w.X).Select(w => w.Address).SequenceEqual(["0x3", "0xbeef", "0x4"])).IsTrue();
        await Assert.That(after.Windows.Single(w => w.Address == "0x3").Width).IsEqualTo(900);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task AMaximizedOrFullScreenWindowIsThatAgain(int fullscreen)
    {
        // Arrange
        var place = Place("1");
        place.Fullscreen = fullscreen;
        var after = new Desktop();
        var window = after.Add("0xb", DesktopPlaces.Mark(0), "1");

        // Act
        await Restore(after, new HandoffDesktop { Windows = [place] });

        // Assert
        await Assert.That(window.Fullscreen).IsEqualTo(fullscreen);
    }

    [Test]
    public async Task TheOrderOfARowWithAFullScreenWindowIsntKnown()
    {
        // Arrange
        var before = new Desktop();
        before.Add("0x1", "one", "1").Fullscreen = 2;
        before.Add("0x2", "two", "1", x: 600);

        // Act
        var saved = await DesktopPlaces.CaptureAsync(before.Request, Pid, ["one", "two"]);

        // Assert
        await Assert.That(saved!.Orders).IsEmpty();
    }

    [Test]
    public async Task AWorkspaceGoesBackToItsMonitor()
    {
        // Arrange
        var place = Place("3");
        place.Monitor = "HDMI-A-1";
        var after = new Desktop();
        var window = after.Add("0xb", DesktopPlaces.Mark(0), "1");

        // Act
        await Restore(after, new HandoffDesktop { Windows = [place] });

        // Assert
        await Assert.That(window.Monitor).IsEqualTo(1);
    }

    [Test]
    [Arguments(Pid, "0xb")]
    [Arguments(Stranger, "0xc")] // the user went on in another program meanwhile
    public async Task TheKeyboardGoesBackUnlessAnotherProgramHasIt(int pidWithFocus, string expected)
    {
        // Arrange
        var after = new Desktop();
        after.Add("0xb", DesktopPlaces.Mark(0), "1");
        var other = after.Add("0xc", "other", "1", x: 600);
        (other.Pid, other.Focus) = (pidWithFocus, 0);

        // Act
        await Restore(after, new HandoffDesktop { Windows = [Place("1")], Focus = 0 });

        // Assert
        await Assert.That(after.Windows.Single(w => w.Focus == 0).Address).IsEqualTo(expected);
    }

    [Test]
    public async Task WindowsAreToldApartOnlyByTheirOwnTitle()
    {
        // Arrange: two with the same title, one of another process, and one that isn't on the desktop
        var before = new Desktop();
        before.Add("0x1", "zsh", "1");
        before.Add("0x2", "zsh", "2");
        before.Add("0x3", "build", "3").Pid = Stranger;
        before.Add("0x4", "hidden", "3").Mapped = false;
        before.Add("0x5", "vim", "4").Focus = 0;

        // Act
        var saved = await DesktopPlaces.CaptureAsync(before.Request, Pid, ["zsh", "build", "hidden", "vim"]);

        // Assert
        await Assert.That(saved!.Windows.Select(p => p?.Workspace).SequenceEqual([null, null, null, "4"])).IsTrue();
        await Assert.That(saved.Focus).IsEqualTo(3);
    }

    [Test]
    [Arguments("")]
    [Arguments("{}")]
    [Arguments("unknown request")]
    public async Task AnAnswerThatIsntAWindowListSavesNothing(string answer)
    {
        // Act
        var saved = await DesktopPlaces.CaptureAsync(_ => Task.FromResult(answer), Pid, ["zsh"]);

        // Assert
        await Assert.That(saved).IsNull();
    }

    [Test]
    public async Task ACompositorThatRefusesTheFirstCommandIsLeftAlone()
    {
        // Arrange
        var after = new Desktop { Answer = "Invalid dispatcher" };
        after.Add("0xb", DesktopPlaces.Mark(0), "1");
        after.Add("0xc", DesktopPlaces.Mark(1), "1");

        // Act
        bool placed = await Restore(after, new HandoffDesktop { Windows = [Place("2"), Place("3")] });

        // Assert
        await Assert.That(placed).IsFalse();
        await Assert.That(after.Commands).Count().IsEqualTo(1);
    }

    [Test]
    public async Task AWindowThatNeverOpensDoesntKeepTheOthersAway()
    {
        // Arrange
        var after = new Desktop();
        var window = after.Add("0xc", DesktopPlaces.Mark(1), "1");

        // Act
        bool placed = await Restore(after, new HandoffDesktop { Windows = [Place("2"), Place("3")], Orders = [["#0", "#1"]], Focus = 0 });

        // Assert
        await Assert.That(placed).IsTrue();
        await Assert.That(window.Workspace).IsEqualTo("3");
    }

    [Test]
    public async Task ThePlacesSurviveTheHandoffFile()
    {
        // Arrange
        var file = new HandoffFile { Pid = Pid, Desktop = new HandoffDesktop { Windows = [null, Place("name:dev")], Orders = [["#1", "0xbeef"]], Focus = 1 } };

        // Act
        var read = HandoffJson.Deserialize(HandoffJson.Serialize(file), Pid, out _);

        // Assert
        await Assert.That(read!.Desktop!.Windows[0]).IsNull();
        await Assert.That(read.Desktop.Windows[1]!.Workspace).IsEqualTo("name:dev");
        await Assert.That(read.Desktop.Orders[0][1]).IsEqualTo("0xbeef");
        await Assert.That(read.Desktop.Focus).IsEqualTo(1);
    }

    [Test]
    public async Task ControlCharactersInANameStayInsideTheString()
    {
        // Act
        string quoted = DesktopPlaces.Quote("a\n\"b\\");

        // Assert
        await Assert.That(quoted).IsEqualTo("\"a\\u{a}\\\"b\\\\\"");
    }
}
