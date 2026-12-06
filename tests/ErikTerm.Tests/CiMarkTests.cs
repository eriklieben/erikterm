using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;

namespace ErikTerm.Tests;

/// <summary>
/// How each host's states become the box's marks and rows (Integrations/Ci/GitHubCi.cs, AzureDevOpsCi.cs), and the
/// collapsed part's text after a merge (CiFollow.Collapsed).
/// </summary>
public class CiMarkTests
{
    private static readonly DateTimeOffset Wall = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private static ToolResult NeverRun(IReadOnlyList<string> argv, string? cwd, int timeoutMs) =>
        throw new InvalidOperationException("no tool runs in these tests");

    // ---- GitHub ------------------------------------------------------------------------------------

    [Test]
    [Arguments("IN_PROGRESS", null, "Running")]
    [Arguments("queued", null, "Queued")]
    [Arguments("REQUESTED", null, "Queued")]
    [Arguments("PENDING", null, "Queued")]
    [Arguments("waiting", null, "Waiting")]
    [Arguments("SOMETHING_NEW", null, "Running")]
    [Arguments("COMPLETED", "SUCCESS", "Pass")]
    [Arguments("completed", "neutral", "Skipped")]
    [Arguments("COMPLETED", "SKIPPED", "Skipped")]
    [Arguments("COMPLETED", "FAILURE", "Fail")]
    [Arguments("COMPLETED", "TIMED_OUT", "Fail")]
    [Arguments("COMPLETED", "CANCELLED", "Fail")]
    [Arguments("COMPLETED", null, "Pass")]
    [Arguments(null, null, "Queued")]
    [Arguments("", "", "Queued")]
    [Arguments("COMPLETED", "SOMETHING_NEW", "Pass")]
    public async Task A_GitHub_check_is_running_queued_or_waiting_by_its_status_else_marked_by_its_conclusion(
        string? status, string? conclusion, string expected)
    {
        // Act
        var mark = GitHubCi.Mark(status, conclusion);

        // Assert
        await Assert.That(mark).IsEqualTo(Enum.Parse<CiMark>(expected));
    }

    [Test]
    public async Task The_review_row_says_what_was_decided_and_counts_approvals_without_a_decision()
    {
        // Arrange
        List<GhReview> two = [new() { State = "APPROVED" }, new() { State = "approved" }, new() { State = "COMMENTED" }];

        // Act
        var changes = GitHubCi.Reviews("CHANGES_REQUESTED", two);
        var required = GitHubCi.Reviews("REVIEW_REQUIRED", null);
        var undecided = GitHubCi.Reviews(null, two);
        var none = GitHubCi.Reviews(null, null);

        // Assert
        await Assert.That(changes).IsEqualTo(new CiRow("changes requested", CiMark.Fail));
        await Assert.That(required).IsEqualTo(new CiRow("review required", CiMark.Waiting, Detail: "none yet"));
        await Assert.That(undecided).IsEqualTo(new CiRow("approved", CiMark.Pass, Detail: "2 approved"));
        await Assert.That(none).IsNull();
    }

    // ---- Azure DevOps ------------------------------------------------------------------------------

    [Test]
    [Arguments("inProgress", null, "Running")]
    [Arguments("cancelling", null, "Running")]
    [Arguments("notStarted", null, "Queued")]
    [Arguments("postponed", null, "Queued")]
    [Arguments("completed", "succeeded", "Pass")]
    [Arguments("completed", "partiallySucceeded", "Fail")]
    [Arguments("completed", "failed", "Fail")]
    [Arguments("completed", "canceled", "Fail")]
    [Arguments("none", null, "Queued")]
    [Arguments(null, null, "Queued")]
    [Arguments("completed", null, "Pass")]
    public async Task An_Azure_DevOps_run_is_marked_by_its_status_then_its_result(string? status, string? result, string expected)
    {
        // Act
        var mark = AzureDevOpsCi.BuildMark(status, result);

        // Assert
        await Assert.That(mark).IsEqualTo(Enum.Parse<CiMark>(expected));
    }

    [Test]
    [Arguments("approved", "Pass")]
    [Arguments("rejected", "Fail")]
    [Arguments("broken", "Fail")]
    [Arguments("running", "Running")]
    [Arguments("notApplicable", "Skipped")]
    [Arguments("queued", "Waiting")]
    [Arguments(null, "Waiting")]
    public async Task A_policy_waits_unless_it_was_decided_runs_or_does_not_apply(string? status, string expected)
    {
        // Act
        var mark = AzureDevOpsCi.PolicyMark(status);

        // Assert
        await Assert.That(mark).IsEqualTo(Enum.Parse<CiMark>(expected));
    }

    [Test]
    [Arguments("inProgress", null, "Running")]
    [Arguments("pending", null, "Queued")]
    [Arguments("completed", "succeeded", "Pass")]
    [Arguments("completed", "succeededWithIssues", "Pass")]
    [Arguments("completed", "skipped", "Skipped")]
    [Arguments("completed", "failed", "Fail")]
    [Arguments("completed", "canceled", "Fail")]
    [Arguments("completed", "abandoned", "Fail")]
    [Arguments("completed", null, "Queued")]
    public async Task A_stage_is_marked_by_its_state_then_its_result(string? state, string? result, string expected)
    {
        // Act
        var mark = AzureDevOpsCi.RecordMark(state, result);

        // Assert
        await Assert.That(mark).IsEqualTo(Enum.Parse<CiMark>(expected));
    }

