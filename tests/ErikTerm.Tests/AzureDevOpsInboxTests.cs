using System.Text.Json;
using ErikTerm.App.Host;
using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>What az prints for the inbox's calls (the azure-devops extension's JSON, shortened but in its shape).</summary>
internal static class AzInboxJson
{
    public const string MyId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    public const string TeamId = "9d3c8f6e-1a2b-4c5d-8e9f-0a1b2c3d4e5f";

    /// <summary><c>az devops invoke --area Location --resource connectionData</c>.</summary>
    public const string ConnectionData = """
        {"authenticatedUser":{"descriptor":"Microsoft.IdentityModel.Claims.ClaimsIdentity;72f988bf-86f1-41af-91ab-2d7cd011db47\\me@contoso.example",
          "id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","isActive":true,
          "properties":{"Account":{"$type":"System.String","$value":"me@contoso.example"}},"providerDisplayName":"Me Myself","resourceVersion":2,
          "subjectDescriptor":"aad.M2YyNTA0ZTAtNGY4OS0xMWQzLTlhMGMtMDMwNWU4MmMzMzAx"},
         "authorizedUser":{"id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","providerDisplayName":"Me Myself"},
         "deploymentId":"0a5b2c1d-0000-0000-0000-000000000000","deploymentType":"hosted","instanceId":"1b2c3d4e-0000-0000-0000-000000000000",
         "lastUserAccess":"2026-12-06T08:00:00.000Z","locationServiceData":{"defaultAccessMappingMoniker":"PublicAccessMapping","serviceOwner":"00025394-6065-48ca-87d9-7f5672854ef7"}}
        """;

    /// <summary><c>az repos pr list --reviewer ME</c>: one waiting for your vote, one a draft with an approval and a "waiting for author".</summary>
    public const string ReviewPrs = """
        [{"pullRequestId":131,"codeReviewId":131,"title":"Cache the price list","status":"active","isDraft":false,
          "creationDate":"2026-12-05T10:00:00.1234567+00:00","sourceRefName":"refs/heads/feature/prices","targetRefName":"refs/heads/main",
          "createdBy":{"displayName":"Dana Diaz","id":"6b1e2c3d-0000-0000-0000-000000000001","uniqueName":"dana@contoso.example"},
          "forkSource":null,"mergeStatus":"succeeded",
          "repository":{"id":"8a9b8f5e-2f9a-4c76-9a0e-1f7e8e6d2b33","name":"shop","project":{"id":"5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11","name":"web","state":"unchanged","visibility":"unchanged"},
                        "url":"https://dev.azure.com/contoso/5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11/_apis/git/repositories/8a9b8f5e-2f9a-4c76-9a0e-1f7e8e6d2b33"},
          "reviewers":[{"displayName":"Me Myself","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","isRequired":true,"vote":0,"hasDeclined":false,"isFlagged":false}],
          "url":"https://dev.azure.com/contoso/5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11/_apis/git/repositories/8a9b8f5e-2f9a-4c76-9a0e-1f7e8e6d2b33/pullRequests/131"},
         {"pullRequestId":127,"title":"Price rules\nfor the sale","status":"active","isDraft":true,
          "creationDate":"2026-12-06T07:30:00+00:00","sourceRefName":"refs/heads/sale/rules",
          "createdBy":{"displayName":"Ann Lee"},
          "repository":{"name":"pricing service","project":{"name":"web"}},
          "reviewers":[{"displayName":"Bo","vote":10},{"displayName":"Me Myself","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","vote":-5}]}]
        """;

    /// <summary><c>az repos pr list --creator ME</c>: two of yours, one approved, one rejected.</summary>
    public const string MyPrs = """
        [{"pullRequestId":128,"title":"Checkout keeps the basket","status":"active","isDraft":false,
          "creationDate":"2026-12-04T09:00:00.5+00:00","sourceRefName":"refs/heads/feature/basket",
          "createdBy":{"displayName":"Me Myself","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301"},
          "repository":{"name":"shop","project":{"name":"web"}},
          "reviewers":[{"displayName":"Ann Lee","vote":10},{"displayName":"[web]\\web Team","id":"9d3c8f6e-1a2b-4c5d-8e9f-0a1b2c3d4e5f","vote":0,"isContainer":true}]},
         {"pullRequestId":125,"title":"Old export","status":"active","isDraft":false,
          "creationDate":"2026-11-30T09:00:00+00:00","sourceRefName":"refs/heads/export",
          "createdBy":{"displayName":"Me Myself"},
          "repository":{"name":"shop","project":{"name":"web"}},
          "reviewers":[{"displayName":"Ann Lee","vote":-10},{"displayName":"Bo","vote":5}]}]
        """;

    /// <summary><c>az repos pr list --reviewer TEAM</c>: 131 is already yours to review, 128 is your own, 133 the team's only.</summary>
    public const string TeamPrs = """
        [{"pullRequestId":131,"title":"Cache the price list","creationDate":"2026-12-05T10:00:00+00:00","sourceRefName":"refs/heads/feature/prices",
          "createdBy":{"displayName":"Dana Diaz"},"repository":{"name":"shop","project":{"name":"web"}},"reviewers":[]},
         {"pullRequestId":128,"title":"Checkout keeps the basket","creationDate":"2026-12-04T09:00:00+00:00","sourceRefName":"refs/heads/feature/basket",
          "createdBy":{"displayName":"Me Myself"},"repository":{"name":"shop","project":{"name":"web"}},"reviewers":[]},
         {"pullRequestId":133,"title":"Fork: faster images","creationDate":"2026-12-06T11:00:00+00:00","sourceRefName":"refs/heads/images",
          "createdBy":{"displayName":"Eve"},"repository":{"name":"shop","project":{"name":"web"}},"reviewers":[{"displayName":"[web]\\web Team","vote":0}],
          "forkSource":{"name":"refs/heads/images","repository":{"name":"shop-fork"}}}]
        """;

    /// <summary><c>az boards query</c> for @Me: a bug and a user story, with System.AssignedTo as an identity.</summary>
    public const string MyWorkItems = """
        [{"commentVersionRef":null,"id":4211,"relations":null,"rev":7,
          "fields":{"System.AssignedTo":{"displayName":"Me Myself","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","uniqueName":"me@contoso.example"},
                    "System.ChangedDate":"2026-12-06T08:30:00.517Z","System.Id":4211,"System.State":"Active",
                    "System.Title":"Totals round the wrong way","System.WorkItemType":"Bug"},
          "url":"https://dev.azure.com/contoso/5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11/_apis/wit/workItems/4211"},
         {"id":4100,"rev":3,
          "fields":{"System.AssignedTo":{"displayName":"Me Myself"},"System.ChangedDate":"2026-12-01T12:00:00Z","System.Id":4100,"System.State":"New",
                    "System.Title":"Gift cards","System.WorkItemType":"User Story"},
          "url":"https://dev.azure.com/contoso/5c0e/_apis/wit/workItems/4100"}]
        """;

