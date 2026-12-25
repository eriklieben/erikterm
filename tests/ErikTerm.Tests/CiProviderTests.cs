using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;

namespace ErikTerm.Tests;

/// <summary>Recorded answers by the start of the command line ("gh pr view", "az pipelines runs list --branch=refs/heads/main").</summary>
internal sealed class RecordedTools
{
    private readonly List<(string Prefix, ToolResult Result)> _answers = [];
    public readonly List<string> Calls = [];

    public RecordedTools Answer(string prefix, string stdout, int exit = 0, string stderr = "")
    {
        _answers.Add((prefix, new ToolResult(exit, stdout, stderr, false, null)));
        return this;
    }

    public ToolResult Run(IReadOnlyList<string> argv, string? cwd, int timeoutMs)
    {
        string line = string.Join(' ', argv);
        Calls.Add(line);
        foreach (var (prefix, result) in _answers)
            if (line.StartsWith(prefix, StringComparison.Ordinal)) return result;
        return new ToolResult(1, "", "no recorded answer for: " + line, false, null);
    }
}

/// <summary>The CI part's providers (Integrations/Ci/GitHubCi.cs, AzureDevOpsCi.cs) on recorded gh and az output.</summary>
public class CiProviderTests
{
    private static readonly CiRemote Gh = CiRemote.GitHub("you/erikterm");
    private static readonly CiRemote Ado = new(CiHost.AzureDevOps, null, "contoso", "web", "shop");

    [Test]
    public async Task A_GitHub_PR_reads_its_branches_checks_and_review()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh pr view", CiRecordedJson.GhPrOpen);
        var gh = new GitHubCi(tools.Run);

        // Act
        var r = gh.PullRequest(new CiQuery("/repo", "fix/sonar-reliability", Gh, 44));

