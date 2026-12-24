using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;

namespace ErikTerm.Tests;

/// <summary>
/// The CI part's rules (Integrations/Ci/CiFollow.cs, CiRemote.cs, Ui/CiBox.cs' model): which remote is which host, a PR
/// through its merge to the base branch's build, polling, the tab that opens, and what the box says.
/// </summary>
public class CiFollowTests
{
    private static readonly DateTimeOffset Wall = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private static CiTrack Track(CiHost host = CiHost.GitHub) => new()
    {
        Root = "/repo", Branch = "fix/x",
        Remote = host == CiHost.GitHub ? CiRemote.GitHub("you/erikterm") : new CiRemote(CiHost.AzureDevOps, null, "contoso", "web", "shop"),
        Provider = new CiNameOnly(host),
    };

    private static CiPr Pr(CiPrState state = CiPrState.Open, params CiMark[] checks) => new()
    {
        Number = 44, Title = "Fix", Head = "fix/x", Base = "main", State = state,
        MergeCommit = state == CiPrState.Merged ? "790bbba1c2d3" : null,
        MergedAt = state == CiPrState.Merged ? Wall.AddMinutes(-1) : null,
        Checks = [.. checks.Select((m, i) => new CiRow("check " + i, m))],
    };

    private static CiBuild Build(CiMark mark, params CiMark[] rows) => new()
    {
        Branch = "main", Title = "CI", Commit = "790bbba1c2d3", Mark = mark, Rows = [.. rows.Select((m, i) => new CiRow("job " + i, m))],
    };

    // ---- Remotes --------------------------------------------------------------------------------

    [Test]
    [Arguments("https://dev.azure.com/contoso/web/_git/shop", "contoso", "web", "shop")]
    [Arguments("https://contoso@dev.azure.com/contoso/My%20Project/_git/shop.git", "contoso", "My Project", "shop")]
    [Arguments("git@ssh.dev.azure.com:v3/contoso/web/shop", "contoso", "web", "shop")]
    [Arguments("https://contoso.visualstudio.com/web/_git/shop", "contoso", "web", "shop")]
    [Arguments("https://contoso.visualstudio.com/DefaultCollection/web/_git/shop", "contoso", "web", "shop")]
    [Arguments("contoso@vs-ssh.visualstudio.com:v3/contoso/web/shop", "contoso", "web", "shop")]
    public async Task Azure_DevOps_remotes_give_organization_project_and_repository(string url, string org, string project, string repo)
    {
        // Act
        var r = CiRemote.Parse(url);

        // Assert
        await Assert.That(r).IsEqualTo(new CiRemote(CiHost.AzureDevOps, null, org, project, repo));
    }

    [Test]
    [Arguments("https://dev.azure.com/contoso/web/shop")]
    [Arguments("https://gitlab.com/you/erikterm.git")]
    [Arguments("https://evil.example/dev.azure.com/contoso/web/_git/shop")]
    [Arguments("git@ssh.dev.azure.com:v3/contoso/web")]
    public async Task Other_remotes_are_no_CI_host(string url)
    {
        // Act
        var r = CiRemote.Parse(url);

        // Assert
        await Assert.That(r).IsNull();
    }

    [Test]
    [Arguments("https://dev.azure.com/contoso/--query/_git/shop")]              // a project that would read as an option of az
    [Arguments("https://dev.azure.com/contoso/web/_git/--debug")]
    [Arguments("https://dev.azure.com/-contoso/web/_git/shop")]
    [Arguments("https://dev.azure.com/contoso/%2D%2Dhelp/_git/shop")]           // the same, percent-encoded
    [Arguments("git@ssh.dev.azure.com:v3/contoso/--output=tsv/shop")]
    [Arguments("https://dev.azure.com/contoso/web%1B%5D52/_git/shop")]          // a control character
    [Arguments("https://github.com/-R/x.git")]                                  // an owner that would read as an option of gh
    [Arguments("git@github.com:--repo/x")]
    public async Task A_remote_whose_parts_would_read_as_options_is_no_CI_host(string url)
    {
        // Arrange
        // Act
        var parsed = CiRemote.Parse(url);
        var fromConfig = CiRemote.FromRemotes("remote.origin.url " + url + "\n");
        string? slug = GitStatusParser.GitHubSlugFromRemotes("remote.origin.url " + url + "\n");

        // Assert
        await Assert.That(parsed).IsNull();
        await Assert.That(fromConfig).IsNull();
        await Assert.That(slug).IsNull();
    }