    /// <summary><c>az boards query</c> for the team's area and iteration: 4211 is yours already; one unassigned.</summary>
    public const string TeamWorkItems = """
        [{"id":4212,"fields":{"System.AssignedTo":{"displayName":"Dana Diaz"},"System.ChangedDate":"2026-12-06T09:00:00Z","System.Id":4212,
                              "System.State":"Active","System.Title":"Move the payment settings","System.WorkItemType":"Task"}},
         {"id":4211,"fields":{"System.ChangedDate":"2026-12-06T08:30:00Z","System.Id":4211,"System.State":"Active","System.Title":"Totals round the wrong way","System.WorkItemType":"Bug"}},
         {"id":4300,"fields":{"System.ChangedDate":"2026-12-02T09:00:00Z","System.Id":4300,"System.State":"New","System.Title":"Refund flow","System.WorkItemType":"Feature"}}]
        """;

    /// <summary><c>az devops team show --team "web Team"</c>.</summary>
    public const string Team = """
        {"description":"The default project team.","id":"9d3c8f6e-1a2b-4c5d-8e9f-0a1b2c3d4e5f","identity":null,
         "identityUrl":"https://spsprodweu5.vssps.visualstudio.com/A0a5b2c1d/_apis/Identities/9d3c8f6e-1a2b-4c5d-8e9f-0a1b2c3d4e5f",
         "name":"web Team","projectId":"5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11","projectName":"web",
         "url":"https://dev.azure.com/contoso/_apis/projects/5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11/teams/9d3c8f6e-1a2b-4c5d-8e9f-0a1b2c3d4e5f"}
        """;

    /// <summary><c>az boards area team list --team "web Team"</c>: one path with the ones under it, one without.</summary>
    public const string TeamAreas = """
        {"_links":{"self":{"href":"https://dev.azure.com/contoso/5c0e/9d3c/_apis/work/teamsettings/teamfieldvalues"}},
         "defaultValue":"web\\Payments","field":{"referenceName":"System.AreaPath","url":"https://dev.azure.com/contoso/_apis/wit/fields/System.AreaPath"},
         "url":"https://dev.azure.com/contoso/5c0e/9d3c/_apis/work/teamsettings/teamfieldvalues",
         "values":[{"includeChildren":true,"value":"web\\Payments"},{"includeChildren":false,"value":"web\\Checkout"}]}
        """;

    /// <summary><c>az boards iteration team list --team "web Team" --timeframe current</c>.</summary>
    public const string CurrentIteration = """
        [{"attributes":{"finishDate":"2026-12-18T00:00:00Z","startDate":"2026-12-07T00:00:00Z","timeFrame":"current"},
          "id":"a1b2c3d4-0000-0000-0000-000000000042","name":"Sprint 42","path":"web\\Sprint 42",
          "url":"https://dev.azure.com/contoso/5c0e/9d3c/_apis/work/teamsettings/iterations/a1b2c3d4-0000-0000-0000-000000000042"}]
        """;

    /// <summary><c>az repos pr policy list --id 128</c>: a build validation that passed, a reviewer policy waiting.</summary>
    public const string PassedPolicies = """
        [{"evaluationId":"5c0e","status":"approved","configuration":{"id":12,"isBlocking":true,"isEnabled":true,"type":{"displayName":"Build","id":"0609b952-1397-4640-95ec-e00a01b2c241"},
          "settings":{"buildDefinitionId":7,"displayName":"shop-ci"}},"context":{"buildId":20931,"isExpired":false}},
         {"evaluationId":"8d1f","status":"queued","configuration":{"id":13,"isBlocking":true,"type":{"displayName":"Minimum number of reviewers"},
          "settings":{"minimumApproverCount":2}},"context":null}]
        """;

    /// <summary><c>az repos pr policy list --id 125</c>: one build validation failed, another running.</summary>
    public const string FailedPolicies = """
        [{"evaluationId":"6d1f","status":"rejected","configuration":{"isBlocking":true,"isEnabled":true,"type":{"displayName":"Build"}},"context":{"buildId":20900}},
         {"evaluationId":"7e2a","status":"running","configuration":{"isBlocking":true,"isEnabled":true,"type":{"displayName":"Build"}},"context":{"buildId":20901}}]
        """;

    public static ToolResult Ok(string stdout) => new(0, stdout, "", false, null);
    public static ToolResult Err(string stderr) => new(1, "", stderr, false, null);
}

/// <summary>An az that answers each inbox call from <see cref="AzInboxJson"/> and records the calls (from several threads).</summary>
internal sealed class FakeAz
{
    private readonly Lock _lock = new();
    private readonly List<string[]> _calls = [];
    /// <summary>Answers by a word of the call: the first whose key all of the call contains wins over the recorded ones.</summary>
    public readonly Dictionary<string, ToolResult> Overrides = new(StringComparer.Ordinal);

    public List<string[]> Calls
    {
        get { lock (_lock) return [.. _calls]; }
    }

    public ToolResult Run(string[] argv)
    {
        lock (_lock) _calls.Add(argv);
        string line = string.Join(' ', argv);
        foreach (var (key, answer) in Overrides)
            if (key.Split('|').All(part => line.Contains(part, StringComparison.Ordinal))) return answer;
        return Recorded(argv, line);
    }