        // Assert
        var pr = r.Value!;
        await Assert.That(r.Outcome).IsEqualTo(CiOutcome.Ok);
        await Assert.That(tools.Calls[0]).IsEqualTo("gh pr view 44 --json " + GitHubCi.PrFields);
        await Assert.That(pr.Number).IsEqualTo(44);
        await Assert.That(pr.State).IsEqualTo(CiPrState.Open);
        await Assert.That(pr.Head).IsEqualTo("fix/sonar-reliability");
        await Assert.That(pr.Base).IsEqualTo("main");
        await Assert.That(pr.MergeCommit).IsNull();
        await Assert.That(pr.Checks.Select(c => c.Mark)).IsEquivalentTo([CiMark.Fail, CiMark.Running, CiMark.Fail, CiMark.Pass], CollectionOrdering.Matching);
        await Assert.That(pr.Checks[2].Name).IsEqualTo("SonarCloud Code Analysis");
        await Assert.That(pr.Checks[0].RunId).IsEqualTo(12345L);
        await Assert.That(pr.Checks[0].Duration(DateTimeOffset.MaxValue)).IsEqualTo(TimeSpan.FromSeconds(252));
        await Assert.That(pr.Checks[1].Finished).IsNull(); // GitHub's zero time while it runs
        await Assert.That(pr.Reviews!.Detail).IsEqualTo("none yet");
        await Assert.That(pr.Reviews.Mark).IsEqualTo(CiMark.Waiting);
    }

    [Test]
    public async Task A_merged_GitHub_PR_gives_its_merge_commit_and_the_runs_for_it_with_their_jobs()
    {
        // Arrange
        var tools = new RecordedTools()
            .Answer("gh pr view", CiRecordedJson.GhPrMerged)
            .Answer("gh run list --commit", CiRecordedJson.GhRunsForMerge)
            .Answer("gh run view 990 --json jobs", CiRecordedJson.GhJobs);
        var gh = new GitHubCi(tools.Run);
        var q = new CiQuery("/repo", "fix/sonar-reliability", Gh, 44);

        // Act
        var pr = gh.PullRequest(in q).Value!;
        var build = gh.BaseBuild(in q, pr.Base, pr.MergeCommit, detailed: true).Value!;

        // Assert
        await Assert.That(pr.State).IsEqualTo(CiPrState.Merged);
        await Assert.That(pr.MergeCommit).IsEqualTo("790bbba1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7");
        await Assert.That(pr.Reviews!.Name).IsEqualTo("approved");
        await Assert.That(build.Mark).IsEqualTo(CiMark.Running);
        await Assert.That(build.Rows.Select(r => r.Name)).IsEquivalentTo(["test (linux)", "test (windows)", "release"], CollectionOrdering.Matching);
        await Assert.That(build.Rows.Select(r => r.Mark)).IsEquivalentTo([CiMark.Pass, CiMark.Running, CiMark.Waiting], CollectionOrdering.Matching);
        await Assert.That(build.Rows[2].Started).IsNull();
        await Assert.That(build.Rows.All(r => r.RunId == 990)).IsTrue();
        await Assert.That(build.RunId).IsEqualTo(990L);
    }

    [Test]
    public async Task The_latest_GitHub_base_build_is_the_newest_commits_runs_without_jobs_unless_asked()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh run list --branch=main --event push", CiRecordedJson.GhRunsLatestMain);
        var gh = new GitHubCi(tools.Run);

        // Act
        var build = gh.BaseBuild(new CiQuery("/repo", "x", Gh, 44), "main", null, detailed: false).Value!;

        // Assert: CI and CodeQL of aaaa1111, not the older run; failed, opening the failed run.
        await Assert.That(build.Rows.Select(r => r.Name)).IsEquivalentTo(["CI", "CodeQL"], CollectionOrdering.Matching);
        await Assert.That(build.Mark).IsEqualTo(CiMark.Fail);
        await Assert.That(build.RunId).IsEqualTo(982L);
        await Assert.That(tools.Calls.Count).IsEqualTo(1);
    }

    [Test]
    public async Task No_runs_for_the_merge_commit_yet_is_not_found()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh run list --commit", "[]");
        var gh = new GitHubCi(tools.Run);

        // Act
        var r = gh.BaseBuild(new CiQuery("/repo", "x", Gh, 44), "main", "790bbba1c2d3e4f5", detailed: true);

        // Assert
        await Assert.That(r.Outcome).IsEqualTo(CiOutcome.NotFound);
    }

    [Test]
    [Arguments("no pull requests found for branch \"x\"", "NotFound")]
    [Arguments("To get started with GitHub CLI, please run:  gh auth login", "SignedOut")]
    [Arguments("error connecting to api.github.com: dial tcp: lookup api.github.com: no such host", "Offline")]
    [Arguments("GraphQL: API rate limit exceeded", "RateLimited")]
    [Arguments("something else", "Failed")]
    public async Task Gh_errors_are_told_apart(string stderr, string expected)
    {
        // Arrange
        var gh = new GitHubCi(new RecordedTools().Answer("gh pr view", "", 1, stderr).Run);

        // Act
        var r = gh.PullRequest(new CiQuery("/repo", "x", Gh));

        // Assert
        await Assert.That(r.Outcome).IsEqualTo(Enum.Parse<CiOutcome>(expected));
    }

    [Test]
    public async Task Gh_logs_open_the_failed_steps_of_a_failed_run_and_the_run_otherwise()
    {
        // Arrange
        var gh = new GitHubCi(new RecordedTools().Run);

        // Act
        var failed = gh.LogCommand(new CiRow("test", CiMark.Fail, RunId: 12));
        var running = gh.LogCommand(new CiRow("test", CiMark.Running, RunId: 12));
        var none = gh.LogCommand(new CiRow("SonarCloud", CiMark.Fail));

        // Assert
        await Assert.That(failed).IsEquivalentTo(["gh", "run", "view", "12", "--log-failed"], CollectionOrdering.Matching);
        await Assert.That(running).IsEquivalentTo(["gh", "run", "view", "12"], CollectionOrdering.Matching);
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task An_Azure_DevOps_PR_reads_its_pipelines_and_policies_passing_org_project_and_repo_explicitly()
    {
        // Arrange
        var tools = new RecordedTools()
            .Answer("az repos pr list", CiRecordedJson.AzPrList)
            .Answer("az pipelines runs list --branch=refs/pull/128/merge", CiRecordedJson.AzPrRuns)
            .Answer("az repos pr policy list --id 128", CiRecordedJson.AzPolicies);
        var az = new AzureDevOpsCi(tools.Run);

        // Act
        var pr = az.PullRequest(new CiQuery("/repo", "feature/invoice-export", Ado)).Value!;

        // Assert
        await Assert.That(tools.Calls[0]).IsEqualTo("az repos pr list --source-branch=feature/invoice-export --status active --top 1 --project=web --repository=shop "
            + "--org https://dev.azure.com/contoso --detect false --only-show-errors --output json");
        await Assert.That(pr.Number).IsEqualTo(128);
        await Assert.That(pr.State).IsEqualTo(CiPrState.Open);
        await Assert.That(pr.Head).IsEqualTo("feature/invoice-export");
        await Assert.That(pr.Url).IsEqualTo("https://dev.azure.com/contoso/web/_git/shop/pullrequest/128");
        // The newest run of each pipeline: PR validation's 20931 (not the older failed one), and CI.
        await Assert.That(pr.Checks.Select(c => c.Name)).IsEquivalentTo(["CI #20261206.3", "PR validation #20261206.4"], CollectionOrdering.Matching);
        await Assert.That(pr.Checks.Select(c => c.Mark)).IsEquivalentTo([CiMark.Pass, CiMark.Running], CollectionOrdering.Matching);
        await Assert.That(pr.Checks[1].Url).IsEqualTo("https://dev.azure.com/contoso/web/_build/results?buildId=20931");
        // The disabled "Status" policy is left out; the rest named as the box shows them.
        await Assert.That(pr.Policies.Select(p => p.Name)).IsEquivalentTo(["Build validation", "Required reviewers", "Linked work items", "Comments resolved"], CollectionOrdering.Matching);
        await Assert.That(pr.Policies.Select(p => p.Mark)).IsEquivalentTo([CiMark.Running, CiMark.Waiting, CiMark.Pass, CiMark.Pass], CollectionOrdering.Matching);
        await Assert.That(pr.Policies[1].Detail).IsEqualTo("1 of 2");
        await Assert.That(pr.Policies[3].Detail).IsEqualTo("optional");
    }

    [Test]
    public async Task A_completed_Azure_DevOps_PR_is_shown_by_id_without_project_or_repository()
    {
        // Arrange
        var tools = new RecordedTools()
            .Answer("az repos pr show --id 128", CiRecordedJson.AzPrCompleted)
            .Answer("az pipelines runs list", "[]")
            .Answer("az repos pr policy list", CiRecordedJson.AzPolicies);
        var az = new AzureDevOpsCi(tools.Run);

        // Act
        var pr = az.PullRequest(new CiQuery("/repo", "feature/invoice-export", Ado, 128)).Value!;

        // Assert
        await Assert.That(tools.Calls[0]).DoesNotContain("--project");
        await Assert.That(pr.State).IsEqualTo(CiPrState.Merged);
        await Assert.That(pr.MergeCommit).IsEqualTo("77a9d21e0f1a2b3c4d5e6f708192a3b4c5d6e7f8");
        await Assert.That(pr.MergedAt).IsEqualTo(new DateTimeOffset(2026, 12, 6, 9, 58, 0, 120, TimeSpan.Zero));
        await Assert.That(pr.Policies.First(p => p.Name == "Linked work items").Detail).IsEqualTo("AB#4312");
        await Assert.That(pr.Policies.First(p => p.Name == "Required reviewers").Detail).IsEqualTo("2 of 2");
    }

    [Test]
    public async Task No_active_Azure_DevOps_PR_is_not_found()
    {
        // Arrange
        var az = new AzureDevOpsCi(new RecordedTools().Answer("az repos pr list", "[]").Run);

        // Act
        var r = az.PullRequest(new CiQuery("/repo", "feature/x", Ado));

        // Assert
        await Assert.That(r.Outcome).IsEqualTo(CiOutcome.NotFound);
    }

    [Test]
    public async Task A_batched_main_run_is_found_by_git_and_says_which_other_PRs_it_covers()
    {
        // Arrange: no run has the merge commit itself; the newer run's commit contains it.
        const string merge = "77a9d21e0f1a2b3c4d5e6f708192a3b4c5d6e7f8";
        var tools = new RecordedTools()
            .Answer("az pipelines runs list --branch=refs/heads/main", CiRecordedJson.AzMainRuns)
            .Answer($"git -C /repo merge-base --is-ancestor {merge} 88b0e32f", "")
            .Answer("git -C /repo merge-base --is-ancestor", "", exit: 1)
            .Answer("git -C /repo log --no-show-signature --first-parent", "Merged PR 127: Fix totals\nMerged PR 126: Tidy\n")
            .Answer("az devops invoke --area build --resource timeline", CiRecordedJson.AzTimeline);
        var az = new AzureDevOpsCi(tools.Run);

        // Act
        var build = az.BaseBuild(new CiQuery("/repo", "feature/invoice-export", Ado, 128), "main", merge, detailed: true).Value!;

        // Assert
        await Assert.That(build.RunId).IsEqualTo(20940L);
        await Assert.That(build.AlsoCovers).IsEquivalentTo([126, 127], CollectionOrdering.Matching);
        await Assert.That(build.Rows.Select(r => r.Name)).IsEquivalentTo(["Build", "Test", "Deploy to staging", "Deploy to production"], CollectionOrdering.Matching);
        await Assert.That(build.Rows.Select(r => r.Mark)).IsEquivalentTo([CiMark.Pass, CiMark.Pass, CiMark.Waiting, CiMark.Queued], CollectionOrdering.Matching);
        await Assert.That(build.Rows[2].Detail).IsEqualTo("waiting for approval");
        await Assert.That(tools.Calls.Any(c => c.Contains("route-parameters project=web buildId=20940", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task A_main_run_with_the_merge_commit_itself_needs_no_git()
    {
        // Arrange
        var builds = new List<AdoBuild>
        {
            new() { Id = 3, SourceVersion = "bbbb2222cccc" },
            new() { Id = 2, SourceVersion = "aaaa1111bbbb" },
        };

        // Act
        var picked = AzureDevOpsCi.PickRuns(builds, "AAAA1111BBBB", (_, _) => throw new InvalidOperationException("git asked"));

        // Assert
        await Assert.That(picked.Select(b => b.Id)).IsEquivalentTo([2L], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("inProgress", null, "Running")]
    [Arguments("notStarted", null, "Queued")]
    [Arguments("completed", "succeeded", "Pass")]
    [Arguments("completed", "partiallySucceeded", "Fail")]
    [Arguments("completed", "canceled", "Fail")]
    [Arguments("cancelling", null, "Running")]
    public async Task Azure_DevOps_build_states_map_to_marks(string status, string? result, string expected)
    {
        // Act
        var mark = AzureDevOpsCi.BuildMark(status, result);

        // Assert
        await Assert.That(mark).IsEqualTo(Enum.Parse<CiMark>(expected));
    }

    [Test]
    [Arguments("ERROR: Before you can run Azure DevOps commands, you need to run the login command (az login if using AAD/MSA identity else az devops login if using PAT token) to setup credentials.", "SignedOut")]
    [Arguments("ERROR: 'repos' is misspelled or not recognized by the system.", "NoExtension")]
    [Arguments("Max retries exceeded with url: /contoso/_apis (Caused by NewConnectionError: Failed to establish a new connection)", "Offline")]
    public async Task Az_errors_are_told_apart(string stderr, string expected)
    {
        // Arrange
        var az = new AzureDevOpsCi(new RecordedTools().Answer("az", "", 1, stderr).Run);

        // Act
        var r = az.PullRequest(new CiQuery("/repo", "feature/x", Ado));

        // Assert
        await Assert.That(r.Outcome).IsEqualTo(Enum.Parse<CiOutcome>(expected));
    }

    [Test]
    public async Task Az_opens_runs_in_the_browser_since_it_prints_no_logs()
    {
        // Act
        var argv = new AzureDevOpsCi(new RecordedTools().Run).LogCommand(new CiRow("CI", CiMark.Fail, RunId: 20940));

        // Assert
        await Assert.That(argv).IsNull();
    }

    [Test]
    public async Task A_branch_that_could_be_read_as_an_option_is_never_passed_to_a_tool()
    {
        // Arrange
        var tools = new RecordedTools();

        // Act
        var gh = new GitHubCi(tools.Run).PullRequest(new CiQuery("/repo", "--help", Gh));
        var az = new AzureDevOpsCi(tools.Run).PullRequest(new CiQuery("/repo", "-x", Ado));

        // Assert
        await Assert.That(gh.Outcome).IsEqualTo(CiOutcome.NotFound);
        await Assert.That(az.Outcome).IsEqualTo(CiOutcome.NotFound);
        await Assert.That(tools.Calls.Count).IsEqualTo(0);
    }
}