    [Test]
    public async Task Values_from_a_remote_or_a_branch_reach_az_and_gh_as_one_argument_with_their_option()
    {
        // Arrange: a project with a space and a branch as the HEAD file could name it
        var remote = CiRemote.Parse("https://dev.azure.com/contoso/My%20Project/_git/shop")!;
        var query = new CiQuery("/repo", "feature/x", remote);

        // Act
        string[] pr = AzureDevOpsCi.PrArgv(query), runs = AzureDevOpsCi.RunsArgv(remote, "refs/heads/main", 20), gh = GitHubCi.RunsArgv("main", null);

        // Assert
        await Assert.That(pr).Contains("--source-branch=feature/x").And.Contains("--project=My Project").And.Contains("--repository=shop");
        await Assert.That(runs).Contains("--branch=refs/heads/main").And.Contains("--project=My Project");
        await Assert.That(gh).Contains("--branch=main");
        await Assert.That(pr[Array.IndexOf(pr, "--org") + 1]).IsEqualTo("https://dev.azure.com/contoso");
    }

    [Test]
    [Arguments("-R", false)]
    [Arguments("--repo=other/repo", false)]
    [Arguments("main\u001b]52", false)]
    [Arguments("feature/x", true)]
    public async Task Only_a_branch_name_git_would_accept_starts_a_lookup(string branch, bool expected)
    {
        // Arrange
        // Act
        bool safe = ErikTerm.Ui.WorktreeList.IsSafeBranch(branch);

        // Assert
        await Assert.That(safe).IsEqualTo(expected);
    }

    [Test]
    public async Task Origin_wins_over_other_remotes_and_GitHub_is_recognised()
    {
        // Arrange
        const string config = "remote.fork.url https://dev.azure.com/contoso/web/_git/fork\nremote.origin.url git@github.com:you/erikterm.git\n";

        // Act
        var r = CiRemote.FromRemotes(config);

        // Assert
        await Assert.That(r).IsEqualTo(CiRemote.GitHub("you/erikterm"));
    }

    // ---- Following -------------------------------------------------------------------------------

