using ErikTerm.App;
using ErikTerm.Ui.AgentStatus;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>bell_attention, the setting.</summary>
public class BellAttentionSettingTests
{
    private static LoadResult Parse(string toml) => SettingsLoader.Parse(toml, "cfg.toml", new LoadOptions());

    [Test]
    public async Task ABellAsksForAttentionByDefault()
    {
        // Act
        var settings = new Settings();

        // Assert
        await Assert.That(settings.BellAttention).IsTrue();
    }

    [Test]
    public async Task TheConfigTurnsItOff()
    {
        // Act
        var result = Parse("bell_attention = false");

        // Assert
        await Assert.That(result.Settings.BellAttention).IsFalse();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task AValueThatIsNotTrueOrFalseIsReported()
    {
        // Act
        var result = Parse("bell_attention = \"loud\"");

        // Assert
        await Assert.That(result.Settings.BellAttention).IsTrue();
        await Assert.That(result.Diagnostics.Any(d => d.Contains("bell_attention"))).IsTrue();
    }

    [Test]
    public async Task TheSettingsPageListsIt()
    {
        // Act
        var info = SettingsCatalog.All.FirstOrDefault(s => s.Key == "bell_attention");

        // Assert
        await Assert.That(info).IsNotNull();
        await Assert.That(info!.Kind).IsEqualTo(SettingKind.Toggle);
    }
}

/// <summary>
/// A program's bell (BEL) you can't see: a bell on its tab until you open the tab, and an unfocused window asks for
/// attention (bell_attention; Notifications/WindowOutputAlerts.cs).
/// </summary>
[RunOn(OS.Linux | OS.MacOs)] // real panes (TestPanes)
public class BellAttentionTests : IDisposable
{
    private const long T0 = 1_000_000;

    private sealed class FakeWindow : IOutputAlertWindow
    {
        public OutputAlertSet OutputAlerts { get; } = new();
        public List<Tab> Tabs { get; } = [];
        IReadOnlyList<Tab> IOutputAlertWindow.AlertTabs => Tabs;
        public Pane FocusedPane { get; set; } = null!;
        public Tab ActiveTab = null!;
        public bool Focused = true;
        public bool BellAttention { get; set; } = true;
        public int AttentionRequests;
        public int Redraws;
        public bool IsPaneSeen(Tab tab, Pane pane) => Focused && pane == FocusedPane && tab == ActiveTab;
        public bool IsTabSeen(Tab tab) => Focused && tab == ActiveTab;
        public void AskForAttention() => AttentionRequests++;
        public void DeliverAlert(int tabIndex, Pane pane, string title, string body, bool seen, long now) { }
        public void RingAlertBell(Pane pane, long now) { }
        public void Toast(ToastKind kind, string title, string? detail = null) { }
        public void OpenPalette(List<Command> commands, CommandPalette.Options options) { }
        public void Redraw() => Redraws++;
    }

    private readonly FakeWindow _window = new();
    private readonly Pane _here, _other, _background;
    private readonly Tab _open, _hidden;
    private readonly WindowOutputAlerts _sut;

    public BellAttentionTests()
    {
        _here = TestPanes.Spawn();
        _other = TestPanes.Spawn();
        _background = TestPanes.Spawn();
        _open = new Tab { Layout = new LayoutTree<Pane>(_here) };
        _open.Layout.Split(_here, _other, SplitAxis.Horizontal);
        _hidden = new Tab { Layout = new LayoutTree<Pane>(_background) };
        _window.Tabs.AddRange([_open, _hidden]);
        _window.ActiveTab = _open;
        _window.FocusedPane = _here;
        _sut = new WindowOutputAlerts(_window);
    }

    public void Dispose()
    {
        _here.Dispose();
        _other.Dispose();
        _background.Dispose();
    }

    private static void Ring(Pane pane) => pane.Term.Feed("\a"u8);

    [Test]
    public async Task ABellInATabThatIsNotShowingMarksThatTab()
    {
        // Arrange
        Ring(_background);

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_hidden.BellMark).IsTrue();
        await Assert.That(_open.BellMark).IsFalse();
        await Assert.That(_window.Redraws).IsEqualTo(1);
    }

    [Test]
    public async Task ABellInTheTabYouLookAtLeavesNoMark()
    {
        // Arrange: the other split of the open tab rings; it flashes in front of you
        Ring(_other);

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_open.BellMark).IsFalse();
        await Assert.That(_window.AttentionRequests).IsEqualTo(0);
    }

    [Test]
    public async Task ABellInAWindowWithoutFocusAsksForAttentionAndMarksTheOpenTab()
    {
        // Arrange
        _window.Focused = false;
        Ring(_here);

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.AttentionRequests).IsEqualTo(1);
        await Assert.That(_open.BellMark).IsTrue();
    }

    [Test]
    public async Task TheMarkStaysUntilYouOpenTheTab()
    {
        // Arrange
        Ring(_background);
        _sut.Tick(T0);

        // Act: later ticks without a bell, then the tab is opened
        _sut.Tick(T0 + 16);
        bool kept = _hidden.BellMark;
        _window.ActiveTab = _hidden;
        _window.FocusedPane = _background;
        _sut.Tick(T0 + 32);

        // Assert
        await Assert.That(kept).IsTrue();
        await Assert.That(_hidden.BellMark).IsFalse();
        await Assert.That(_background.BellMark).IsFalse();
    }

    [Test]
    public async Task OneBellAsksOnce()
    {
        // Arrange
        Ring(_background);

        // Act
        _sut.Tick(T0);
        _sut.Tick(T0 + 16);
        _sut.Tick(T0 + 32);

        // Assert
        await Assert.That(_window.AttentionRequests).IsEqualTo(1);
    }

    [Test]
    public async Task ABellThatRangWhileYouLookedIsNotKeptForLater()
    {
        // Arrange: the bell rings in the open tab, which you then leave
        Ring(_here);
        _sut.Tick(T0);

        // Act
        _window.ActiveTab = _hidden;
        _window.FocusedPane = _background;
        _sut.Tick(T0 + 16);

        // Assert
        await Assert.That(_open.BellMark).IsFalse();
    }

    [Test]
    public async Task WithTheSettingOffABellLeavesNoMarkAndAsksForNothing()
    {
        // Arrange
        _window.BellAttention = false;
        _window.Focused = false;
        Ring(_background);

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_hidden.BellMark).IsFalse();
        await Assert.That(_window.AttentionRequests).IsEqualTo(0);
    }

    [Test]
    public async Task AnAgentsBellIsLeftToTheAgentStatus()
    {
        // Arrange
        _background.Agent.Definition = AgentCatalog.Claude;
        Ring(_background);

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_hidden.BellMark).IsFalse();
        await Assert.That(_window.AttentionRequests).IsEqualTo(0);
    }

    [Test]
    public async Task PausedOutputAlertsDoNotSilenceTheBell()
    {
        // Arrange
        _window.OutputAlerts.Paused = true;
        Ring(_background);

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_hidden.BellMark).IsTrue();
    }
}
