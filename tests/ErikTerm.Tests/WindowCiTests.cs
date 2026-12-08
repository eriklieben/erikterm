using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>The corner box's CI part on a window (WindowFeatures/WindowCi.cs): links, toast titles, the scan, the spinner.</summary>
public class WindowCiTests
{
    [Test]
    [Arguments("https://github.com/you/erikterm/pull/44", true)]
    [Arguments("https://dev.azure.com/contoso/web/_build/results?buildId=1", true)]
    [Arguments("https://contoso.visualstudio.com/web/_git/shop/pullrequest/7", true)]
    [Arguments("http://dev.azure.com/contoso/web/_build", false)]
    [Arguments("https://example.com/dev.azure.com", false)]
    [Arguments("https://dev.azure.com/a b", false)]
    [Arguments("https://dev.azure.com/\"x\"", false)]
    [Arguments("not a link", false)]
    public async Task Only_https_links_to_GitHub_or_Azure_DevOps_go_to_the_browser(string url, bool expected)
    {
        // Act
        bool ci = WindowCi.IsCiUrl(url);

        // Assert
        await Assert.That(ci).IsEqualTo(expected);
    }

    [Test]
    public async Task A_link_as_long_as_a_page_is_not_a_CI_link()
    {
        // Arrange
        string url = "https://dev.azure.com/" + new string('a', 2048);

        // Act
        bool ci = WindowCi.IsCiUrl(url);

        // Assert
        await Assert.That(ci).IsFalse();
    }

    [Test]
    [Arguments("MainPassed", "release passed")]
    [Arguments("MainFailed", "release failed")]
    [Arguments("ChecksPassed", "CI passed")]
    [Arguments("ChecksFailed", "CI failed")]
    public async Task The_toast_names_the_base_branch_for_its_build_and_says_CI_for_a_PRs_checks(string ev, string expected)
    {
        // Arrange
        var parsed = Enum.Parse<CiEvent>(ev);

        // Act
        string title = WindowCi.AnnounceTitle(parsed, "release");

        // Assert
        await Assert.That(title).IsEqualTo(expected);
    }

    [Test]
    [Arguments("git push origin fix/x", true)]
    [Arguments("  gh pr create --fill", true)]
    [Arguments("gh pr merge 44 --squash", true)]
    [Arguments("az repos pr create --title x", true)]
    [Arguments("az repos pr update --id 7", true)]
    [Arguments("git pull", false)]
    [Arguments("gh pr view", false)]
    public async Task Pushes_and_PRs_made_or_merged_from_the_shell_count_as_a_push(string command, bool expected)
    {
        // Act
        bool push = WindowCi.IsPush(command);

        // Assert
        await Assert.That(push).IsEqualTo(expected);
    }
}

/// <summary>WindowCi on a window with real panes and made-up tracks (cifake), which are never fetched.</summary>
public class WindowCiScanTests : IDisposable
{
    // Made in each test, never in the constructor: the window's panes are real ptys running /bin/sh, which only the
    // Unix runs (RunOn) may start.
    private FakeFeatureWindow _window = null!;
    private readonly BackgroundJobs _jobs = new(() => { });
    private WindowCi _ci = null!;
    private readonly InfoBar InfoBar = new();
    private long _now = 1_000_000;

    private void Open(Settings? settings = null)
    {
        _window = new FakeFeatureWindow(settings);
        var tracks = new PaneTracks();
        var launches = new WindowLaunches(_window, _window, null!);
        var github = new WindowGitHub(_window, _jobs, tracks, launches, new Lock());
        _ci = new WindowCi(_window, _window, _jobs, new CiSources(tracks, github), launches, InfoBar, new Lock());
    }

    public void Dispose()
    {
        _window?.Dispose();
        GC.SuppressFinalize(this);
    }

    private CiTrack Fake(string state)
    {
        _ci.RunScriptStep("cifake", state);
        return _window.Focused.Agent.Ci!;
    }

    private void ScanFor(int seconds)
    {
        for (int i = 0; i <= seconds; i++)
        {
            _ci.Scan(_now);
            _now += 1000;
        }
    }