    [Test]
    public async Task An_open_PR_shows_its_checks_and_no_PR_shows_nothing()
    {
        // Arrange
        var t = Track();

        // Act
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Pass, CiMark.Running)), null, 0, Wall);
        bool shownOpen = t.Shows;
        CiFollow.Apply(t, CiResult<CiPr>.Not(CiOutcome.NotFound), null, 1000, Wall);

        // Assert
        await Assert.That(shownOpen).IsTrue();
        await Assert.That(t.Phase).IsEqualTo(CiPhase.None);
        await Assert.That(t.Shows).IsFalse();
    }

    [Test]
    public async Task A_merge_is_followed_to_the_base_build_which_toasts_when_it_ends()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Pass)), null, 0, Wall);

        // Act
        var merged = CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged, CiMark.Pass)), CiResult<CiBuild>.Not(CiOutcome.NotFound), 1000, Wall);
        var phaseMerged = t.Phase;
        var running = CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged, CiMark.Pass)), CiResult<CiBuild>.Of(Build(CiMark.Running, CiMark.Pass, CiMark.Running)), 2000, Wall);
        var phaseRunning = t.Phase;
        var plan = CiFollow.Plan(t, mainTabOpen: false);
        var failed = CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged, CiMark.Pass)), CiResult<CiBuild>.Of(Build(CiMark.Fail, CiMark.Pass, CiMark.Fail)), 3000, Wall);

        // Assert
        await Assert.That(merged).IsEqualTo(CiEvent.None);
        await Assert.That(phaseMerged).IsEqualTo(CiPhase.Merged);
        await Assert.That(running).IsEqualTo(CiEvent.None);
        await Assert.That(phaseRunning).IsEqualTo(CiPhase.MainRunning);
        await Assert.That(plan).IsEqualTo((44, true, "790bbba1c2d3", true));
        await Assert.That(failed).IsEqualTo(CiEvent.MainFailed);
        await Assert.That(t.Phase).IsEqualTo(CiPhase.MainFailed);
        await Assert.That(t.Following).IsTrue();
    }

    [Test]
    public async Task A_PR_that_merged_long_ago_is_not_followed()
    {
        // Arrange
        var t = Track();
        var old = Pr(CiPrState.Merged) with { MergedAt = Wall.AddDays(-2) };

        // Act
        CiFollow.Apply(t, CiResult<CiPr>.Of(old), null, 0, Wall);

        // Assert
        await Assert.That(t.Phase).IsEqualTo(CiPhase.Done);
        await Assert.That(t.Shows).IsFalse();
    }

    [Test]
    public async Task Without_a_build_after_three_minutes_it_says_no_CI_then_leaves_after_being_seen()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Not(CiOutcome.NotFound), 1000, Wall);

        // Act
        CiFollow.Tick(t, 1000 + CiFollow.NoCiAfterMs, 250, shown: true, boxOpen: false);
        var noCi = t.Phase;
        var text = CiFollow.Collapsed(t, alone: false);
        bool gone = false;
        for (long ms = 0; ms <= CiFollow.NoCiShownMs; ms += 250) gone |= CiFollow.Tick(t, 1000 + CiFollow.NoCiAfterMs + ms, 250, shown: true, boxOpen: false);

        // Assert
        await Assert.That(noCi).IsEqualTo(CiPhase.NoCi);
        await Assert.That(text).IsEqualTo(new CiCollapsed(CiMark.Pass, "#44 merged", "· no CI", false));
        await Assert.That(gone).IsTrue();
        await Assert.That(t.Shows).IsFalse();
    }

    [Test]
    public async Task A_passed_build_leaves_after_being_on_screen_a_while_but_not_while_nobody_looks()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Of(Build(CiMark.Running, CiMark.Running)), 1000, Wall);
        var ev = CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Of(Build(CiMark.Pass, CiMark.Pass)), 2000, Wall);

        // Act
        CiFollow.Tick(t, 60_000, CiFollow.PassedShownMs * 2, shown: false, boxOpen: false);
        var unseen = t.Phase;
        CiFollow.Tick(t, 61_000, CiFollow.PassedShownMs, shown: true, boxOpen: false);

        // Assert
        await Assert.That(ev).IsEqualTo(CiEvent.MainPassed);
        await Assert.That(unseen).IsEqualTo(CiPhase.MainPassed);
        await Assert.That(t.Phase).IsEqualTo(CiPhase.Done);
    }

    [Test]
    public async Task A_failed_build_stays_until_seen_and_its_box_is_closed()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Of(Build(CiMark.Fail, CiMark.Fail)), 1000, Wall);

        // Act
        CiFollow.Tick(t, 600_000, 600_000, shown: true, boxOpen: false);
        var unseen = t.Phase;
        t.Seen = true;
        CiFollow.Tick(t, 600_250, 250, shown: true, boxOpen: true);
        var open = t.Phase;
        CiFollow.Tick(t, 600_500, 250, shown: true, boxOpen: false);

        // Assert
        await Assert.That(unseen).IsEqualTo(CiPhase.MainFailed);
        await Assert.That(open).IsEqualTo(CiPhase.MainFailed);
        await Assert.That(t.Phase).IsEqualTo(CiPhase.Done);
    }

    [Test]
    public async Task Stopping_ends_the_follow()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Of(Build(CiMark.Running, CiMark.Running)), 1000, Wall);

        // Act
        CiFollow.Stop(t, 2000);

        // Assert
        await Assert.That(t.Following).IsFalse();
        await Assert.That(t.Shows).IsFalse();
    }

    [Test]
    public async Task Offline_keeps_the_last_state_marked_stale_and_signed_out_drops_it()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Running)), null, 0, Wall);

        // Act
        CiFollow.Apply(t, CiResult<CiPr>.Not(CiOutcome.Offline), null, 1000, Wall.AddMinutes(1));
        var (stale, shows, fetched) = (t.Stale, t.Shows, t.FetchedAt);
        CiFollow.Apply(t, CiResult<CiPr>.Not(CiOutcome.SignedOut), null, 2000, Wall.AddMinutes(2));

        // Assert
        await Assert.That(stale).IsTrue();
        await Assert.That(shows).IsTrue();
        await Assert.That(fetched).IsEqualTo(Wall);
        await Assert.That(t.Shows).IsFalse();
    }

    [Test]
    public async Task Checks_that_finish_ask_for_a_toast()
    {
        // Arrange
        var t = Track(CiHost.AzureDevOps);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Pass, CiMark.Running)), null, 0, Wall);

        // Act
        var ev = CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Pass, CiMark.Fail)), null, 1000, Wall);

        // Assert
        await Assert.That(ev).IsEqualTo(CiEvent.ChecksFailed);
    }

    // ---- Polling and tabs ------------------------------------------------------------------------

    [Test]
    [Arguments(true, true, 30_000)]
    [Arguments(false, true, 180_000)]
    [Arguments(true, false, 90_000)]
    [Arguments(false, false, 540_000)]
    public async Task Polling_is_30_s_while_running_3_min_when_settled_and_slower_in_the_background(bool pending, bool foreground, int period)
    {
        // Act
        var timing = CiFollow.Timing(pending, foreground);

        // Assert
        await Assert.That(timing.PeriodMs).IsEqualTo(period);
        await Assert.That(timing.BackoffMs).IsEqualTo(RefreshTiming.Ci.BackoffMs);
    }

    [Test]
    [Arguments(true, false, 60_000)]
    [Arguments(false, false, 180_000)]
    [Arguments(true, true, 30_000)]
    [Arguments(false, true, 180_000)]
    public async Task Feeding_the_badge_polls_no_slower_than_the_badge_would_even_in_the_background(bool pending, bool foreground, int period)
    {
        // Act
        var timing = CiFollow.Timing(pending, foreground, feedsBadge: true);

        // Assert
        await Assert.That(timing.PeriodMs).IsEqualTo(period);
    }

    [Test]
    public async Task A_push_asks_for_a_fetch_sooner_than_the_minimum_interval_allows()
    {
        // Arrange: a fetch just ran.
        var s = new RefreshState();
        RefreshPolicy.Started(ref s, 10_000);
        RefreshPolicy.Completed(ref s, 11_000, RefreshOutcome.Ok, RefreshTiming.Ci);

        // Act
        RefreshPolicy.RequestAt(ref s, 12_000);
        bool before = RefreshPolicy.Due(s, 11_999, RefreshTiming.Ci, periodic: true);
        bool at = RefreshPolicy.Due(s, 12_000, RefreshTiming.Ci, periodic: true);
        long wait = RefreshPolicy.MsUntilDue(s, 11_500, RefreshTiming.Ci, periodic: true);

        // Assert
        await Assert.That(before).IsFalse();
        await Assert.That(at).IsTrue();
        await Assert.That(wait).IsEqualTo(500L);
    }

    [Test]
    [Arguments("git push", true)]
    [Arguments("git push -u origin fix/x", true)]
    [Arguments("gh pr merge 44 --squash", true)]
    [Arguments("az repos pr create --title x", true)]
    [Arguments("git pull", false)]
    [Arguments("ls", false)]
    public async Task Pushes_and_PR_commands_are_noticed(string command, bool push)
    {
        // Act
        bool noticed = WindowCi.IsPush(command);

        // Assert
        await Assert.That(noticed).IsEqualTo(push);
    }

    [Test]
    public async Task The_PR_tab_opens_while_open_and_the_base_tab_once_its_build_runs()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        int open = CiFollow.AutoTab(t);

        // Act
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Of(Build(CiMark.Running, CiMark.Running)), 1000, Wall);

        // Assert
        await Assert.That(open).IsEqualTo(0);
        await Assert.That(CiFollow.AutoTab(t)).IsEqualTo(1);
    }

    // ---- What the box says ----------------------------------------------------------------------

    [Test]
    public async Task The_collapsed_part_is_a_mark_and_a_number()
    {
        // Arrange
        var running = Track();
        CiFollow.Apply(running, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Pass, CiMark.Pass, CiMark.Pass, CiMark.Running, CiMark.Running)), null, 0, Wall);
        var failed = Track();
        CiFollow.Apply(failed, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Fail, CiMark.Fail, CiMark.Pass)), null, 0, Wall);
        var passed = Track(CiHost.AzureDevOps);
        CiFollow.Apply(passed, CiResult<CiPr>.Of(Pr(CiPrState.Open, CiMark.Pass)), null, 0, Wall);

        // Act
        var withAgent = CiFollow.Collapsed(running, alone: false);
        var alone = CiFollow.Collapsed(running, alone: true);
        var red = CiFollow.Collapsed(failed, alone: false);
        var ado = CiFollow.Collapsed(passed, alone: false);

        // Assert
        await Assert.That(withAgent).IsEqualTo(new CiCollapsed(CiMark.Running, "3/5", "", false));
        await Assert.That(alone).IsEqualTo(new CiCollapsed(CiMark.Running, "3/5", "#44", false));
        await Assert.That(red).IsEqualTo(new CiCollapsed(CiMark.Fail, "2 failed", "", true));
        await Assert.That(ado).IsEqualTo(new CiCollapsed(CiMark.Pass, "!44", "", false));
    }

    [Test]
    public async Task Following_main_says_main_its_progress_and_the_PR()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)),
            CiResult<CiBuild>.Of(Build(CiMark.Running, CiMark.Pass, CiMark.Pass, CiMark.Running, CiMark.Waiting) with { AlsoCovers = [42, 43] }), 1000, Wall);

        // Act
        var part = CiFollow.Collapsed(t, alone: false);

        // Assert
        await Assert.That(part).IsEqualTo(new CiCollapsed(CiMark.Running, "main 2/4", "#44 +2", false));
    }

    [Test]
    public async Task The_expanded_PR_tab_lists_failing_checks_first_then_running_then_passed()
    {
        // Arrange
        var t = Track();
        var pr = Pr(CiPrState.Open, CiMark.Pass, CiMark.Running, CiMark.Fail, CiMark.Waiting) with { Reviews = new CiRow("review required", CiMark.Waiting, Detail: "none yet") };
        CiFollow.Apply(t, CiResult<CiPr>.Of(pr), null, 0, Wall);

        // Act
        var model = CiBoxModel.Build(t, 0, agent: true, focused: true, Wall);

        // Assert
        var rows = model.Rows.Select(l => l.Text).ToList();
        await Assert.That(rows).IsEquivalentTo(["check 2", "check 1", "check 3", "check 0", "review required"], CollectionOrdering.Matching);
        await Assert.That(model.Lines.Any(l => l.Kind == CiLineKind.Agent)).IsTrue();
        await Assert.That(model.Lines.First(l => l.Kind == CiLineKind.Header && l.Text.StartsWith("CHECKS", StringComparison.Ordinal)).Text)
            .IsEqualTo("CHECKS · 1 FAILED, 1 RUNNING, 1 PASSED, 1 WAITING");
        await Assert.That(model.PrTab).IsEqualTo("PR #44");
        await Assert.That(model.PrMark).IsEqualTo(CiMark.Fail);
        await Assert.That(model.Lines[^1].Kind).IsEqualTo(CiLineKind.Hint);
    }

    [Test]
    public async Task The_expanded_base_tab_while_following_has_the_PR_line_and_the_build()
    {
        // Arrange
        var t = Track();
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Open)), null, 0, Wall);
        CiFollow.Apply(t, CiResult<CiPr>.Of(Pr(CiPrState.Merged)), CiResult<CiBuild>.Of(Build(CiMark.Running, CiMark.Running, CiMark.Pass)), 1000, Wall);

        // Act
        var model = CiBoxModel.Build(t, 1, agent: false, focused: false, Wall);

        // Assert
        await Assert.That(model.Lines[0].Text).IsEqualTo("main · from #44");
        await Assert.That(model.Rows.Select(l => l.Text)).IsEquivalentTo(["#44 merged", "job 0", "job 1"], CollectionOrdering.Matching);
        await Assert.That(model.Lines.Any(l => l.Kind == CiLineKind.Hint)).IsFalse();
        await Assert.That(model.BaseMark).IsEqualTo(CiMark.Running);
    }

    [Test]
    public async Task Durations_and_ages_read_as_short_text()
    {
        // Act
        var texts = new[]
        {
            CiOrder.Duration(TimeSpan.FromSeconds(38)), CiOrder.Duration(TimeSpan.FromSeconds(252)), CiOrder.Duration(TimeSpan.FromMinutes(62)),
            CiOrder.Ago(TimeSpan.FromSeconds(12)), CiOrder.Ago(TimeSpan.FromMinutes(4)),
        };

        // Assert
        await Assert.That(texts).IsEquivalentTo(["38s", "4m 12s", "1h 02m", "12 s ago", "4 min ago"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Every_made_up_state_builds_and_shows()
    {
        // Act
        var tracks = CiFakes.States.Select(s => CiFakes.Make(s, Wall)).ToList();

        // Assert
        await Assert.That(tracks.All(t => t is { Shows: true })).IsTrue();
        await Assert.That(CiFakes.Make("nonsense", Wall)).IsNull();
    }
}
