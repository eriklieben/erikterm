using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>[[alert]] in the config: parsing and validation (OutputAlerts.cs).</summary>
public class OutputAlertConfigTests
{
    /// <summary>
    /// Whether the compiled pattern matches <paramref name="line"/>, without its time limit: the limit is wall-clock time
    /// and a pattern's first match also compiles the engine's code, which can take longer on a busy machine.
    /// </summary>
    private static bool Matches(Regex pattern, string line) => new Regex(pattern.ToString(), pattern.Options).IsMatch(line);

    [Test]
    public async Task ReadsEveryField()
    {
        // Arrange
        const string toml = """
            [[alert]]
            match = "(?i)\\b(error|failed)\\b"
            action = "tab"
            when = "always"
            name = "Build failed"
            color = "Yellow"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);
        var rule = r.Settings.Alerts.Single();

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(rule.Name).IsEqualTo("Build failed");
        await Assert.That(rule.Action).IsEqualTo(AlertAction.Tab);
        await Assert.That(rule.When).IsEqualTo(AlertWhen.Always);
        await Assert.That(rule.Color).IsEqualTo("yellow");
        await Assert.That(Matches(rule.Pattern, "3 tests FAILED")).IsTrue();
    }

    [Test]
    public async Task DefaultsToNotifyWhenUnfocusedNamedAfterThePattern()
    {
        // Arrange
        const string toml = """
            [[alert]]
            match = "listening on"
            """;

        // Act
        var rule = SettingsLoader.Parse(toml).Settings.Alerts.Single();

        // Assert
        await Assert.That(rule.Action).IsEqualTo(AlertAction.Notify);
        await Assert.That(rule.When).IsEqualTo(AlertWhen.Unfocused);
        await Assert.That(rule.Name).IsEqualTo("listening on");
        await Assert.That(rule.Color).IsNull();
    }

    [Test]
    public async Task ABadRegularExpressionIsReportedAndOnlyThatRuleSkipped()
    {
        // Arrange
        const string toml = """
            [[alert]]
            match = "error("
            [[alert]]
            match = "warning"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.Alerts.Select(a => a.Name)).IsEquivalentTo(["warning"]);
        await Assert.That(r.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(r.Diagnostics[0]).Contains("alert[1]: match isn't a valid regular expression");
    }

    [Test]
    [Arguments("action = \"shout\"", "action \"shout\"")]
    [Arguments("when = \"sometimes\"", "when \"sometimes\"")]
    [Arguments("color = \"plaid\"", "color")]
    [Arguments("name = 3", "name must be a string")]
    [Arguments("pattern = \"x\"", "unknown field 'pattern'")]
    public async Task BadFieldsAreReported(string line, string expected)
    {
        // Arrange
        string toml = $"[[alert]]\nmatch = \"x\"\n{line}\n";

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(string.Join("\n", r.Diagnostics)).Contains(expected);
    }

