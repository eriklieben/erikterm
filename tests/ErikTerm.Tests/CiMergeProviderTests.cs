using ErikTerm.App.Integrations.Ci;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// The providers' merge side (Integrations/Ci/GitHubCi.cs, AzureDevOpsCi.cs) on recorded gh and az output: how a PR
/// merges for each pr_merge_method, running the merge command, and the states that block it.
/// </summary>
public class CiMergeProviderTests
{
    private static readonly CiRemote Gh = CiRemote.GitHub("you/erikterm");
    private static readonly CiRemote Ado = new(CiHost.AzureDevOps, null, "contoso", "web", "shop");

    // ---- GitHub -------------------------------------------------------------------------------

    [Test]
    [Arguments("Squash", "Squash")]
    [Arguments("Merge", "Merge")]
    [Arguments("Rebase", "Rebase")]
    public async Task A_GitHub_merge_method_that_is_set_is_used_without_asking_gh(string setting, string expected)
    {
        // Arrange
        var tools = new RecordedTools();
        var gh = new GitHubCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Gh, 44);

        // Act
        var how = gh.MergeHow(in q, Enum.Parse<PrMergeMethod>(setting), out string? error);

        // Assert
        await Assert.That(how).IsEqualTo(Enum.Parse<CiMergeHow>(expected));
        await Assert.That(error).IsNull();
        await Assert.That(tools.Calls).IsEmpty();
    }

    [Test]
    public async Task Auto_on_GitHub_asks_gh_which_merge_methods_the_repository_allows()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh repo view", """{"squashMergeAllowed":false,"mergeCommitAllowed":true,"rebaseMergeAllowed":true}""");
        var gh = new GitHubCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Gh, 44);

        // Act
        var how = gh.MergeHow(in q, PrMergeMethod.Auto, out string? error);

        // Assert
        await Assert.That(how).IsEqualTo(CiMergeHow.Merge);
        await Assert.That(error).IsNull();
        await Assert.That(tools.Calls[0]).IsEqualTo("gh repo view --json " + GitHubCi.RepoMergeFields);
    }

    [Test]
    public async Task Auto_on_GitHub_says_why_when_no_merge_method_is_allowed()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh repo view", """{"squashMergeAllowed":false,"mergeCommitAllowed":false,"rebaseMergeAllowed":false}""");
        var gh = new GitHubCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Gh, 44);

        // Act
        var how = gh.MergeHow(in q, PrMergeMethod.Auto, out string? error);

        // Assert
        await Assert.That(how).IsNull();
        await Assert.That(error).IsEqualTo("the repository allows no merge method gh knows");
    }

    [Test]
    public async Task Auto_on_GitHub_says_why_when_gh_cant_tell()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh repo view", "", exit: 1, stderr: "HTTP 404");
        var gh = new GitHubCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Gh, 44);

        // Act
        var how = gh.MergeHow(in q, PrMergeMethod.Auto, out string? error);

        // Assert
        await Assert.That(how).IsNull();
        await Assert.That(error).IsEqualTo("gh couldn't say which merge methods the repository allows");
    }

    [Test]
    public async Task A_GitHub_merge_runs_the_command_and_gives_its_error()
    {
        // Arrange
        var tools = new RecordedTools()
            .Answer("gh pr merge 44", "", exit: 1, stderr: "X Pull request #44 is not mergeable")
            .Answer("gh pr merge 45", "merged");
        var gh = new GitHubCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Gh, 44);

        // Act
        string? failed = gh.Merge(in q, ["gh", "pr", "merge", "44", "--squash"]);
        string? worked = gh.Merge(in q, ["gh", "pr", "merge", "45", "--squash"]);

        // Assert
        await Assert.That(failed).IsEqualTo("X Pull request #44 is not mergeable");
        await Assert.That(worked).IsNull();
        await Assert.That(tools.Calls).IsEquivalentTo(["gh pr merge 44 --squash", "gh pr merge 45 --squash"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_GitHub_merge_without_a_known_head_commit_doesnt_pin_one()
    {
        // Arrange
        var gh = new GitHubCi(new RecordedTools().Run);
        var q = new CiQuery("/repo", "fix/x", Gh, 44);

        // Act
        var argv = gh.MergeArgv(in q, 44, CiMergeHow.Squash, null);

        // Assert
        await Assert.That(argv).IsEquivalentTo(["gh", "pr", "merge", "44", "--squash"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_GitHub_PR_whose_state_is_dirty_has_conflicts()
    {
        // Act
        var m = GitHubCi.Mergeable("MERGEABLE", "dirty", false);

        // Assert
        await Assert.That(m).IsEqualTo(CiMergeable.Conflicts);
    }

    [Test]
    public async Task A_GitHub_PR_blocked_by_requested_changes_says_so()
    {
        // Act
        string? by = GitHubCi.BlockedBy("BLOCKED", "changes_requested", false);

        // Assert
        await Assert.That(by).IsEqualTo("changes requested");
    }

    // ---- Azure DevOps -------------------------------------------------------------------------

    [Test]
    [Arguments("Squash", "Squash")]
    [Arguments("Merge", "Merge")]
    [Arguments("Auto", "Default")]
    public async Task An_Azure_DevOps_merge_method_maps_to_how_az_completes_the_PR(string setting, string expected)
    {
        // Arrange
        var tools = new RecordedTools();
        var az = new AzureDevOpsCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Ado, 128);

        // Act
        var how = az.MergeHow(in q, Enum.Parse<PrMergeMethod>(setting), out string? error);

        // Assert
        await Assert.That(how).IsEqualTo(Enum.Parse<CiMergeHow>(expected));
        await Assert.That(error).IsNull();
        await Assert.That(tools.Calls).IsEmpty();
    }

    [Test]
    public async Task An_Azure_DevOps_merge_runs_the_command_and_gives_its_error()
    {
        // Arrange
        var tools = new RecordedTools()
            .Answer("az repos pr update --id 128", "", exit: 1, stderr: "WARNING: slow\nTF401027: You need the Git 'PullRequestContribute' permission")
            .Answer("az repos pr update --id 129", "{}");
        var az = new AzureDevOpsCi(tools.Run);
        var q = new CiQuery("/repo", "fix/x", Ado, 128);

        // Act
        string? failed = az.Merge(in q, ["az", "repos", "pr", "update", "--id", "128", "--status", "completed"]);
        string? worked = az.Merge(in q, ["az", "repos", "pr", "update", "--id", "129", "--status", "completed"]);

        // Assert
        await Assert.That(failed).IsEqualTo("TF401027: You need the Git 'PullRequestContribute' permission");
        await Assert.That(worked).IsNull();
    }

    [Test]
    public async Task An_Azure_DevOps_rejection_without_a_name_is_by_a_reviewer()
    {
        // Arrange
        var pr = new AdoPr { PullRequestId = 128, Status = "active", MergeStatus = "succeeded", Reviewers = [new AdoReviewer { Vote = -10 }] };

        // Act
        var m = AzureDevOpsCi.Mergeable(pr, [], out string? by);

        // Assert
        await Assert.That(m).IsEqualTo(CiMergeable.Blocked);
        await Assert.That(by).IsEqualTo("rejected by a reviewer");
    }

    [Test]
    public async Task The_Azure_DevOps_PR_commands_name_the_repos_group_of_az()
    {
        // Arrange
        var byNumber = new CiQuery("/repo", "fix/x", Ado, 128);
        var byBranch = new CiQuery("/repo", "fix/x", Ado, 0);

        // Act
        string show = string.Join(' ', AzureDevOpsCi.PrArgv(in byNumber));
        string list = string.Join(' ', AzureDevOpsCi.PrArgv(in byBranch));
        string policy = string.Join(' ', AzureDevOpsCi.PolicyArgv(Ado, 128));

        // Assert
        await Assert.That(show).StartsWith("az repos pr show --id 128 --org ");
        await Assert.That(list).StartsWith("az repos pr list --source-branch fix/x --status active --top 1 --project web --repository shop --org ");
        await Assert.That(policy).StartsWith("az repos pr policy list --id 128 --org ");
    }
}