    [Test]
    public async Task Required_reviewers_and_unknown_policies_keep_their_names_and_optional_ones_say_so()
    {
        // Arrange
        static AdoPolicy Of(string type, bool blocking) => new()
        {
            Status = "approved",
            Configuration = new AdoPolicyConfiguration { IsBlocking = blocking, Type = new AdoPolicyType { DisplayName = type } },
        };
        var pr = new AdoPr();

        // Act
        var reviewers = AzureDevOpsCi.Policy(Of("Required reviewers", blocking: true), pr);
        var other = AzureDevOpsCi.Policy(Of("Status check", blocking: false), pr);

        // Assert
        await Assert.That(reviewers).IsEqualTo(new CiRow("Required reviewers", CiMark.Pass));
        await Assert.That(other).IsEqualTo(new CiRow("Status check", CiMark.Pass, Detail: "optional"));
    }

    [Test]
    public async Task Without_a_merge_commit_the_latest_commits_runs_are_picked()
    {
        // Arrange
        List<AdoBuild> builds =
        [
            new() { Id = 1, SourceVersion = "aaaaaaa" },
            new() { Id = 3, SourceVersion = "bbbbbbb" },
            new() { Id = 2, SourceVersion = "bbbbbbb" },
        ];

        // Act
        var latest = AzureDevOpsCi.PickRuns(builds, null, (_, _) => false);
        var nothing = AzureDevOpsCi.PickRuns([], null, (_, _) => false);

        // Assert
        await Assert.That(latest.Select(b => b.Id)).IsEquivalentTo([3L, 2L], CollectionOrdering.Matching);
        await Assert.That(nothing.Count).IsEqualTo(0);
    }

    // ---- Providers ---------------------------------------------------------------------------------

    [Test]
    public async Task Each_provider_names_its_tool_its_sign_in_and_its_PR_prefix()
    {
        // Arrange
        ICiProvider gh = new GitHubCi(NeverRun), az = new AzureDevOpsCi(NeverRun);

        // Act
        var names = new[] { gh, az }.Select(p => (p.Host, p.Tool, p.LoginHint, p.PrPrefix)).ToList();

        // Assert
        await Assert.That(names).IsEquivalentTo(
            [(CiHost.GitHub, "gh", "gh auth login", "#"), (CiHost.AzureDevOps, "az", "az login", "!")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_made_up_provider_finds_nothing_and_has_no_log_command()
    {
        // Arrange
        var az = new CiNameOnly(CiHost.AzureDevOps);
        var q = new CiQuery("/repo", "main", new CiRemote(CiHost.AzureDevOps, null, "contoso", "web", "shop"), 0);

        // Act
        var pr = az.PullRequest(in q);
        var build = az.BaseBuild(in q, "main", null, detailed: false);
        var log = az.LogCommand(new CiRow("build", CiMark.Fail));

        // Assert
        await Assert.That((az.Tool, az.LoginHint, az.PrPrefix)).IsEqualTo(("az", "az login", "!"));
        await Assert.That(pr.Outcome).IsEqualTo(CiOutcome.NotFound);
        await Assert.That(build.Outcome).IsEqualTo(CiOutcome.NotFound);
        await Assert.That(log).IsNull();
    }

    // ---- The collapsed part after a merge -----------------------------------------------------------

    [Test]
    [Arguments("merged", "Pass", "{0} merged", "→ main", false)]
    [Arguments("main-passed", "Pass", "main", "{0}", false)]
    [Arguments("main-failed", "Fail", "main failed", "{0}", true)]
    public async Task After_the_merge_the_collapsed_part_names_the_base_branch_and_the_PR(
        string state, string mark, string text, string dim, bool red)
    {
        // Arrange
        var t = CiFakes.Make(state, Wall)!;
        string number = "#" + t.Pr!.Number;

        // Act
        var part = CiFollow.Collapsed(t, alone: false);

        // Assert
        await Assert.That(part).IsEqualTo(new CiCollapsed(Enum.Parse<CiMark>(mark), string.Format(text, number), string.Format(dim, number), red));
    }

    [Test]
    public async Task A_finished_track_has_no_collapsed_part_and_nothing_pending()
    {
        // Arrange
        var t = CiFakes.Make("main-passed", Wall)!;
        CiFollow.Stop(t, 0);

        // Act
        var part = CiFollow.Collapsed(t, alone: true);
        bool pending = CiFollow.Pending(t);

        // Assert
        await Assert.That(t.Phase).IsEqualTo(CiPhase.Done);
        await Assert.That(part).IsNull();
        await Assert.That(pending).IsFalse();
    }

    [Test]
    public async Task An_open_PR_asks_for_the_latest_base_build_with_jobs_only_while_the_main_tab_shows()
    {
        // Arrange
        var t = CiFakes.Make("passed", Wall)!;
        var merged = CiFakes.Make("merged", Wall)!;

        // Act
        var closedTab = CiFollow.Plan(t, mainTabOpen: false);
        var mainTab = CiFollow.Plan(t, mainTabOpen: true);
        bool mergedPending = CiFollow.Pending(merged);

        // Assert
        await Assert.That(closedTab).IsEqualTo((t.Pr!.Number, true, (string?)null, false));
        await Assert.That(mainTab.Detailed).IsTrue();
        await Assert.That(mergedPending).IsTrue();
        await Assert.That(t.Key).IsEqualTo(CiFollow.Key(t.Root, t.Branch));
    }
}