    [Test]
    public async Task ARuleWithoutMatchIsSkipped()
    {
        // Arrange
        const string toml = """
            [[alert]]
            name = "nothing"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.Alerts).IsEmpty();
        await Assert.That(r.Diagnostics[0]).Contains("needs match");
    }

    [Test]
    public async Task PatternsUseTheNonBacktrackingEngineWithATimeout()
    {
        // Arrange
        const string pattern = "(a+)+$";

        // Act
        bool ok = OutputAlerts.TryCompile(pattern, out var regex, out _);

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That(regex.Options.HasFlag(RegexOptions.NonBacktracking)).IsTrue();
        await Assert.That(regex.MatchTimeout).IsEqualTo(OutputAlerts.MatchTimeout);
    }

    [Test]
    public async Task TheTemporaryRuleIsLiteralInAnyCaseWithTheTimeLimit()
    {
        // Arrange
        const string text = "a.b";

        // Act
        var rule = OutputAlerts.Literal(text);

        // Assert
        await Assert.That(rule.Pattern.MatchTimeout).IsEqualTo(OutputAlerts.MatchTimeout);
        await Assert.That(new OutputAlertSet().MatchTimeout).IsEqualTo(OutputAlerts.MatchTimeout);
        await Assert.That(Matches(rule.Pattern, "see A.B here")).IsTrue();
        await Assert.That(Matches(rule.Pattern, "see axb here")).IsFalse();
    }

    [Test]
    public async Task PatternsTheNonBacktrackingEngineCantRunStillWork()
    {
        // Arrange
        const string pattern = @"(\w+) \1"; // a backreference

        // Act
        bool ok = OutputAlerts.TryCompile(pattern, out var regex, out _);

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That(regex.Options.HasFlag(RegexOptions.NonBacktracking)).IsFalse();
        await Assert.That(regex.MatchTimeout).IsEqualTo(OutputAlerts.MatchTimeout);
        await Assert.That(Matches(regex, "error error")).IsTrue();
    }
}

/// <summary>The reader-thread side: completed lines, budgets and repeats (OutputAlertMatcher.cs).</summary>
public class OutputAlertMatcherTests
{
    private const long T0 = 1_000_000;

    /// <summary>
    /// No time limit: these tests are about which lines match, and a pattern's first match, which compiles the engine's
    /// code, can run past <see cref="OutputAlerts.MatchTimeout"/> on a busy machine and lose the line.
    /// </summary>
    private static readonly TimeSpan NoTimeout = Regex.InfiniteMatchTimeout;

    private static OutputAlertRule Rule(string pattern, string name = "Alert") =>
        OutputAlerts.TryCompile(pattern, NoTimeout, out var regex, out _) ? new OutputAlertRule(name, regex, AlertAction.Notify, AlertWhen.Unfocused) : throw new ArgumentException(pattern);

    private static (OutputAlertMatcher Matcher, OutputAlertSet Set) New(params OutputAlertRule[] rules)
    {
        var set = new OutputAlertSet { Rules = rules };
        return (new OutputAlertMatcher(set), set);
    }

    private static void Feed(OutputAlertMatcher m, string text, long now = T0, bool alternateScreen = false) =>
        m.Feed(Encoding.UTF8.GetBytes(text), now, alternateScreen);

    private static List<AlertHit> Drain(OutputAlertMatcher m)
    {
        var hits = new List<AlertHit>();
        while (m.Hits.TryDequeue(out var hit)) hits.Add(hit);
        return hits;
    }

    [Test]
    public async Task ALineMatchesOnlyOnceItIsComplete()
    {
        // Arrange
        var (m, _) = New(Rule("error"));
        Feed(m, "error: something");
        int before = m.Hits.Count;

        // Act
        Feed(m, " broke\r\n");

        // Assert
        await Assert.That(before).IsEqualTo(0);
        await Assert.That(Drain(m).Select(h => h.Line)).IsEquivalentTo(["error: something broke"]);
    }

    [Test]
    public async Task ALineSplitAcrossReadsMatchesWhole()
    {
        // Arrange
        var (m, _) = New(Rule("^error: build failed$"));

        // Act
        Feed(m, "err");
        Feed(m, "or: build ");
        Feed(m, "failed\n");

        // Assert
        await Assert.That(Drain(m).Count).IsEqualTo(1);
    }

    [Test]
    public async Task EscapeSequencesAreNotPartOfTheLine()
    {
        // Arrange
        var (m, _) = New(Rule("^FAILED tests/a.py$"));

        // Act
        Feed(m, "\e[1;31mFAILED\e[0m tests/a.py\e]8;;file:///x\e\\\e]0;title\a\r\n");

        // Assert
        await Assert.That(Drain(m).Single().Line).IsEqualTo("FAILED tests/a.py");
    }

    [Test]
    public async Task ACarriageReturnStartsTheLineOver()
    {
        // Arrange
        var (m, _) = New(Rule("error"));

        // Act
        Feed(m, "checking error log 10%\rall good\r\n"); // what the screen ends up showing is "all good"

        // Assert
        await Assert.That(m.Hits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task TheSameRuleWaitsBeforeMatchingAgainInThePane()
    {
        // Arrange
        var (m, _) = New(Rule("error"));
        Feed(m, "error 1\nerror 2\n", T0);
        Feed(m, "error 3\n", T0 + OutputAlertMatcher.RepeatMs - 1);
        int burst = Drain(m).Count;

        // Act
        Feed(m, "error 4\n", T0 + OutputAlertMatcher.RepeatMs);

        // Assert
        await Assert.That(burst).IsEqualTo(1);
        await Assert.That(Drain(m).Single().Line).IsEqualTo("error 4");
    }

    [Test]
    public async Task EachRuleHasItsOwnWait()
    {
        // Arrange
        var (m, _) = New(Rule("error", "errors"), Rule("failed", "failures"));

        // Act
        Feed(m, "error: test failed\n");

        // Assert
        await Assert.That(Drain(m).Select(h => h.Rule.Name)).IsEquivalentTo(["errors", "failures"]);
    }

    [Test]
    public async Task AFloodPastTheBudgetIsSkippedUntilTheNextSecond()
    {
        // Arrange
        var (m, _) = New(Rule("needle"));
        var flood = new StringBuilder();
        for (int i = 0; i < OutputAlertMatcher.MaxLinesPerSecond; i++) flood.Append("line\n");
        Feed(m, flood.ToString(), T0);

        // Act
        Feed(m, "needle 1\n", T0 + 500); // over budget: not looked at
        Feed(m, "needle 2\n", T0 + 1000);

        // Assert
        await Assert.That(Drain(m).Select(h => h.Line)).IsEquivalentTo(["needle 2"]);
    }

    [Test]
    public async Task AByteBudgetCapsHowMuchIsScanned()
    {
        // Arrange
        var (m, _) = New(Rule("needle"));
        var big = new byte[OutputAlertMatcher.MaxBytesPerSecond];
        Array.Fill(big, (byte)'x');

        // Act
        m.Feed(big, T0);
        Feed(m, "\nneedle\n", T0 + 10);

        // Assert
        await Assert.That(m.Hits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task NothingMatchesWhilePaused()
    {
        // Arrange
        var (m, set) = New(Rule("error"));
        set.Paused = true;

        // Act
        Feed(m, "error\n");

        // Assert
        await Assert.That(m.Hits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ALineThatStartedWhilePausedDoesNotMatchAfterResuming()
    {
        // Arrange
        var (m, set) = New(Rule("^error: x$"));
        set.Paused = true;
        Feed(m, "error");
        set.Paused = false;

        // Act
        Feed(m, ": x\n");

        // Assert
        await Assert.That(m.Hits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task FullScreenProgramsAreNotMatched()
    {
        // Arrange
        var (m, _) = New(Rule("error"));

        // Act
        Feed(m, "error in the editor\n", alternateScreen: true);

        // Assert
        await Assert.That(m.Hits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ATemporaryRuleFiresOnceAndIsGone()
    {
        // Arrange
        var (m, _) = New();
        m.Once = OutputAlerts.Literal("Listening on", NoTimeout);

        // Act
        Feed(m, "server: listening on :8080\nserver: listening on :8081\n");

        // Assert
        var hit = Drain(m).Single();
        await Assert.That(hit.Once).IsTrue();
        await Assert.That(hit.Line).IsEqualTo("server: listening on :8080");
        await Assert.That(m.Once).IsNull();
    }

    [Test]
    public async Task OnlyTheFirstPartOfAVeryLongLineIsKept()
    {
        // Arrange
        var (m, _) = New(Rule("end"));

        // Act
        Feed(m, new string('x', OutputAlertMatcher.MaxLineBytes) + " end\n");

        // Assert
        await Assert.That(m.Hits.Count).IsEqualTo(0);
    }
}

/// <summary>The window side: who is looking, the tab's dot, the temporary rule (WindowOutputAlerts.cs).</summary>
[RunOn(OS.Linux | OS.MacOs)] // real panes (TestPanes)
public class WindowOutputAlertsTests : IDisposable
{
    private const long T0 = 1_000_000;

    private sealed class FakeWindow : IOutputAlertWindow
    {
        // No time limit for the temporary rule: a cold first match can run past the real one on a busy machine.
        public OutputAlertSet OutputAlerts { get; } = new() { MatchTimeout = Regex.InfiniteMatchTimeout };
        public List<Tab> Tabs { get; } = [];
        IReadOnlyList<Tab> IOutputAlertWindow.AlertTabs => Tabs;
        public Pane FocusedPane { get; set; } = null!;
        public Tab ActiveTab = null!;
        public bool Focused = true;
        public readonly List<(int TabIndex, int PaneId, string Title, string Body)> Delivered = [];
        public readonly List<string> Toasts = [];
        public readonly List<int> Bells = [];
        public bool IsPaneSeen(Tab tab, Pane pane) => Focused && pane == FocusedPane && tab == ActiveTab;
        public void DeliverAlert(int tabIndex, Pane pane, string title, string body, bool seen, long now) => Delivered.Add((tabIndex, pane.Id, title, body));
        public void RingAlertBell(Pane pane, long now) => Bells.Add(pane.Id);
        public bool BellAttention => true;
        public bool IsTabSeen(Tab tab) => Focused && tab == ActiveTab;
        public void AskForAttention() { }
        public void Toast(ToastKind kind, string title, string? detail = null) => Toasts.Add(title);
        public void OpenPalette(List<Command> commands, CommandPalette.Options options) { }
        public void Redraw() { }
    }

    private readonly FakeWindow _window = new();
    private readonly Pane _here, _other, _background;
    private readonly WindowOutputAlerts _sut;

    public WindowOutputAlertsTests()
    {
        _here = Pane();
        _other = Pane();
        _background = Pane();
        var first = new Tab { Layout = new LayoutTree<Pane>(_here) };
        first.Layout.Split(_here, _other, SplitAxis.Horizontal);
        var second = new Tab { Layout = new LayoutTree<Pane>(_background) };
        _window.Tabs.AddRange([first, second]);
        _window.ActiveTab = first;
        _window.FocusedPane = _here;
        _sut = new WindowOutputAlerts(_window);
    }

    private Pane Pane()
    {
        var pane = TestPanes.Spawn();
        pane.Alerts = new OutputAlertMatcher(_window.OutputAlerts);
        return pane;
    }

    public void Dispose()
    {
        _here.Dispose();
        _other.Dispose();
        _background.Dispose();
    }

    private void Rules(params OutputAlertRule[] rules) => _window.OutputAlerts.Rules = rules;

    private static OutputAlertRule Rule(AlertAction action = AlertAction.Notify, AlertWhen when = AlertWhen.Unfocused, string? color = null) =>
        new("Build failed", new Regex("error"), action, when, color);

    private static void Print(Pane pane, string text) => pane.Alerts!.Feed(Encoding.UTF8.GetBytes(text), T0);

    [Test]
    public async Task APaneYouAreNotLookingAtNotifies()
    {
        // Arrange
        Rules(Rule());
        Print(_other, "error: x\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Delivered).IsEquivalentTo([(0, _other.Id, "Build failed", "error: x")]);
    }

    [Test]
    public async Task ThePaneYouAreLookingAtStaysQuiet()
    {
        // Arrange
        Rules(Rule());
        Print(_here, "error: x\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Delivered).IsEmpty();
        await Assert.That(_window.Toasts).IsEmpty();
    }

    [Test]
    public async Task ThePaneYouLookedAtCountsAsUnfocusedOnceTheWindowLosesFocus()
    {
        // Arrange
        Rules(Rule());
        _window.Focused = false;
        Print(_here, "error: x\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Delivered.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AlwaysShowsAToastForThePaneYouAreLookingAt()
    {
        // Arrange
        Rules(Rule(when: AlertWhen.Always));
        Print(_here, "error: x\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Toasts).IsEquivalentTo(["Build failed"]);
    }

    [Test]
    public async Task ATabRuleMarksThePanesTabInItsColor()
    {
        // Arrange
        Rules(Rule(AlertAction.Tab, color: "yellow"));
        Print(_background, "error: x\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_background.AlertMark).IsEqualTo("yellow");
        await Assert.That(_window.Tabs[1].AlertMark).IsEqualTo("yellow");
        await Assert.That(_window.Tabs[0].AlertMark).IsNull();
    }

    [Test]
    public async Task LookingAtThePaneClearsTheMark()
    {
        // Arrange
        Rules(Rule(AlertAction.Tab));
        Print(_other, "error: x\n");
        _sut.Tick(T0);
        bool marked = _window.Tabs[0].AlertMark == WindowOutputAlerts.DefaultMarkColor;

        // Act
        _window.FocusedPane = _other;
        _sut.Tick(T0 + 16);

        // Assert
        await Assert.That(marked).IsTrue();
        await Assert.That(_other.AlertMark).IsNull();
        await Assert.That(_window.Tabs[0].AlertMark).IsNull();
    }

    [Test]
    public async Task ABellRuleRingsThePane()
    {
        // Arrange
        Rules(Rule(AlertAction.Bell));
        Print(_other, "error: x\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Bells).IsEquivalentTo([_other.Id]);
    }

    [Test]
    public async Task AlertWhenThisPanePrintsNotifiesOnce()
    {
        // Arrange
        _sut.AddOnce(_other, "  listening  ");
        Print(_other, "Server listening on :3000\nServer listening on :3001\n");

        // Act
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Delivered).IsEquivalentTo([(0, _other.Id, "Printed: listening", "Server listening on :3000")]);
        await Assert.That(_other.Alerts!.Once).IsNull();
    }

    [Test]
    public async Task TheTemporaryRuleIsOnlyForItsPane()
    {
        // Arrange
        _sut.AddOnce(_other, "listening");

        // Act
        Print(_background, "listening\n");
        _sut.Tick(T0);

        // Assert
        await Assert.That(_window.Delivered).IsEmpty();
        await Assert.That(_other.Alerts!.Once).IsNotNull();
    }

    [Test]
    public async Task PausingStopsAlertsAndResumingBringsThemBack()
    {
        // Arrange
        Rules(Rule());
        _sut.Execute("ToggleOutputAlerts");
        Print(_other, "error: 1\n");
        _sut.Tick(T0);
        int whilePaused = _window.Delivered.Count;

        // Act
        _sut.Execute("ToggleOutputAlerts");
        Print(_other, "error: 2\n");
        _sut.Tick(T0);

        // Assert
        await Assert.That(whilePaused).IsEqualTo(0);
        await Assert.That(_window.Delivered.Select(d => d.Body)).IsEquivalentTo(["error: 2"]);
    }

    [Test]
    public async Task ThePaletteOffersPauseOrResume()
    {
        // Arrange
        Rules(Rule());
        var list = new List<Command>();
        _sut.AddCommands(list, _ => []);
        _sut.Execute("ToggleOutputAlerts");

        // Act
        var paused = new List<Command>();
        _sut.AddCommands(paused, _ => []);

        // Assert
        await Assert.That(list.Select(c => c.Title)).Contains("Pause Output Alerts  (1 rule)");
        await Assert.That(paused.Select(c => c.Title)).Contains("Resume Output Alerts");
        await Assert.That(list.Select(c => c.Title)).Contains("Alert When This Pane Prints…");
    }
}
