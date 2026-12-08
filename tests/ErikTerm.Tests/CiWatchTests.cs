using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// Watch PR Until Merged (Integrations/Ci/CiWatch.cs): when a fix round goes to the agent, when it merges, when it
/// waits and when it stops; and the hosts' side: mergeability and the merge command, for GitHub and Azure DevOps.
/// </summary>
public class CiWatchTests
{
    private const long T0 = 10_000_000;
    private const string Head = "abc1234def";
    private static readonly CiWatchAgent Idle = new(true, true);
    private static readonly CiWatchAgent Busy = new(true, false);
    private static readonly CiWatchAgent NoAgent = new(false, false);

    private static CiTrack Track(CiPr pr, CiHost host = CiHost.GitHub) => new()
    {
        Root = "/repo", Branch = "fix/x",
        Remote = host == CiHost.GitHub ? CiRemote.GitHub("you/erikterm") : new CiRemote(CiHost.AzureDevOps, null, "contoso", "web", "shop"),
        Provider = host == CiHost.GitHub ? new GitHubCi(NoRun) : new AzureDevOpsCi(NoRun),
        Pr = pr, Phase = CiPhase.Open,
    };

    private static ToolResult NoRun(IReadOnlyList<string> argv, string? cwd, int timeoutMs) => new(1, "", "not run", false, null);

    private static CiPr Pr(CiMergeable mergeable = CiMergeable.Clean, string? head = Head, params CiMark[] checks) => new()
    {
        Number = 44, Title = "Fix", Head = "fix/x", Base = "main", State = CiPrState.Open, HeadCommit = head, Mergeable = mergeable,
        Checks = [.. checks.Select((m, i) => new CiRow("check " + i, m))],
    };

    private static CiWatch Watch(int rounds = 3) => new() { PaneId = 1, AgentName = "Claude Code", How = CiMergeHow.Squash, MaxRounds = rounds };

    // ---- The rules ----------------------------------------------------------------------------