    /// <summary>A host that answers with what the test set, and records what was asked.</summary>
    private sealed class ScriptedProvider(CiHost host) : ICiProvider
    {
        public CiResult<CiPr> Pr = CiResult<CiPr>.Not(CiOutcome.NotFound);
        public CiResult<CiBuild> Build = CiResult<CiBuild>.Not(CiOutcome.NotFound);
        public readonly List<string> Asked = [];
        public CiHost Host => host;
        public string Tool => host == CiHost.GitHub ? "gh" : "az";
        public string LoginHint => host == CiHost.GitHub ? "gh auth login" : "az login";
        public string PrPrefix => host == CiHost.GitHub ? "#" : "!";
        public CiResult<CiPr> PullRequest(in CiQuery q)
        {
            lock (Asked) Asked.Add($"pr {q.Pr}");
            return Pr;
        }
        public CiResult<CiBuild> BaseBuild(in CiQuery q, string baseBranch, string? mergeCommit, bool detailed)
        {
            lock (Asked) Asked.Add($"build {baseBranch}");
            return Build;
        }
        public string[]? LogCommand(CiRow row) => null;
        public CiFailureLogs FailureLogs(in CiQuery q, IReadOnlyList<CiRow> rows)
        {
            lock (Asked) Asked.Add("logs");
            return CiFailureLogs.LinksOnly(rows, "none");
        }
        /// <summary>How the PR merges (null: it can't be worked out, <see cref="HowError"/> says why).</summary>
        public CiMergeHow? How = CiMergeHow.Squash;
        public string? HowError;
        /// <summary>What the merge command says: null when it worked.</summary>
        public string? MergeError;
        public CiMergeHow? MergeHow(in CiQuery q, PrMergeMethod setting, out string? error)
        {
            error = HowError;
            return How;
        }
        public string[] MergeArgv(in CiQuery q, int pr, CiMergeHow how, string? head) => ["merge", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), head ?? "-"];
        public string? Merge(in CiQuery q, string[] argv)
        {
            lock (Asked) Asked.Add(string.Join(' ', argv));
            return MergeError;
        }
    }

    /// <summary>A made-up track that is fetched (from <paramref name="provider"/>) on the next scan.</summary>
    private CiTrack Fetching(string state, ScriptedProvider provider)
    {
        var t = Fake(state);
        t.Provider = provider;
        t.State.InFlight = false;
        RefreshPolicy.Request(ref t.State);
        return t;
    }

    private async Task Settle()
    {
        for (int i = 0; i < 200 && _jobs.Busy; i++)
        {
            _jobs.Drain();
            await Task.Delay(10);
        }
        _jobs.Drain();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Azure_DevOps_checks_that_fail_while_you_look_elsewhere_toast_with_open_and_send()
    {
        // Arrange
        Open();
        _window.Focused.Agent.Definition = AgentCatalog.Claude;
        var provider = new ScriptedProvider(CiHost.AzureDevOps);
        var t = Fetching("ado-running", provider);
        provider.Pr = CiResult<CiPr>.Of(t.Pr! with { Checks = [new CiRow("PR validation #20261206.4", CiMark.Fail)] });
        _window.IsFocused = false;

        // Act
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(provider.Asked).IsEquivalentTo(["pr 128", "build main"], CollectionOrdering.Matching);
        await Assert.That(_window.Toasts[^1]).IsEqualTo((ToastKind.Error, "CI failed", (string?)"!128 Add invoice export"));
        await Assert.That(_window.ToastButtons[^1].Select(b => b.Label)).IsEquivalentTo(["Open", WindowCi.SendLabel], CollectionOrdering.Matching);
        await Assert.That(t.Pr!.Checks.Single().Mark).IsEqualTo(CiMark.Fail);
        await Assert.That(t.State.InFlight).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    [Arguments(false, 1)]
    [Arguments(true, 0)]
    public async Task Azure_DevOps_checks_that_pass_toast_with_open_only_unless_you_look_at_them(bool looking, int toasts)
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.AzureDevOps);
        var t = Fetching("ado-running", provider);
        provider.Pr = CiResult<CiPr>.Of(t.Pr! with { Checks = [new CiRow("PR validation #20261206.4", CiMark.Pass)] });
        _window.IsFocused = looking;

        // Act
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(t.Pr!.Checks.Single().Mark).IsEqualTo(CiMark.Pass);
        await Assert.That(_window.Toasts.Count).IsEqualTo(toasts);
        if (toasts == 0) return;
        await Assert.That(_window.Toasts[0]).IsEqualTo((ToastKind.Success, "CI passed", (string?)"!128 Add invoice export"));
        await Assert.That(_window.ToastButtons[0].Select(b => b.Label)).IsEquivalentTo(["Open"], CollectionOrdering.Matching);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task GitHub_checks_ending_leave_the_toast_to_the_tab_badge()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = Fetching("running", provider);
        provider.Pr = CiResult<CiPr>.Of(t.Pr! with { Checks = [new CiRow("build", CiMark.Pass)] });
        _window.IsFocused = false;

        // Act
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(provider.Asked[0]).IsEqualTo("pr 44");
        await Assert.That(t.Pr!.Checks.Single().Name).IsEqualTo("build");
        await Assert.That(_window.Toasts.Count).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Without_azs_extension_or_a_sign_in_the_hint_says_how_once_per_host()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.AzureDevOps) { Pr = CiResult<CiPr>.Not(CiOutcome.NoExtension) };
        var t = Fetching("ado", provider);

        // Act
        _ci.Scan(_now);
        await Settle();
        provider.Pr = CiResult<CiPr>.Not(CiOutcome.SignedOut);
        t.State.BlockedUntil = 0;
        RefreshPolicy.RequestAt(ref t.State, _now + 1000); // as the palette's Refresh CI does
        _ci.Scan(_now + 1000);
        await Settle();

        // Assert
        await Assert.That(provider.Asked.Count).IsEqualTo(2);
        await Assert.That(_window.Toasts).IsEquivalentTo(
            [(ToastKind.Info, "Azure DevOps CI needs a sign-in", (string?)"Run az extension add --name azure-devops to see checks in the corner box")],
            CollectionOrdering.Matching);
        await Assert.That(t.Pr).IsNull();
        await Assert.That(t.Error).IsEqualTo(CiOutcome.SignedOut);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // the window's panes are real ptys running /bin/sh (TestPanes)
    public async Task A_scan_keeps_a_made_up_track_on_its_pane_and_cifake_off_takes_it_away()
    {
        // Arrange
        Open();
        var pane = _window.Focused;
        var fake = Fake("running");

        // Act
        _ci.Scan(_now);
        var kept = pane.Agent.Ci;
        float shown = pane.Agent.CiAppear.Target;
        bool handled = _ci.RunScriptStep("cifake", "off");
        _ci.Scan(_now + 1000);

        // Assert
        await Assert.That(kept).IsSameReferenceAs(fake);
        await Assert.That(shown).IsEqualTo(1f);
        await Assert.That(handled).IsTrue();
        await Assert.That(pane.Agent.Ci).IsNull();
        await Assert.That(_ci.RunScriptStep("other", "x")).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Main_passed_leaves_after_eight_seconds_on_screen_and_the_part_fades_out()
    {
        // Arrange
        Open();
        var pane = _window.Focused;
        var fake = Fake("main-passed");

        // Act
        ScanFor(4);
        var halfway = fake.Phase;
        ScanFor(5);

        // Assert
        await Assert.That(halfway).IsEqualTo(CiPhase.MainPassed);
        await Assert.That(fake.Phase).IsEqualTo(CiPhase.Done);
        await Assert.That(pane.Agent.Ci).IsSameReferenceAs(fake);
        await Assert.That(pane.Agent.CiAppear.Target).IsEqualTo(0f);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Main_passed_waits_while_the_window_is_in_the_background()
    {
        // Arrange
        Open();
        var fake = Fake("main-passed");
        _window.IsFocused = false;

        // Act
        ScanFor(12);

        // Assert
        await Assert.That(fake.Phase).IsEqualTo(CiPhase.MainPassed);
        await Assert.That(fake.ShownMs).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_failed_merge_build_leaves_once_it_was_seen_and_its_box_is_closed()
    {
        // Arrange
        Open();
        var pane = _window.Focused;
        var fake = Fake("main-failed");
        pane.Agent.BoxExpanded = true;
        _ci.Seen(fake);
        bool seen = fake.Seen;

        // Act
        _ci.Scan(_now);
        var whileOpen = fake.Phase;
        pane.Agent.BoxExpanded = false;
        _ci.Scan(_now + 1000);

        // Assert
        await Assert.That(seen).IsTrue();
        await Assert.That(whileOpen).IsEqualTo(CiPhase.MainFailed);
        await Assert.That(fake.Phase).IsEqualTo(CiPhase.Done);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Only_a_failed_merge_build_is_marked_seen()
    {
        // Arrange
        Open();
        var open = Fake("failed");

        // Act
        _ci.Seen(open);

        // Assert
        await Assert.That(open.Seen).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_log_without_a_command_or_a_CI_link_opens_nothing_but_counts_as_seen()
    {
        // Arrange
        Open();
        var fake = Fake("main-failed");
        var row = new CiRow("deploy", CiMark.Fail, Url: "https://example.com/log");

        // Act
        _ci.OpenLog(fake, row);
        _ci.OpenBrowser(fake, null);

        // Assert
        await Assert.That(fake.Seen).IsTrue();
        await Assert.That(_window.Toasts.Count).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task The_ring_spins_while_checks_run_and_not_once_they_settled_or_with_animations_off()
    {
        // Arrange
        Open();
        Fake("running");
        bool running = _ci.Spins();
        Fake("passed");
        bool passed = _ci.Spins();
        Fake("running");
        _ci.BoxesHidden = () => true;
        bool hidden = _ci.Spins();
        _window.Dispose();
        Open(new Settings { AnimationDurationMs = 0 });
        Fake("running");

        // Act
        bool still = _ci.Spins();

        // Assert
        await Assert.That(running).IsTrue();
        await Assert.That(passed).IsFalse();
        await Assert.That(hidden).IsFalse();
        await Assert.That(still).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task The_palette_offers_stop_following_for_a_merges_build_and_refresh_asks_again_now()
    {
        // Arrange
        Open();
        var fake = Fake("main-running");
        var commands = new List<Command>();
        _ci.AddCommands(commands);
        int redraws = _window.Redraws;
        fake.State.BlockedUntil = long.MaxValue;

        // Act
        commands.Single(c => c.Id == "ci:refresh").Run!();
        commands.Single(c => c.Id == "ci:stop").Run!();

        // Assert
        await Assert.That(commands.Select(c => c.Id)).Contains("ci:open-pr");
        await Assert.That(commands.Single(c => c.Id == "ci:stop").Title).IsEqualTo("Stop Following the Build");
        await Assert.That(fake.State.BlockedUntil).IsEqualTo(0);
        await Assert.That(fake.State.DueAt).IsGreaterThan(0);
        await Assert.That(fake.Phase).IsEqualTo(CiPhase.Done);
        await Assert.That(_window.Redraws).IsGreaterThan(redraws);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Without_git_status_neither_host_is_on_and_an_unknown_branch_feeds_no_badge()
    {
        // Arrange
        Open(new Settings { GitStatus = false });

        // Act
        bool github = _ci.Enabled(CiHost.GitHub);
        bool azure = _ci.Enabled(CiHost.AzureDevOps);
        bool feeds = _ci.FeedsBadge("/nowhere", "main");

        // Assert
        await Assert.That(github).IsFalse();
        await Assert.That(azure).IsFalse();
        await Assert.That(feeds).IsFalse();
    }

    /// <summary>Starts the watch on the focused pane's track and says yes to the question.</summary>
    private async Task WatchAndSayYes()
    {
        _ci.StartWatch(_window.Focused);
        await Settle();
        var question = InfoBar.Current!;
        question.Buttons.Single(b => b.Label == "Watch and Merge").Run();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_watched_PR_whose_checks_passed_merges_once_you_said_yes_to_the_command()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = Fetching("passed", provider);
        provider.Pr = CiResult<CiPr>.Of(t.Pr! with { HeadCommit = "abc1234def", Mergeable = CiMergeable.Clean });
        _ci.Scan(_now);
        await Settle();

        // Act
        await WatchAndSayYes();
        _ci.Scan(_now);
        await Settle();
        provider.Pr = CiResult<CiPr>.Of(provider.Pr.Value! with { State = CiPrState.Merged, MergeCommit = "790bbba1c2d3" });
        t.State.DueAt = 0;
        RefreshPolicy.RequestAt(ref t.State, _now); // the merge asked for a look on the real clock
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(provider.Asked).Contains("merge 44 abc1234def");
        await Assert.That(_window.Toasts[^1]).IsEqualTo((ToastKind.Success, "Merged #44", (string?)"Resolve SonarCloud issues"));
        await Assert.That(t.Watch).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_watched_PR_whose_checks_failed_sends_them_to_the_idle_agent_without_asking()
    {
        // Arrange
        Open();
        _window.Focused.Agent.Definition = AgentCatalog.Claude;
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = Fetching("failed", provider);
        provider.Pr = CiResult<CiPr>.Of(t.Pr! with { HeadCommit = "abc1234def", Mergeable = CiMergeable.Clean });
        _ci.Scan(_now);
        await Settle();

        // Act
        await WatchAndSayYes();
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(provider.Asked).Contains("logs");
        await Assert.That(provider.Asked.Any(a => a.StartsWith("merge", StringComparison.Ordinal))).IsFalse();
        await Assert.That(_window.Inputs.Single().Text).Contains("CI failed on PR #44");
        await Assert.That(t.Watch!.Rounds).IsEqualTo(1);
        await Assert.That(_window.Toasts[^1].Title).IsEqualTo("Sent CI failures to Claude");
    }

    /// <summary>A track on the focused pane that the scan fetches from <paramref name="provider"/>, with its PR as given.</summary>
    private async Task<CiTrack> Fetched(string state, ScriptedProvider provider, CiMergeable mergeable = CiMergeable.Clean)
    {
        var t = Fetching(state, provider);
        provider.Pr = CiResult<CiPr>.Of(t.Pr! with { HeadCommit = "abc1234def", Mergeable = mergeable });
        _ci.Scan(_now);
        await Settle();
        return t;
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task W_on_an_open_PR_asks_to_watch_it_and_on_a_watched_one_stops_watching()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = await Fetched("running", provider);
        var pane = _window.Focused;

        // Act
        _ci.ToggleWatch(t, pane.Agent);
        await Settle();
        var question = InfoBar.Current!;
        question.Buttons.Single(b => b.Label == "Watch and Merge").Run();
        var watching = t.Watch;
        var commands = new List<Command>();
        _ci.AddCommands(commands);
        _ci.ToggleWatch(t, pane.Agent);

        // Assert
        await Assert.That(question.Text).IsEqualTo("Watch #44 until it merges?");
        await Assert.That(question.Detail).StartsWith("Failed checks stop the watch. When the checks pass and GitHub allows the merge, erikterm runs: merge 44 ");
        await Assert.That(watching).IsNotNull();
        await Assert.That(commands.Single(c => c.Id == "ci:unwatch").Title).IsEqualTo("Stop Watching PR #44");
        await Assert.That(t.Watch).IsNull();
        await Assert.That(_window.Toasts[^1]).IsEqualTo((ToastKind.Info, "Stopped watching #44", (string?)null));
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task The_palette_watches_an_open_PR_and_stops_a_watched_one()
    {
        // Arrange
        Open();
        _window.Focused.Agent.Definition = AgentCatalog.Claude;
        var provider = new ScriptedProvider(CiHost.AzureDevOps);
        var t = await Fetched("ado-running", provider);
        var open = new List<Command>();
        _ci.AddCommands(open);

        // Act
        open.Single(c => c.Id == "ci:watch").Run!();
        await Settle();
        var question = InfoBar.Current!;
        question.Buttons.Single(b => b.Label == "Watch and Merge").Run();
        var watched = new List<Command>();
        _ci.AddCommands(watched);
        watched.Single(c => c.Id == "ci:unwatch").Run!();

        // Assert
        await Assert.That(open.Single(c => c.Id == "ci:watch").Title).IsEqualTo("Watch PR !128 Until Merged…");
        await Assert.That(question.Detail).StartsWith("Failed checks and merge conflicts go to Claude, up to 3 times. When the checks pass and Azure DevOps allows the merge");
        await Assert.That(t.Watch).IsNull();
        await Assert.That(_window.Toasts[^1].Title).IsEqualTo("Stopped watching !128");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Cancel_or_close_on_the_question_doesnt_watch()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = await Fetched("running", provider);

        // Act
        _ci.StartWatch(_window.Focused);
        await Settle();
        InfoBar.Current!.Buttons.Single(b => b.Label == "Cancel").Run();
        bool afterCancel = InfoBar.IsShown;
        _ci.StartWatch(_window.Focused);
        await Settle();
        InfoBar.Current!.Dismissed!();

        // Assert
        await Assert.That(afterCancel).IsFalse();
        await Assert.That(InfoBar.IsShown).IsFalse();
        await Assert.That(t.Watch).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_PR_whose_merge_method_cant_be_worked_out_isnt_watched_and_says_why()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub) { How = null, HowError = "the repository allows no merge method gh knows" };
        var t = await Fetched("running", provider);

        // Act
        bool started = _ci.StartWatch(_window.Focused);
        await Settle();

        // Assert
        await Assert.That(started).IsTrue();
        await Assert.That(InfoBar.IsShown).IsFalse();
        await Assert.That(t.Watch).IsNull();
        await Assert.That(_window.Toasts[^1]).IsEqualTo((ToastKind.Error, "Can't watch #44", (string?)"the repository allows no merge method gh knows"));
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_merge_the_host_refuses_stops_the_watch_and_says_why()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub) { MergeError = "the base branch policy prohibits the merge" };
        var t = await Fetched("passed", provider);

        // Act
        await WatchAndSayYes();
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(provider.Asked).Contains("merge 44 abc1234def");
        await Assert.That(t.Watch).IsNull();
        await Assert.That(_window.Toasts[^1]).IsEqualTo((ToastKind.Error, "#44 didn't merge", (string?)"the base branch policy prohibits the merge"));
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_watched_PR_behind_its_base_asks_the_idle_agent_to_bring_it_up_to_date()
    {
        // Arrange
        Open();
        _window.Focused.Agent.Definition = AgentCatalog.Claude;
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = await Fetched("passed", provider, CiMergeable.Behind);

        // Act
        await WatchAndSayYes();
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(provider.Asked.Any(a => a.StartsWith("merge", StringComparison.Ordinal))).IsFalse();
        await Assert.That(_window.Inputs.Single().Text).Contains("main");
        await Assert.That(t.Watch!.Rounds).IsEqualTo(1);
        await Assert.That(_window.Toasts[^1].Title).IsEqualTo("Sent the update request to Claude");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_watched_PR_whose_checks_fail_without_an_agent_stops_with_the_reason()
    {
        // Arrange
        Open();
        var provider = new ScriptedProvider(CiHost.GitHub);
        var t = await Fetched("failed", provider);

        // Act
        await WatchAndSayYes();
        _ci.Scan(_now);
        await Settle();

        // Assert
        await Assert.That(t.Watch).IsNull();
        await Assert.That(_window.Toasts[^1].Kind).IsEqualTo(ToastKind.Error);
        await Assert.That(_window.Toasts[^1].Title).IsEqualTo("Stopped watching #44");
        await Assert.That(_window.Toasts[^1].Detail).IsEqualTo("2 checks failed, and no coding agent runs in the pane to fix it");
    }
}