    private static ToolResult Recorded(string[] argv, string line)
    {
        string? Arg(string name) => Array.IndexOf(argv, name) is var i and >= 0 && i + 1 < argv.Length ? argv[i + 1] : null;
        if (line.Contains("connectionData", StringComparison.Ordinal)) return AzInboxJson.Ok(AzInboxJson.ConnectionData);
        if (line.Contains("repos pr policy list", StringComparison.Ordinal))
            return AzInboxJson.Ok(Arg("--id") == "125" ? AzInboxJson.FailedPolicies : AzInboxJson.PassedPolicies);
        if (line.Contains("repos pr list", StringComparison.Ordinal))
        {
            if (Arg("--creator") is not null) return AzInboxJson.Ok(AzInboxJson.MyPrs);
            return AzInboxJson.Ok(Arg("--reviewer") == AzInboxJson.TeamId ? AzInboxJson.TeamPrs : AzInboxJson.ReviewPrs);
        }
        if (line.Contains("boards query", StringComparison.Ordinal))
            return AzInboxJson.Ok(Arg("--wiql")!.Contains("@Me", StringComparison.Ordinal) ? AzInboxJson.MyWorkItems : AzInboxJson.TeamWorkItems);
        if (line.Contains("devops team show", StringComparison.Ordinal)) return AzInboxJson.Ok(AzInboxJson.Team);
        if (line.Contains("boards area team list", StringComparison.Ordinal)) return AzInboxJson.Ok(AzInboxJson.TeamAreas);
        if (line.Contains("boards iteration team list", StringComparison.Ordinal)) return AzInboxJson.Ok(AzInboxJson.CurrentIteration);
        return AzInboxJson.Err("ERROR: unexpected call");
    }
}

/// <summary>Issues &amp; PRs' Azure DevOps part: the az calls, reading their answers (recorded JSON), teams, failures, the config and the merge with GitHub.</summary>
public class AzureDevOpsInboxTests
{
    private static readonly InboxAzureProject Web = new("contoso", "web", ["web Team"]);
    private static readonly InboxAzureProject WebAlone = new("contoso", "web", []);

    private static InboxScope Scope(params InboxAzureDevOpsSettings[] configured) => InboxScope.Empty.WithAzureDevOps([], configured);

    private static InboxScope WebScope(bool team = true) => Scope(new InboxAzureDevOpsSettings("contoso", "web", team ? "web Team" : null));

    private static InboxReport Load(FakeAz az, InboxScope scope, bool hasAz = true) =>
        new AzureDevOpsInbox(az.Run, () => 0, () => hasAz).Load(scope, force: true);

    private static string Row(InboxItem i) =>
        $"{i.Section} {(i.IsPullRequest ? "!" : "#")}{i.Number}{(i.Team ? " team" : "")}";

    // ---- What a project gives -----------------------------------------------------------------------------------

    [Test]
    public async Task AProjectGivesReviewsYourPullRequestsAndWorkItemsWithTheTeamsMarked()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var report = Load(az, WebScope());

        // Assert
        await Assert.That(report.Error).IsNull();
        await Assert.That(report.Provider).IsEqualTo(InboxProvider.AzureDevOps);
        await Assert.That(report.Projects).IsEquivalentTo(["contoso/web"]);
        await Assert.That(report.Items.Select(Row)).IsEquivalentTo(
        [
            "review_requested !133 team", "review_requested !127", "review_requested !131",
            "my_pull_request !128", "my_pull_request !125",
            "assigned_issue #4212 team", "assigned_issue #4211", "assigned_issue #4300 team", "assigned_issue #4100",
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task APullRequestCarriesWhatTheRowShows()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var items = Load(az, WebScope()).Items;
        var review = items.Single(i => i.Number == 131);
        var draft = items.Single(i => i.Number == 127);
        var fork = items.Single(i => i.Number == 133);

        // Assert
        await Assert.That(review.Provider).IsEqualTo(InboxProvider.AzureDevOps);
        await Assert.That(review.Organization).IsEqualTo("contoso");
        await Assert.That(review.Project).IsEqualTo("web");
        await Assert.That(review.Repo).IsEqualTo("shop");
        await Assert.That(review.Title).IsEqualTo("Cache the price list");
        await Assert.That(review.Url).IsEqualTo("https://dev.azure.com/contoso/web/_git/shop/pullrequest/131");
        await Assert.That(review.Author).IsEqualTo("Dana Diaz");
        await Assert.That(review.UpdatedAt).IsEqualTo("2026-12-05T10:00:00Z");
        await Assert.That(review.HeadBranch).IsEqualTo("feature/prices");
        await Assert.That(review.ReviewDecision).IsNull();
        await Assert.That(review.CrossRepository).IsFalse();
        await Assert.That(draft.IsDraft).IsTrue();
        await Assert.That(draft.Title).IsEqualTo("Price rules for the sale");
        await Assert.That(draft.Url).IsEqualTo("https://dev.azure.com/contoso/web/_git/pricing%20service/pullrequest/127");
        await Assert.That(draft.ReviewDecision).IsEqualTo(AzureDevOpsInbox.WaitingForAuthor);
        await Assert.That(fork.CrossRepository).IsTrue();
    }

    [Test]
    public async Task YourPullRequestsHaveTheirBuildPoliciesAndVotes()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var items = Load(az, WebScope()).Items;
        var approved = items.Single(i => i.Number == 128);
        var rejected = items.Single(i => i.Number == 125);

        // Assert
        await Assert.That(approved.Checks).IsEqualTo("pass");
        await Assert.That(approved.ReviewDecision).IsEqualTo(AzureDevOpsInbox.Approved);
        await Assert.That(rejected.Checks).IsEqualTo("fail");
        await Assert.That(rejected.ReviewDecision).IsEqualTo(AzureDevOpsInbox.Rejected);
        await Assert.That(items.Single(i => i.Number == 131).Checks).IsNull();
    }

    [Test]
    public async Task AWorkItemHasItsTypeStateAndPage()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var items = Load(az, WebScope()).Items;
        var bug = items.Single(i => i.Number == 4211);
        var teams = items.Single(i => i.Number == 4212);