    [Test]
    public async Task Checks_that_pass_on_a_PR_the_host_would_merge_merge_it()
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Clean, Head, CiMark.Pass, CiMark.Pass));

        // Act
        var step = CiWatchRules.Next(t, Watch(), Idle, T0);

        // Assert
        await Assert.That(step.Action).IsEqualTo(CiWatchAction.Merge);
    }

    [Test]
    public async Task Running_checks_are_waited_for()
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Blocked, Head, CiMark.Pass, CiMark.Running));

        // Act
        var step = CiWatchRules.Next(t, Watch(), Idle, T0);

        // Assert
        await Assert.That(step).IsEqualTo(new CiWatchStep(CiWatchAction.None, "waits for checks"));
    }

    [Test]
    public async Task Failed_checks_go_to_an_idle_agent_and_wait_while_it_works()
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Clean, Head, CiMark.Fail, CiMark.Pass));

        // Act
        var idle = CiWatchRules.Next(t, Watch(), Idle, T0);
        var busy = CiWatchRules.Next(t, Watch(), Busy, T0);

        // Assert
        await Assert.That(idle.Action).IsEqualTo(CiWatchAction.SendFailures);
        await Assert.That(busy).IsEqualTo(new CiWatchStep(CiWatchAction.None, "1 check failed · waits for Claude Code to finish its turn"));
    }

    [Test]
    [Arguments(3, 3, true, "1 check failed after 3 fix rounds")]
    [Arguments(0, 0, true, "1 check failed (fixing by the agent is off: pr_watch_fix_rounds = 0)")]
    [Arguments(3, 0, false, "1 check failed, and no coding agent runs in the pane to fix it")]
    public async Task Failed_checks_stop_the_watch_when_no_round_is_left_or_no_agent_can_fix_them(int max, int sent, bool agent, string why)
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Clean, Head, CiMark.Fail));
        var w = Watch(max);
        w.Rounds = sent;

        // Act
        var step = CiWatchRules.Next(t, w, agent ? Idle : NoAgent, T0);

        // Assert
        await Assert.That(step).IsEqualTo(new CiWatchStep(CiWatchAction.Stop, why));
    }

    [Test]
    [Arguments("Conflicts", "SendUpdate")]
    [Arguments("Behind", "SendUpdate")]
    [Arguments("Blocked", "None")]
    [Arguments("Unknown", "None")]
    public async Task Passed_checks_on_a_PR_that_cant_merge_yet_ask_the_agent_to_update_it_or_wait(string mergeable, string expected)
    {
        // Arrange
        var t = Track(Pr(Enum.Parse<CiMergeable>(mergeable), Head, CiMark.Pass));

        // Act
        var step = CiWatchRules.Next(t, Watch(), Idle, T0);

        // Assert
        await Assert.That(step.Action).IsEqualTo(Enum.Parse<CiWatchAction>(expected));
    }

    [Test]
    public async Task A_blocked_PR_says_what_it_waits_for()
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Blocked, Head, CiMark.Pass) with { BlockedBy = "review required" });

        // Act
        var step = CiWatchRules.Next(t, Watch(), Idle, T0);

        // Assert
        await Assert.That(step.Text).IsEqualTo("waits: review required");
    }

    [Test]
    public async Task After_a_round_the_watch_waits_for_the_push_then_for_the_new_checks_then_merges()
    {
        // Arrange
        var w = Watch();
        var failing = Pr(CiMergeable.Clean, Head, CiMark.Fail);
        var t = Track(failing);
        CiWatchRules.Sent(w, failing, T0);

        // Act
        var beforePush = CiWatchRules.Next(t, w, Busy, T0 + 60_000);
        t.Pr = Pr(CiMergeable.Clean, "fed9876abc"); // pushed: no checks on the new head yet
        var pushed = CiWatchRules.Next(t, w, Idle, T0 + 120_000);
        t.Pr = Pr(CiMergeable.Blocked, "fed9876abc", CiMark.Running);
        var running = CiWatchRules.Next(t, w, Idle, T0 + 150_000);
        t.Pr = Pr(CiMergeable.Clean, "fed9876abc", CiMark.Pass);
        var passed = CiWatchRules.Next(t, w, Idle, T0 + 400_000);

        // Assert
        await Assert.That(beforePush).IsEqualTo(new CiWatchStep(CiWatchAction.None, "Claude Code is fixing · round 1 of 3"));
        await Assert.That(pushed).IsEqualTo(new CiWatchStep(CiWatchAction.None, "waits for checks to start"));
        await Assert.That(running.Text).IsEqualTo("waits for checks");
        await Assert.That(passed.Action).IsEqualTo(CiWatchAction.Merge);
    }

    [Test]
    public async Task The_old_failed_run_still_listed_after_a_push_doesnt_start_another_round()
    {
        // Arrange: Azure DevOps lists a PR's last run until the push's run is queued.
        var w = Watch();
        var t = Track(Pr(CiMergeable.Unknown, Head, CiMark.Fail), CiHost.AzureDevOps);
        CiWatchRules.Sent(w, t.Pr!, T0);
        t.Pr = Pr(CiMergeable.Unknown, "fed9876abc", CiMark.Fail);

        // Act
        var step = CiWatchRules.Next(t, w, Idle, T0 + 30_000);

        // Assert
        await Assert.That(step.Action).IsEqualTo(CiWatchAction.None);
        await Assert.That(w.Rounds).IsEqualTo(1);
    }

    [Test]
    public async Task An_agent_that_finishes_its_turn_without_pushing_stops_the_watch_after_a_grace_period()
    {
        // Arrange
        var w = Watch();
        var t = Track(Pr(CiMergeable.Clean, Head, CiMark.Fail));
        CiWatchRules.Sent(w, t.Pr!, T0);
        CiWatchRules.Next(t, w, Busy, T0 + 10_000);
        CiWatchRules.Next(t, w, Idle, T0 + 20_000);

        // Act
        var soon = CiWatchRules.Next(t, w, Idle, T0 + 20_000 + CiWatchRules.NoPushGraceMs - 1);
        var later = CiWatchRules.Next(t, w, Idle, T0 + 20_000 + CiWatchRules.NoPushGraceMs);

        // Assert
        await Assert.That(soon.Action).IsEqualTo(CiWatchAction.None);
        await Assert.That(later).IsEqualTo(new CiWatchStep(CiWatchAction.Stop, "Claude Code finished its turn without pushing a fix"));
    }

    [Test]
    public async Task No_push_within_twenty_minutes_stops_the_watch()
    {
        // Arrange
        var w = Watch();
        var t = Track(Pr(CiMergeable.Clean, Head, CiMark.Fail));
        CiWatchRules.Sent(w, t.Pr!, T0);

        // Act
        var step = CiWatchRules.Next(t, w, Busy, T0 + CiFailures.AwaitPushMs);

        // Assert
        await Assert.That(step).IsEqualTo(new CiWatchStep(CiWatchAction.Stop, "no push from Claude Code within 20 minutes"));
    }

    [Test]
    public async Task A_watch_on_a_PR_without_checks_gives_them_time_to_start_before_it_merges()
    {
        // Arrange
        var w = Watch();
        var t = Track(Pr(CiMergeable.Clean));
        CiWatchRules.Started(w, t.Pr!, T0);

        // Act
        var first = CiWatchRules.Next(t, w, Idle, T0);
        var later = CiWatchRules.Next(t, w, Idle, T0 + CiWatchRules.ChecksStartMs);

        // Assert
        await Assert.That(first.Text).IsEqualTo("waits for checks to start");
        await Assert.That(later.Action).IsEqualTo(CiWatchAction.Merge);
    }

    [Test]
    [Arguments("Merged", "Merged")]
    [Arguments("Closed", "Stop")]
    public async Task A_PR_merged_or_closed_ends_the_watch(string state, string expected)
    {
        // Arrange
        var t = Track(Pr() with { State = Enum.Parse<CiPrState>(state) });

        // Act
        var step = CiWatchRules.Next(t, Watch(), Idle, T0);

        // Assert
        await Assert.That(step.Action).IsEqualTo(Enum.Parse<CiWatchAction>(expected));
    }

    [Test]
    public async Task The_collapsed_box_says_the_PR_is_watched_and_how_many_rounds_went()
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Clean, Head, CiMark.Fail));
        t.Watch = Watch();
        t.Watch.Rounds = 1;

        // Act
        var box = CiFollow.Collapsed(t, alone: false);

        // Assert
        await Assert.That(box).IsEqualTo(new CiCollapsed(CiMark.Fail, "1 failed", "watch 1/3", true));
    }

    [Test]
    public async Task The_update_request_names_the_conflicts_and_the_base_branch()
    {
        // Arrange
        var t = Track(Pr(CiMergeable.Conflicts, Head, CiMark.Pass));

        // Act
        string message = CiWatchRules.UpdateMessage(t);

        // Assert
        await Assert.That(message).StartsWith("PR #44 (fix/x) has merge conflicts with main. Fetch main, bring the branch up to date with it");
    }

    // ---- GitHub -------------------------------------------------------------------------------

    [Test]
    [Arguments("MERGEABLE", "CLEAN", false, "Clean")]
    [Arguments("MERGEABLE", "UNSTABLE", false, "Clean")]
    [Arguments("MERGEABLE", "HAS_HOOKS", false, "Clean")]
    [Arguments("MERGEABLE", "BLOCKED", false, "Blocked")]
    [Arguments("MERGEABLE", "BEHIND", false, "Behind")]
    [Arguments("CONFLICTING", "DIRTY", false, "Conflicts")]
    [Arguments("MERGEABLE", "CLEAN", true, "Blocked")]
    [Arguments("UNKNOWN", "UNKNOWN", false, "Unknown")]
    [Arguments(null, null, false, "Unknown")]
    public async Task GitHubs_merge_state_says_whether_the_PR_can_merge(string? mergeable, string? state, bool draft, string expected)
    {
        // Act
        var m = GitHubCi.Mergeable(mergeable, state, draft);

        // Assert
        await Assert.That(m).IsEqualTo(Enum.Parse<CiMergeable>(expected));
    }

    [Test]
    [Arguments("Squash", "--squash")]
    [Arguments("Merge", "--merge")]
    [Arguments("Rebase", "--rebase")]
    public async Task GitHub_merges_with_gh_only_the_commit_whose_checks_passed(string how, string flag)
    {
        // Arrange
        var t = Track(Pr());
        var q = new CiQuery(t.Root, t.Branch, t.Remote, 44);

        // Act
        var argv = t.Provider.MergeArgv(in q, 44, Enum.Parse<CiMergeHow>(how), Head);

        // Assert
        await Assert.That(argv).IsEquivalentTo(["gh", "pr", "merge", "44", flag, "--match-head-commit", Head], CollectionOrdering.Matching);
        await Assert.That(CiWatchRules.CommandText(argv)).IsEqualTo($"gh pr merge 44 {flag} --match-head-commit <the commit that passed>");
    }

    [Test]
    [Arguments("""{"squashMergeAllowed":true,"mergeCommitAllowed":true,"rebaseMergeAllowed":true}""", "Squash")]
    [Arguments("""{"squashMergeAllowed":false,"mergeCommitAllowed":true,"rebaseMergeAllowed":true}""", "Merge")]
    [Arguments("""{"squashMergeAllowed":false,"mergeCommitAllowed":false,"rebaseMergeAllowed":true}""", "Rebase")]
    [Arguments("""{"squashMergeAllowed":false}""", null)]
    [Arguments("not json", null)]
    public async Task Auto_picks_squash_then_a_merge_commit_then_rebase_from_what_the_repository_allows(string json, string? expected)
    {
        // Act
        var how = GitHubCi.AllowedMerge(json);

        // Assert
        await Assert.That(how?.ToString()).IsEqualTo(expected);
    }

    [Test]
    public async Task A_GitHub_PR_blocked_by_its_review_says_so()
    {
        // Act
        string? draft = GitHubCi.BlockedBy("DRAFT", null, true);
        string? review = GitHubCi.BlockedBy("BLOCKED", "REVIEW_REQUIRED", false);
        string? rule = GitHubCi.BlockedBy("BLOCKED", "APPROVED", false);
        string? clean = GitHubCi.BlockedBy("CLEAN", "APPROVED", false);

        // Assert
        await Assert.That(draft).IsEqualTo("draft");
        await Assert.That(review).IsEqualTo("review required");
        await Assert.That(rule).IsEqualTo("branch protection");
        await Assert.That(clean).IsNull();
    }

    // ---- Azure DevOps -------------------------------------------------------------------------

    private static AdoPolicy Policy(string status, string type = "Minimum number of reviewers", bool blocking = true) => new()
    {
        Status = status,
        Configuration = new AdoPolicyConfiguration { IsBlocking = blocking, IsEnabled = true, Type = new AdoPolicyType { DisplayName = type } },
    };

    [Test]
    public async Task An_Azure_DevOps_PR_merges_when_the_trial_merge_worked_and_every_blocking_policy_is_approved()
    {
        // Arrange
        var pr = new AdoPr { PullRequestId = 128, Status = "active", MergeStatus = "succeeded" };

        // Act
        var m = AzureDevOpsCi.Mergeable(pr, [Policy("approved"), Policy("queued", "Comment requirements", blocking: false)], out string? by);

        // Assert
        await Assert.That(m).IsEqualTo(CiMergeable.Clean);
        await Assert.That(by).IsNull();
    }

    [Test]
    [Arguments("conflicts", false, 0, "approved", "Conflicts", null)]
    [Arguments("succeeded", true, 0, "approved", "Blocked", "draft")]
    [Arguments("succeeded", false, -10, "approved", "Blocked", "rejected by Ann")]
    [Arguments("succeeded", false, -5, "approved", "Blocked", "waiting for the author: Ann")]
    [Arguments("succeeded", false, 10, "queued", "Blocked", "Required reviewers")]
    [Arguments("queued", false, 10, "approved", "Unknown", null)]
    [Arguments("rejectedByPolicy", false, 10, "approved", "Blocked", "the trial merge failed")]
    public async Task An_Azure_DevOps_PR_cant_merge_with_conflicts_as_a_draft_rejected_or_with_a_policy_open(
        string status, bool draft, int vote, string policy, string expected, string? blockedBy)
    {
        // Arrange
        var pr = new AdoPr { PullRequestId = 128, Status = "active", MergeStatus = status, IsDraft = draft, Reviewers = [new AdoReviewer { DisplayName = "Ann", Vote = vote }] };

        // Act
        var m = AzureDevOpsCi.Mergeable(pr, [Policy(policy)], out string? by);

        // Assert
        await Assert.That(m).IsEqualTo(Enum.Parse<CiMergeable>(expected));
        await Assert.That(by).IsEqualTo(blockedBy);
    }

    [Test]
    [Arguments("Default", "")]
    [Arguments("Squash", "--squash true ")]
    [Arguments("Merge", "--squash false ")]
    public async Task Azure_DevOps_completes_the_PR_with_az(string how, string squash)
    {
        // Arrange
        var t = Track(Pr(), CiHost.AzureDevOps);
        var q = new CiQuery(t.Root, t.Branch, t.Remote, 128);

        // Act
        string command = string.Join(' ', t.Provider.MergeArgv(in q, 128, Enum.Parse<CiMergeHow>(how), Head));

        // Assert
        await Assert.That(command).IsEqualTo($"az repos pr update --id 128 --status completed {squash}--org {t.Remote.OrgUrl} --detect false --only-show-errors --output json");
    }

    [Test]
    public async Task Azure_DevOps_cant_rebase()
    {
        // Arrange
        var t = Track(Pr(), CiHost.AzureDevOps);
        var q = new CiQuery(t.Root, t.Branch, t.Remote, 128);

        // Act
        var how = t.Provider.MergeHow(in q, PrMergeMethod.Rebase, out string? error);

        // Assert
        await Assert.That(how).IsNull();
        await Assert.That(error).Contains("is for GitHub");
    }

    // ---- Merge errors and settings -------------------------------------------------------------

    [Test]
    public async Task A_failed_merge_says_why_in_its_first_line_that_isnt_a_warning()
    {
        // Arrange
        var r = new ToolResult(1, "", "WARNING: slow\nX Pull request #44 is not mergeable: the base branch policy prohibits the merge.\nmore", false, null);

        // Act
        string? error = CiText.MergeError(in r);

        // Assert
        await Assert.That(error).IsEqualTo("X Pull request #44 is not mergeable: the base branch policy prohibits the merge.");
    }

    [Test]
    public async Task The_fix_rounds_and_the_merge_method_are_settings()
    {
        // Act
        var defaults = SettingsLoader.Parse("").Settings;
        var set = SettingsLoader.Parse("pr_watch_fix_rounds = 5\npr_merge_method = \"rebase\"\n").Settings;

        // Assert
        await Assert.That((defaults.PrWatchFixRounds, defaults.PrMergeMethod)).IsEqualTo((3, PrMergeMethod.Auto));
        await Assert.That((set.PrWatchFixRounds, set.PrMergeMethod)).IsEqualTo((5, PrMergeMethod.Rebase));
    }
}