        // Assert
        await Assert.That(bug.Section).IsEqualTo(InboxSection.AssignedIssue);
        await Assert.That(bug.WorkItemType).IsEqualTo("Bug");
        await Assert.That(bug.State).IsEqualTo("Active");
        await Assert.That(bug.Title).IsEqualTo("Totals round the wrong way");
        await Assert.That(bug.Url).IsEqualTo("https://dev.azure.com/contoso/web/_workitems/edit/4211");
        await Assert.That(bug.UpdatedAt).IsEqualTo("2026-12-06T08:30:00Z");
        await Assert.That(bug.Team).IsFalse();
        await Assert.That(teams.Team).IsTrue();
        await Assert.That(teams.AssignedTo).IsEqualTo("Dana Diaz");
    }

    [Test]
    public async Task EveryCallNamesTheOrganizationAndNeverDetects()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        Load(az, WebScope());
        var calls = az.Calls;

        // Assert
        await Assert.That(calls.Count).IsEqualTo(11); // who you are, 3 for you, 2 policies, 3 about the team, 2 for the team
        foreach (var argv in calls)
        {
            await Assert.That(argv[0]).IsEqualTo("az");
            await Assert.That(string.Join(' ', argv)).Contains("--org https://dev.azure.com/contoso --detect false --only-show-errors --output json");
        }
        foreach (var argv in calls.Where(a => a[1] is "boards" || (a[1] == "repos" && a[3] == "list") || a[2] == "team"))
            await Assert.That(string.Join(' ', argv)).Contains("--project web");
    }

    [Test]
    public async Task YouAreTheConnectionDatasAuthenticatedUser()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        Load(az, WebScope(team: false));
        var first = az.Calls[0];
        var reviewer = az.Calls.Single(a => a.Contains("--reviewer"));

        // Assert
        await Assert.That(first).IsEquivalentTo(AzureDevOpsInbox.ConnectionDataArgv("contoso"), CollectionOrdering.Matching);
        await Assert.That(string.Join(' ', first)).Contains("devops invoke --area Location --resource connectionData");
        await Assert.That(reviewer[Array.IndexOf(reviewer, "--reviewer") + 1]).IsEqualTo(AzInboxJson.MyId);
        await Assert.That(az.Calls.Single(a => a.Contains("--creator"))).Contains(AzInboxJson.MyId);
    }

    [Test]
    public async Task WhenTheConnectionDataCantBeReadAzsOwnMeStandsIn()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["connectionData"] = AzInboxJson.Err("ERROR: The resource cannot be found.");

        // Act
        var report = Load(az, WebScope(team: false));
        var reviewer = az.Calls.Single(a => a.Contains("--reviewer"));

        // Assert
        await Assert.That(report.Error).IsNull();
        await Assert.That(reviewer[Array.IndexOf(reviewer, "--reviewer") + 1]).IsEqualTo("me");
        await Assert.That(report.Items.Count).IsEqualTo(6);
    }

    [Test]
    [Arguments("""{"authenticatedUser":{"id":"not-a-guid"}}""", "me")]
    [Arguments("""{"authenticatedUser":null}""", "me")]
    [Arguments("[]", "me")]
    [Arguments("<html>", "me")]
    [Arguments(AzInboxJson.ConnectionData, AzInboxJson.MyId)]
    public async Task OnlyAGuidIsTakenAsYou(string answer, string expected)
    {
        // Act
        var (id, error) = AzureDevOpsInbox.MeFrom(AzInboxJson.Ok(answer));

        // Assert
        await Assert.That(id).IsEqualTo(expected);
        await Assert.That(error).IsNull();
    }

    // ---- Teams --------------------------------------------------------------------------------------------------

    [Test]
    public async Task TheTeamsWorkItemsAreInItsAreasAndCurrentIteration()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        Load(az, WebScope());
        string teamQuery = az.Calls.Select(a => a[Array.IndexOf(a, "--wiql") + 1]).Single(q => q.Contains("AreaPath"));

        // Assert
        await Assert.That(teamQuery).Contains("[System.TeamProject] = 'web'");
        await Assert.That(teamQuery).Contains("([System.AreaPath] UNDER 'web\\Payments' OR [System.AreaPath] = 'web\\Checkout')");
        await Assert.That(teamQuery).Contains("[System.IterationPath] = 'web\\Sprint 42'");
        await Assert.That(teamQuery).Contains("[System.State] NOT IN ('Closed', 'Done', 'Removed')");
        await Assert.That(teamQuery).DoesNotContain("@Me");
        await Assert.That(az.Calls.Any(a => a.Contains("--reviewer") && a.Contains(AzInboxJson.TeamId))).IsTrue();
    }

    [Test]
    public async Task WithoutAnIterationTheTeamsAreasAreEnough()
    {
        // Arrange
        var areas = JsonSerializer.Deserialize(AzInboxJson.TeamAreas, AdoInboxJsonContext.Default.AdoTeamFieldValues);

        // Act
        string? query = AzureDevOpsInbox.TeamQuery("it's", areas, null);
        string? none = AzureDevOpsInbox.TeamQuery("web", new AdoTeamFieldValues { Values = [new AdoTeamFieldValue { Value = "" }] }, "web\\Sprint 1");
        string? odd = AzureDevOpsInbox.TeamQuery("web", new AdoTeamFieldValues { Field = new AdoTeamField { ReferenceName = "Custom]Field" }, Values = [new AdoTeamFieldValue { Value = "x" }] }, null);

        // Assert
        await Assert.That(query!).Contains("[System.TeamProject] = 'it''s'");
        await Assert.That(query!).DoesNotContain("IterationPath");
        await Assert.That(none).IsNull();
        await Assert.That(odd!).Contains("[System.AreaPath] = 'x'");
    }

    [Test]
    public async Task YourQueryIsAssignedToYouAndOpen()
    {
        // Act
        string query = AzureDevOpsInbox.MineQuery("web");

        // Assert
        await Assert.That(query).IsEqualTo(
            "SELECT [System.Id], [System.Title], [System.WorkItemType], [System.State], [System.ChangedDate], [System.AssignedTo] FROM WorkItems " +
            "WHERE [System.TeamProject] = 'web' AND [System.AssignedTo] = @Me AND [System.State] NOT IN ('Closed', 'Done', 'Removed') ORDER BY [System.ChangedDate] DESC");
    }

    [Test]
    public async Task ATeamThatIsntThereIsAQuietLineAndYourItemsStay()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["devops team show"] = AzInboxJson.Err("ERROR: The team with id or name web Tim does not exist.");

        // Act
        var report = Load(az, WebScope());

        // Assert
        await Assert.That(report.Error).IsEqualTo("team web Team of contoso/web: az: The team with id or name web Tim does not exist.");
        await Assert.That(report.Items.Count).IsEqualTo(6);
        await Assert.That(report.Items.Any(i => i.Team)).IsFalse();
    }

    [Test]
    public async Task ATeamsLaterCallsFailingKeepWhatCame()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["boards query|AreaPath"] = new ToolResult(-1, "", "", true, null);
        az.Overrides["boards iteration"] = AzInboxJson.Err("ERROR: no iterations");

        // Act
        var report = Load(az, WebScope());
        string teamQuery = az.Calls.Select(a => a[Array.IndexOf(a, "--wiql") + 1]).Single(q => q.Contains("AreaPath"));

        // Assert
        await Assert.That(report.Error).IsEqualTo("team web Team of contoso/web: Azure DevOps didn't answer in time");
        await Assert.That(report.Items.Where(i => i.Team).Select(i => i.Number)).IsEquivalentTo([133]);
        await Assert.That(teamQuery).DoesNotContain("IterationPath");
    }

    [Test]
    public async Task ATeamWithoutAnIdIsUnreadable()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["devops team show"] = AzInboxJson.Ok("""{"name":"web Team"}""");

        // Act
        var report = Load(az, WebScope());

        // Assert
        await Assert.That(report.Error).IsEqualTo("team web Team of contoso/web: az's answer couldn't be read");
    }

    [Test]
    public async Task ATeamsWorkItemsAreCut()
    {
        // Arrange
        var work = Enumerable.Range(1, 80).Select(n => JsonDocument.Parse("{\"id\":" + n + ",\"fields\":{\"System.Title\":\"t" + n + "\"}}").RootElement).ToList();
        work.Add(JsonDocument.Parse("""{"fields":{}}""").RootElement);

        // Act
        var items = AzureDevOpsInbox.TeamWorkItems(work, WebAlone, [new InboxItem { Section = InboxSection.AssignedIssue, Number = 1 }]).ToList();

        // Assert
        await Assert.That(items.Count).IsEqualTo(AzureDevOpsInbox.MaxTeamWorkItems);
        await Assert.That(items[0].Number).IsEqualTo(2);
        await Assert.That(items.All(i => i.Team)).IsTrue();
    }

    // ---- Failures -----------------------------------------------------------------------------------------------

    [Test]
    public async Task WithoutAzNothingRuns()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var report = Load(az, WebScope(), hasAz: false);

        // Assert
        await Assert.That(report.Error).IsEqualTo("az isn't installed");
        await Assert.That(az.Calls).IsEmpty();
        await Assert.That(report.Projects).IsEquivalentTo(["contoso/web"]);
    }

    [Test]
    public async Task SignedOutStopsAtWhoYouAre()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["connectionData"] = AzInboxJson.Err("ERROR: Before you can run Azure DevOps commands, you need to run the login command (az login if using AAD/MSA identity else az devops login if using PAT token) to setup credentials.");

        // Act
        var report = Load(az, WebScope());

        // Assert
        await Assert.That(report.Error).IsEqualTo("az isn't signed in to Azure DevOps (az login)");
        await Assert.That(report.Items).IsEmpty();
        await Assert.That(az.Calls.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AProjectThatFailsLeavesTheOthers()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["--project gone"] = AzInboxJson.Err("ERROR: TF200016: The following project does not exist: gone. Verify that the name of the project is correct.");
        var scope = Scope(new InboxAzureDevOpsSettings("contoso", "gone"), new InboxAzureDevOpsSettings("contoso", "web"));

        // Act
        var report = Load(az, scope);

        // Assert
        await Assert.That(report.Error).IsEqualTo("contoso/gone: az: TF200016: The following project does not exist: gone. Verify that the name of the project is correct.");
        await Assert.That(report.Items.Count).IsEqualTo(6);
        await Assert.That(az.Calls.Count(a => a.Contains("connectionData"))).IsEqualTo(1);
    }

    [Test]
    public async Task AnAnswerThatIsntJsonIsUnreadable()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["--creator"] = AzInboxJson.Ok("<html>");

        // Act
        var report = Load(az, WebScope(team: false));

        // Assert
        await Assert.That(report.Error).IsEqualTo("contoso/web: az's answer couldn't be read");
        await Assert.That(report.Items).IsEmpty();
    }

    [Test]
    [Arguments(1, "ERROR: 'repos' is misspelled or not recognized by the system.", false, "az's azure-devops extension isn't installed (az extension add --name azure-devops)")]
    [Arguments(1, "ERROR: TF400813: The user '' is not authorized to access this resource.", false, "az isn't signed in to Azure DevOps (az login)")]
    [Arguments(-1, "", true, "Azure DevOps didn't answer in time")]
    [Arguments(1, "ERROR: Max retries exceeded with url", false, "Azure DevOps can't be reached")]
    [Arguments(1, "ERROR: HTTP 429 Too Many Requests", false, "Azure DevOps' rate limit was reached: try again in a few minutes")]
    [Arguments(1, "ERROR: TF401019: The Git repository does not exist.\nmore", false, "az: TF401019: The Git repository does not exist.")]
    [Arguments(1, "", false, "az failed")]
    public async Task AzsFailureIsOneQuietLine(int exit, string stderr, bool timedOut, string expected)
    {
        // Act
        string text = AzureDevOpsInbox.Failure(new ToolResult(exit, "", stderr, timedOut, null));

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task AzThatWontStartIsNotInstalled()
    {
        // Act
        string text = AzureDevOpsInbox.Failure(new ToolResult(-1, "", "", false, "az isn't on PATH"));
        var (id, error) = AzureDevOpsInbox.MeFrom(new ToolResult(-1, "", "", false, "az isn't on PATH"));

        // Assert
        await Assert.That(text).IsEqualTo("az isn't installed");
        await Assert.That(id).IsNull();
        await Assert.That(error).IsEqualTo("az isn't installed");
    }

    // ---- Reading ------------------------------------------------------------------------------------------------

    [Test]
    public async Task NoWorkItemsIsNothingPrinted()
    {
        // Act
        var empty = AzureDevOpsInbox.WorkItems("");
        var bad = AzureDevOpsInbox.WorkItems("{\"id\":1}");
        var broken = AzureDevOpsInbox.WorkItems("[{");

        // Assert
        await Assert.That(empty!).IsEmpty();
        await Assert.That(bad).IsNull();
        await Assert.That(broken).IsNull();
    }

    [Test]
    public async Task AnAssigneeGivenAsTextIsReadToo()
    {
        // Arrange
        var w = JsonDocument.Parse("""{"id":7,"fields":{"System.AssignedTo":"Dana Diaz <dana@contoso.example>","System.Title":3}}""").RootElement;

        // Act
        var item = AzureDevOpsInbox.WorkItem(w, WebAlone);
        var odd = AzureDevOpsInbox.WorkItem(JsonDocument.Parse("[]").RootElement, WebAlone);

        // Assert
        await Assert.That(item.AssignedTo).IsEqualTo("Dana Diaz <dana@contoso.example>");
        await Assert.That(item.Title).IsEqualTo("");
        await Assert.That(odd.Number).IsEqualTo(0);
        await Assert.That(odd.Url).IsEqualTo("");
    }

    [Test]
    public async Task APullRequestWithoutARepositoryHasNoPage()
    {
        // Arrange
        var pr = new AdoInboxPr { PullRequestId = 5, Title = "x", SourceRefName = "refs/pull/4/merge" };

        // Act
        var item = AzureDevOpsInbox.PrItem(pr, new InboxAzureProject("contoso", "my project", []), InboxSection.ReviewRequested);

        // Assert
        await Assert.That(item.Url).IsEqualTo("");
        await Assert.That(item.Project).IsEqualTo("my project");
        await Assert.That(item.HeadBranch).IsNull();
        await Assert.That(item.UpdatedAt).IsNull();
    }

    [Test]
    public async Task BuildPoliciesBecomeTheChecks()
    {
        // Arrange
        static AdoPolicy Build(string status, bool expired = false, bool enabled = true) =>
            new() { Status = status, Configuration = new AdoPolicyConfiguration { IsEnabled = enabled, Type = new AdoPolicyType { DisplayName = "Build" } }, Context = new AdoPolicyContext { IsExpired = expired } };
        var reviewers = new AdoPolicy { Status = "rejected", Configuration = new AdoPolicyConfiguration { Type = new AdoPolicyType { DisplayName = "Minimum number of reviewers" } } };

        // Act
        string?[] checks =
        [
            AzureDevOpsInbox.Checks([Build("approved"), Build("notApplicable")]),
            AzureDevOpsInbox.Checks([Build("approved"), Build("queued")]),
            AzureDevOpsInbox.Checks([Build("approved", expired: true)]),
            AzureDevOpsInbox.Checks([Build("broken"), Build("running")]),
            AzureDevOpsInbox.Checks([reviewers, Build("rejected", enabled: false)]),
            AzureDevOpsInbox.Checks([Build("notApplicable")]),
            AzureDevOpsInbox.Checks(null),
        ];

        // Assert
        await Assert.That(checks).IsEquivalentTo(["pass", "pending", "pending", "fail", null, null, null], CollectionOrdering.Matching);
    }

    [Test]
    public async Task VotesBecomeADecision()
    {
        // Arrange
        static AdoInboxReviewer R(int? vote) => new() { Vote = vote };

        // Act
        string?[] decisions =
        [
            AzureDevOpsInbox.Vote([R(10), R(-10)]), AzureDevOpsInbox.Vote([R(10), R(-5)]), AzureDevOpsInbox.Vote([R(5), R(0)]),
            AzureDevOpsInbox.Vote([R(0), R(null)]), AzureDevOpsInbox.Vote(null),
        ];

        // Assert
        await Assert.That(decisions).IsEquivalentTo([AzureDevOpsInbox.Rejected, AzureDevOpsInbox.WaitingForAuthor, AzureDevOpsInbox.Approved, null, null],
            CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("2026-12-06T09:14:03.512345+00:00", "2026-12-06T09:14:03Z")]
    [Arguments("2026-12-06T10:14:03+01:00", "2026-12-06T09:14:03Z")]
    [Arguments("0001-01-01T00:00:00", null)]
    [Arguments("soon", null)]
    public async Task TimesBecomeUtc(string at, string? expected)
    {
        // Act
        string? utc = AzureDevOpsInbox.Utc(at);

        // Assert
        await Assert.That(utc).IsEqualTo(expected);
    }

    // ---- The cache ----------------------------------------------------------------------------------------------

    [Test]
    public async Task AFreshReportComesFromTheCacheUntilTheTeamsChange()
    {
        // Arrange
        long now = 1000;
        var az = new FakeAz();
        var inbox = new AzureDevOpsInbox(az.Run, () => now, () => true);
        var scope = WebScope(team: false);
        var first = inbox.Load(scope, force: false);
        int calls = az.Calls.Count;

        // Act
        now += InboxSource.FreshMs - 1;
        var second = inbox.Load(scope, force: false);
        var withTeam = inbox.Cached(WebScope());

        // Assert
        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(az.Calls.Count).IsEqualTo(calls);
        await Assert.That(withTeam).IsNull();
        await Assert.That(inbox.HasScope(InboxScope.Empty)).IsFalse();
    }

    [Test]
    public async Task NothingToLookInIsNotAnError()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var report = Load(az, InboxScope.Empty);

        // Assert
        await Assert.That(report.Error).IsNull();
        await Assert.That(report.Projects).IsEmpty();
        await Assert.That(az.Calls).IsEmpty();
    }

    // ---- The scope ----------------------------------------------------------------------------------------------

    private static readonly (string, string)[] GitHubPanes = [("acme/app", "/src/app")];
    private static readonly (string, string, string, string)[] AzurePanes = [("contoso", "web", "shop", "/src/shop")];
    private static readonly InboxAzureDevOpsSettings[] FabrikamOps = [new("fabrikam", "ops")];

    [Test]
    [Arguments(true, true, "acme/app,acme/lib", "contoso/web,fabrikam/ops")]
    [Arguments(false, true, "", "contoso/web,fabrikam/ops")]
    [Arguments(true, false, "acme/app,acme/lib", "")]
    [Arguments(false, false, "", "")]
    public async Task EachHostCanBeLeftOutOfTheInbox(bool github, bool azureDevOps, string repos, string projects)
    {
        // Arrange
        var settings = new Settings
        {
            InboxShowGithub = github, InboxShowAzureDevops = azureDevOps, InboxRepos = ["acme/lib"], InboxAzureDevOps = FabrikamOps,
        };

        // Act
        var scope = InboxScope.For(settings, GitHubPanes, AzurePanes);

        // Assert: a host left out has nothing to look in, so it isn't asked
        await Assert.That(string.Join(',', scope.Repos)).IsEqualTo(repos);
        await Assert.That(string.Join(',', scope.Projects.Select(p => p.Name))).IsEqualTo(projects);
    }

    [Test]
    public async Task WithoutAzureDevOpsStatusOnlyTheConfiguredProjectsCount()
    {
        // Arrange
        var settings = new Settings { AzureDevopsStatus = false, InboxAzureDevOps = FabrikamOps };

        // Act
        var scope = InboxScope.For(settings, GitHubPanes, AzurePanes);

        // Assert
        await Assert.That(scope.Projects.Select(p => p.Name)).IsEquivalentTo(["fabrikam/ops"]);
        await Assert.That(scope.Repos).IsEquivalentTo(["acme/app"]);
    }

    [Test]
    public async Task PanesAndTheConfigGiveTheProjectsWithTheirTeams()
    {
        // Arrange
        var panes = new[] { ("contoso", "Web", "shop", "/src/shop"), ("contoso", "web", "api", "/src/api"), ("fabrikam", "ops", "infra", "/src/infra"), ("bad/org", "x", "y", "/x") };
        InboxAzureDevOpsSettings[] configured =
        [
            new("contoso", "web", "web Team"), new("contoso", "web", "Payments"), new("contoso", "WEB", "web team"), new("contoso", "mobile"), new("a b", "c"),
        ];

        // Act
        var scope = InboxScope.Build([("acme/app", "/src/app")], []).WithAzureDevOps(panes, configured);
        var webPr = new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.MyPullRequest, Organization = "contoso", Project = "web", Repo = "API" };
        var otherRepo = new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.MyPullRequest, Organization = "contoso", Project = "web", Repo = "docs" };
        var mobileItem = new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.AssignedIssue, Organization = "contoso", Project = "mobile" };
        var webItem = new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.AssignedIssue, Organization = "contoso", Project = "web" };

        // Assert
        await Assert.That(scope.Repos).IsEquivalentTo(["acme/app"]);
        await Assert.That(scope.Projects.Select(p => $"{p.Name}:{string.Join(',', p.Teams)}")).IsEquivalentTo(
            ["a b/c:", "contoso/mobile:", "contoso/web:web Team,Payments", "fabrikam/ops:"], CollectionOrdering.Matching);
        await Assert.That(scope.CheckoutOf(webPr)).IsEqualTo("/src/api");
        await Assert.That(scope.CheckoutOf(otherRepo)).IsNull();
        await Assert.That(scope.CheckoutOf(webItem)).IsEqualTo("/src/shop");
        await Assert.That(scope.CheckoutOf(mobileItem)).IsNull();
        await Assert.That(scope.CheckoutOf(new InboxItem { Repo = "acme/app" })).IsEqualTo("/src/app");
        await Assert.That(scope.AzureDevOpsKey).Contains("contoso/web[web team,payments]");
    }

    [Test]
    public async Task AtMostTenProjectsAreLookedIn()
    {
        // Arrange
        var configured = Enumerable.Range(0, 15).Select(i => new InboxAzureDevOpsSettings("contoso", $"p{i:00}"));

        // Act
        var scope = Scope([.. configured]);

        // Assert
        await Assert.That(scope.Projects.Count).IsEqualTo(InboxScope.MaxProjects);
        await Assert.That(scope.Projects[0].Name).IsEqualTo("contoso/p00");
    }

    // ---- The config ---------------------------------------------------------------------------------------------

    [Test]
    public async Task ProjectsAreReadFromTheConfig()
    {
        // Arrange
        const string toml = """
            [[inbox_azure_devops]]
            organization = "contoso"
            project = "web"
            team = "web Team"

            [[inbox_azure_devops]]
            organization = "https://dev.azure.com/fabrikam/"
            project = "ops"

            [[inbox_azure_devops]]
            organization = "https://tailspin.visualstudio.com"
            project = "games"
            team = ""

            [[inbox_azure_devops]]
            organization = "Contoso"
            project = "WEB"
            team = "WEB TEAM"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(r.Settings.InboxAzureDevOps).IsEquivalentTo(
        [
            new InboxAzureDevOpsSettings("contoso", "web", "web Team"),
            new InboxAzureDevOpsSettings("fabrikam", "ops"),
            new InboxAzureDevOpsSettings("tailspin", "games"),
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ABadEntryIsReportedAndLeftOut()
    {
        // Arrange
        const string toml = """
            [[inbox_azure_devops]]
            organization = "contoso"
            projet = "web"

            [[inbox_azure_devops]]
            project = "web"

            [[inbox_azure_devops]]
            organization = "contoso"
            project = "a/b"

            [[inbox_azure_devops]]
            organization = 3
            project = "web"

            [[inbox_azure_devops]]
            organization = "contoso"
            project = "web"
            team = "it's"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.InboxAzureDevOps).IsEquivalentTo([new InboxAzureDevOpsSettings("contoso", "web")]);
        await Assert.That(r.Diagnostics.Any(d => d.Contains("inbox_azure_devops[1]: unknown field 'projet'") && d.Contains("project"))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("inbox_azure_devops[1]: needs project"))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("inbox_azure_devops[2]: needs organization"))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("inbox_azure_devops[3]: needs project"))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("inbox_azure_devops[4]: organization must be a string"))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("inbox_azure_devops[5]: team \"it's\" isn't a team name"))).IsTrue();
    }

    [Test]
    public async Task OneTableOrNoneIsFine()
    {
        // Act
        var none = SettingsLoader.Parse("").Settings;
        var one = SettingsLoader.Parse("[inbox_azure_devops]\norganization = \"contoso\"\nproject = \"web\"");
        var wrong = SettingsLoader.Parse("inbox_azure_devops = \"contoso/web\"");
        var notTables = SettingsLoader.Parse("inbox_azure_devops = [1]");

        // Assert
        await Assert.That(none.InboxAzureDevOps).IsEmpty();
        await Assert.That(one.Settings.InboxAzureDevOps).IsEquivalentTo([new InboxAzureDevOpsSettings("contoso", "web")]);
        await Assert.That(wrong.Settings.InboxAzureDevOps).IsEmpty();
        await Assert.That(wrong.Diagnostics.Any(d => d.Contains("expected [[inbox_azure_devops]] tables"))).IsTrue();
        await Assert.That(notTables.Diagnostics.Any(d => d.Contains("inbox_azure_devops[1]: expected a table"))).IsTrue();
    }

    // ---- Both providers: the merge, the CLI and the IPC reply ---------------------------------------------------

    private static InboxScope BothScope() => InboxScope.Build([("acme/app", "/src/app")], [])
        .WithAzureDevOps([], [new InboxAzureDevOpsSettings("contoso", "web", "web Team")]);

    private static InboxProviders Providers(FakeAz az, bool hasGh = true) =>
        new(new GitHubInbox(_ => AzInboxJson.Ok(GitHubInboxTests.Answer), () => 0, () => hasGh), new AzureDevOpsInbox(az.Run, () => 0, () => true));

    [Test]
    public async Task BothProvidersAreMergedNewestFirstPerSection()
    {
        // Arrange
        var providers = Providers(new FakeAz());

        // Act
        var report = providers.LoadAll(BothScope(), force: false);
        var reviews = report.Items.Where(i => i.Section == InboxSection.ReviewRequested).Select(i => i.Number).ToList();

        // Assert
        await Assert.That(report.Repos).IsEquivalentTo(["acme/app"]);
        await Assert.That(report.Projects).IsEquivalentTo(["contoso/web"]);
        await Assert.That(report.Errors).IsNull();
        await Assert.That(reviews).IsEquivalentTo([133, 9, 127, 7, 131], CollectionOrdering.Matching); // 7 and 131 are as old: GitHub's first
        await Assert.That(report.Items.Count).IsEqualTo(14);
    }

    [Test]
    public async Task OneProvidersFailureRidesAlongAndBothFailingIsTheError()
    {
        // Arrange
        var signedOut = new FakeAz();
        signedOut.Overrides["connectionData"] = AzInboxJson.Err("ERROR: Please run 'az login' to setup account.");

        // Act
        var partial = IpcRequests.InboxResponse(Providers(signedOut), BothScope());
        var failed = IpcRequests.InboxResponse(Providers(signedOut, hasGh: false), BothScope());

        // Assert
        await Assert.That(partial.Ok).IsTrue();
        await Assert.That(partial.Inbox!.Items.Count).IsEqualTo(5);
        await Assert.That(partial.Inbox.Errors!.Single().Provider).IsEqualTo(InboxProvider.AzureDevOps);
        await Assert.That(partial.Inbox.Errors!.Single().Message).IsEqualTo("az isn't signed in to Azure DevOps (az login)");
        await Assert.That(failed.Ok).IsFalse();
        await Assert.That(failed.Error).IsEqualTo("gh isn't installed; az isn't signed in to Azure DevOps (az login)");
    }

    [Test]
    public async Task AProviderThatThrowsIsAQuietLine()
    {
        // Arrange
        var broken = new AzureDevOpsInbox(_ => throw new InvalidOperationException("broken"), () => 0, () => true);

        // Act
        var report = InboxProviders.SafeLoad(broken, BothScope(), force: false);

        // Assert
        await Assert.That(report.Provider).IsEqualTo(InboxProvider.AzureDevOps);
        await Assert.That(report.Error).IsEqualTo("az failed");
    }

    [Test]
    public async Task TheJsonNamesTheProviderAndTheWorkItemsType()
    {
        // Arrange
        var report = Providers(new FakeAz()).LoadAll(BothScope(), force: false);
        report.Errors = [new InboxProblem { Provider = InboxProvider.AzureDevOps, Message = "x" }];

        // Act
        string json = JsonSerializer.Serialize(report, IpcJson.Pretty.InboxReport);
        var back = JsonSerializer.Deserialize(json, IpcJson.Default.InboxReport)!;

        // Assert
        await Assert.That(json).Contains("\"provider\": \"azure_devops\"");
        await Assert.That(json).Contains("\"provider\": \"github\"");
        await Assert.That(json).Contains("\"work_item_type\": \"Bug\"");
        await Assert.That(json).Contains("\"organization\": \"contoso\"");
        await Assert.That(json).Contains("\"projects\": [");
        await Assert.That(json).Contains("\"team\": true");
        await Assert.That(back.Errors!.Single().Message).IsEqualTo("x");
        await Assert.That(back.Items.Count(i => i.IsAzureDevOps)).IsEqualTo(9);
    }

    [Test]
    public async Task TheCliTableShowsBothAndTheFailures()
    {
        // Arrange
        var report = Providers(new FakeAz()).LoadAll(BothScope(), force: false);
        report.Errors = [new InboxProblem { Provider = InboxProvider.AzureDevOps, Message = "team web Team of contoso/web: az failed" }];

        // Act
        string text = InboxProviders.FormatText(report);
        string[] lines = text.Split('\n');
        string empty = InboxProviders.FormatText(new InboxReport { Repos = ["a/b"], Projects = ["c/d"] });

        // Assert
        await Assert.That(lines.Single(l => l.Contains("web/shop!133"))).StartsWith("review (team) ");
        await Assert.That(lines.Single(l => l.Contains("web/shop!128"))).StartsWith("mine ");
        await Assert.That(lines.Single(l => l.Contains("web Bug #4211"))).StartsWith("assigned ");
        await Assert.That(lines.Single(l => l.Contains("web Feature #4300"))).StartsWith("assigned (team) ");
        await Assert.That(text).Contains("acme/app#46");
        await Assert.That(text).EndsWith("Azure DevOps: team web Team of contoso/web: az failed\n");
        await Assert.That(empty).IsEqualTo("nothing waiting in 1 repository and 1 Azure DevOps project\n");
    }

    // ---- The words ----------------------------------------------------------------------------------------------

    [Test]
    public async Task AzureDevOpsItemsAreNamedWithBangAndTheirType()
    {
        // Arrange
        var items = Load(new FakeAz(), WebScope()).Items;
        var pr = items.Single(i => i.Number == 127);
        var bug = items.Single(i => i.Number == 4211);
        var teams = items.Single(i => i.Number == 4300);
        var gh = new InboxItem { Repo = "acme/app", Number = 4 };

        // Act
        string[] references = [InboxText.Reference(pr), InboxText.Reference(bug), InboxText.Reference(gh), InboxText.Reference(bug, compact: true)];

        // Assert
        await Assert.That(references).IsEquivalentTo(["web/pricing service !127", "web · Bug #4211", "acme/app #4", "web Bug #4211"], CollectionOrdering.Matching);
        await Assert.That(InboxText.Detail(pr)).IsEqualTo("Ann Lee  ·  waiting for author");
        await Assert.That(InboxText.Detail(bug)).IsEqualTo("Active");
        await Assert.That(InboxText.Detail(teams)).IsEqualTo("New  ·  unassigned");
        await Assert.That(InboxText.Decision(AzureDevOpsInbox.Rejected)).IsEqualTo("rejected");
        await Assert.That(InboxText.Reference(new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.AssignedIssue, Project = "web", Number = 3 }))
            .IsEqualTo("web · #3");
    }

    [Test]
    public async Task TheAssignedHeadingSaysWorkItemsWhenThereAreSome()
    {
        // Act
        string plain = InboxSection.Title(InboxSection.AssignedIssue);
        string both = InboxSection.Title(InboxSection.AssignedIssue, workItems: true);

        // Assert
        await Assert.That(plain).IsEqualTo("Assigned issues");
        await Assert.That(both).IsEqualTo("Assigned issues & work items");
        await Assert.That(InboxProvider.Name(InboxProvider.AzureDevOps)).IsEqualTo("Azure DevOps");
        await Assert.That(InboxProvider.Name(InboxProvider.GitHub)).IsEqualTo("GitHub");
    }
}
