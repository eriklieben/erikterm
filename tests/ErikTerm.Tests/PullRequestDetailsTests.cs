using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Native;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>Recorded answers of the details pane's gh and az calls, in the shapes the tools print them.</summary>
internal static class PrDetailsJson
{
    public const string Head = "0123456789abcdef0123456789abcdef01234567";

    /// <summary><c>gh pr view 7 -R acme/app --json …</c>: conflicts, auto-merge on, three reviews, a team asked, three checks, two issues.</summary>
    public const string GhView = """
        {"author":{"id":"MDQ6VXNlcjE=","is_bot":false,"login":"alice","name":"Alice"},
         "autoMergeRequest":{"authorEmail":null,"commitBody":null,"commitHeadline":null,"enabledAt":"2026-12-05T11:00:00Z",
           "enabledBy":{"login":"alice"},"mergeMethod":"SQUASH"},
         "baseRefName":"main",
         "body":"Fixes the parser.\r\n\r\n<!-- Describe your change -->\r\n![screenshot](https://user-images.githubusercontent.com/1/2.png)\r\n\u001b[31mred\u001b[0m\r\nCloses #12",
         "closingIssuesReferences":[
           {"id":"I_kwDO1","number":12,"repository":{"id":"R_1","name":"app","owner":{"id":"O_1","login":"acme"}},"url":"https://github.com/acme/app/issues/12"},
           {"id":"I_kwDO2","number":3,"repository":{"id":"R_2","name":"lib","owner":{"id":"O_1","login":"acme"}},"url":"https://github.com/acme/lib/issues/3"}],
         "createdAt":"2026-12-01T09:00:00Z",
         "headRefName":"fix/parser",
         "headRefOid":"0123456789abcdef0123456789abcdef01234567",
         "isDraft":false,
         "latestReviews":[
           {"id":"PRR_1","author":{"login":"bob"},"authorAssociation":"MEMBER","body":"","submittedAt":"2026-12-04T10:00:00Z",
            "includesCreatedEdit":false,"reactionGroups":[],"state":"APPROVED","commit":{"oid":"0123456789abcdef0123456789abcdef01234567"}},
           {"id":"PRR_2","author":{"login":"carol"},"authorAssociation":"MEMBER","body":"Needs a test","submittedAt":"2026-12-04T11:00:00Z",
            "includesCreatedEdit":false,"reactionGroups":[],"state":"CHANGES_REQUESTED","commit":{"oid":"0123456789abcdef0123456789abcdef01234567"}},
           {"id":"PRR_3","author":{"login":"Me"},"authorAssociation":"MEMBER","body":"","submittedAt":"2026-12-04T12:00:00Z",
            "includesCreatedEdit":false,"reactionGroups":[],"state":"COMMENTED","commit":{"oid":"0123456789abcdef0123456789abcdef01234567"}}],
         "mergeStateStatus":"DIRTY",
         "mergeable":"CONFLICTING",
         "reviewDecision":"CHANGES_REQUESTED",
         "reviewRequests":[{"__typename":"User","login":"me"},{"__typename":"User","login":"dave"},{"__typename":"Team","name":"Core","slug":"core"}],
         "statusCheckRollup":[
           {"__typename":"CheckRun","completedAt":"2026-12-05T10:05:00Z","conclusion":"SUCCESS","detailsUrl":"https://github.com/acme/app/actions/runs/11/job/1",
            "name":"build","startedAt":"2026-12-05T10:00:00Z","status":"COMPLETED","workflowName":"CI"},
           {"__typename":"CheckRun","completedAt":"2026-12-05T10:07:00Z","conclusion":"FAILURE","detailsUrl":"https://github.com/acme/app/actions/runs/11/job/2",
            "name":"test","startedAt":"2026-12-05T10:00:00Z","status":"COMPLETED","workflowName":"CI"},
           {"__typename":"StatusContext","context":"sonarcloud","startedAt":"2026-12-05T10:00:00Z","state":"PENDING","targetUrl":"https://sonarcloud.io/x"}],
         "title":"Fix the parser",
         "updatedAt":"2026-12-05T10:00:00Z"}
        """;

    /// <summary>The <c>gh api graphql</c> answer: you, 4 comments, one open and two resolved threads.</summary>
    public const string GhConversation = """
        {"data":{"viewer":{"login":"me"},"repository":{"pullRequest":{"comments":{"totalCount":4},
          "reviewThreads":{"totalCount":3,"nodes":[{"isResolved":false},{"isResolved":true},{"isResolved":true}]}}}}}
        """;

    /// <summary><c>az repos pr show --id 128</c>: auto-complete on, a required approver, the team, and you waiting for the author.</summary>
    public const string AzShow = """
        {"artifactId":"vstfs:///Git/PullRequestId/5c0ee2a1%2f8e3d%2f128",
         "autoCompleteSetBy":{"displayName":"Dana Diaz","id":"5a6b7c8d-0000-0000-0000-000000000001","uniqueName":"dana@contoso.example"},
         "closedBy":null,"closedDate":null,"codeReviewId":128,
         "completionOptions":{"deleteSourceBranch":true,"mergeStrategy":"squash"},
         "createdBy":{"displayName":"Dana Diaz","id":"5a6b7c8d-0000-0000-0000-000000000001","uniqueName":"dana@contoso.example"},
         "creationDate":"2026-12-03T09:14:03.512345+00:00",
         "description":"Keeps the basket\n\n\n\n- [x] tests\n\tindented",
         "isDraft":false,
         "lastMergeCommit":{"commitId":"fedcba9876543210fedcba9876543210fedcba98"},
         "lastMergeSourceCommit":{"commitId":"abcdef0123456789abcdef0123456789abcdef01"},
         "lastMergeTargetCommit":{"commitId":"1111111111111111111111111111111111111111"},
         "mergeStatus":"succeeded","pullRequestId":128,
         "repository":{"id":"7c1d","name":"shop","project":{"id":"5c0ee2a1-0f4e-4b8e-9f43-2c6fbf0a9d11","name":"web"}},
         "reviewers":[
           {"displayName":"Fox Mulder","hasDeclined":false,"id":"aaaaaaaa-0000-0000-0000-000000000002","isFlagged":false,"isRequired":true,
            "uniqueName":"fox@contoso.example","vote":10},
           {"displayName":"[web]\\web Team","id":"9d3c8f6e-1a2b-4c5d-8e9f-0a1b2c3d4e5f","isContainer":true,
            "uniqueName":"vstfs:///Classification/TeamProject/5c0ee2a1\\web Team","vote":0},
           {"displayName":"Me Myself","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","isRequired":false,"uniqueName":"me@contoso.example","vote":-5}],
         "sourceRefName":"refs/heads/feature/128","status":"active","supportsIterations":true,
         "targetRefName":"refs/heads/main","title":"Checkout keeps the basket"}
        """;

    /// <summary><c>az repos pr work-item list --id 128</c>.</summary>
    public const string AzWorkItems = """
        [{"id":4211,"rev":7,"fields":{"System.Id":4211,"System.State":"Active","System.Title":"Totals round the wrong way","System.WorkItemType":"Bug"},
          "url":"https://dev.azure.com/contoso/_apis/wit/workItems/4211"}]
        """;

    /// <summary>The threads through <c>az devops invoke</c>: two open, one fixed, one won't fix, a system note and a deleted one.</summary>
    public const string AzThreads = """
        {"count":6,"value":[
          {"id":1,"status":"active","isDeleted":false,"comments":[{"id":1,"commentType":"text","content":"Why?"}]},
          {"id":2,"status":"pending","isDeleted":false,"comments":[{"id":1,"commentType":"text","content":"Later"}]},
          {"id":3,"status":"fixed","isDeleted":false,"comments":[{"id":1,"commentType":"text","content":"Done"}]},
          {"id":4,"status":"wontFix","isDeleted":false,"comments":[{"id":1,"commentType":"text","content":"No"}]},
          {"id":5,"isDeleted":false,"comments":[{"id":1,"commentType":"system","content":"Dana updated the pull request"}],"properties":{}},
          {"id":6,"status":"active","isDeleted":true,"comments":[{"id":1,"commentType":"text","content":"gone"}]}]}
        """;

    public static InboxItem GitHubPr() => new()
    {
        Section = InboxSection.ReviewRequested, Repo = "acme/app", Number = 7, Title = "Fix the parser", Author = "alice",
        HeadBranch = "fix/parser", BaseBranch = "main", UpdatedAt = "2026-12-05T10:00:00Z", HeadCommit = Head,
    };

    public static InboxItem AzurePr() => new()
    {
        Provider = InboxProvider.AzureDevOps, Section = InboxSection.ReviewRequested, Organization = "contoso", Project = "web", Repo = "shop",
        Number = 128, Title = "Checkout keeps the basket", Author = "Dana Diaz", HeadBranch = "feature/128", BaseBranch = "main",
    };
}

/// <summary>Issues &amp; PRs' details pane: both hosts' answers, the lines it shows, the description, the cache and the keys.</summary>
public class PullRequestDetailsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static ToolResult Ok(string stdout) => AzInboxJson.Ok(stdout);

    // ---- GitHub ---------------------------------------------------------------------------------------------------

    [Test]
    public async Task GitHubsAnswersGiveTheHeaderReviewersChecksIssuesAndThreads()
    {
        // Arrange
        var item = PrDetailsJson.GitHubPr();

        // Act
        var d = GitHubPullRequestDetails.From(item, Ok(PrDetailsJson.GhView), Ok(PrDetailsJson.GhConversation));

        // Assert
        await Assert.That(d.Error).IsNull();
        await Assert.That(d.HeadCommit).IsEqualTo(PrDetailsJson.Head);
        await Assert.That(d.Mergeable).IsEqualTo(CiMergeable.Conflicts);
        await Assert.That(d.AutoMerge).IsEqualTo("auto-merge on (squash) by alice");
        await Assert.That(d.Reviewers.Select(r => $"{r.Name} {r.Vote}{(r.You ? " you" : "")}{(r.Team ? " team" : "")}{(r.Requested ? " asked" : "")}")).IsEquivalentTo(
            ["bob Approved", "carol ChangesRequested", "Me Commented you asked", "dave None asked", "Core None team asked"], CollectionOrdering.Matching);
        await Assert.That(d.Checks.Select(c => $"{c.Name} {c.Mark}")).IsEquivalentTo(["build Pass", "test Fail", "sonarcloud Running"], CollectionOrdering.Matching);
        await Assert.That(d.Linked.Select(l => l.Reference)).IsEquivalentTo(["#12", "acme/lib#3"], CollectionOrdering.Matching);
        await Assert.That(d.Threads).IsEqualTo(new PrThreads(1, 2, 4));
        await Assert.That(d.Policies).IsFalse();
    }

    [Test]
    public async Task GitHubsCallsNameTheRepositoryAndPassTheNumberAsAVariable()
    {
        // Arrange
        var item = PrDetailsJson.GitHubPr();

        // Act
        var view = GitHubPullRequestDetails.ViewArgv(item);
        var conversation = GitHubPullRequestDetails.ConversationArgv(item);

        // Assert
        await Assert.That(view).IsEquivalentTo(["gh", "pr", "view", "7", "-R", "acme/app", "--json", GitHubPullRequestDetails.Fields], CollectionOrdering.Matching);
        await Assert.That(conversation[..3]).IsEquivalentTo(["gh", "api", "graphql"], CollectionOrdering.Matching);
        await Assert.That(conversation).Contains("owner=acme");
        await Assert.That(conversation).Contains("name=app");
        await Assert.That(conversation).Contains("number=7");
        await Assert.That(conversation[conversation.Length - 2]).IsEqualTo("-F");
    }

    [Test]
    public async Task WhenGhViewFailsTheThreadsStillShowAndTheFailureIsALine()
    {
        // Arrange
        var item = PrDetailsJson.GitHubPr();
        var signedOut = new ToolResult(4, "", "To get started with GitHub CLI, please run:  gh auth login", false, null);

        // Act
        var d = GitHubPullRequestDetails.From(item, signedOut, Ok(PrDetailsJson.GhConversation));
        var lines = PullRequestDetailsView.Lines(item, d, Now);

        // Assert
        await Assert.That(d.Error).IsEqualTo("couldn't load the pull request: gh isn't signed in (gh auth login)");
        await Assert.That(d.Title).IsEqualTo("Fix the parser");
        await Assert.That(lines.Any(l => l.Kind == CiLineKind.Row && l.Mark == CiMark.Fail && l.Text == d.Error)).IsTrue();
        await Assert.That(lines.Any(l => l.Text == "1 open thread · 2 resolved · 4 comments")).IsTrue();
        await Assert.That(lines.Any(l => l.Text.StartsWith("CHECKS", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task WhenTheThreadsCallFailsTheRestShowsWithoutYou()
    {
        // Arrange
        var item = PrDetailsJson.GitHubPr();

        // Act
        var d = GitHubPullRequestDetails.From(item, Ok(PrDetailsJson.GhView), new ToolResult(1, "", "HTTP 502: Bad Gateway", false, null));

        // Assert
        await Assert.That(d.Error).IsNull();
        await Assert.That(d.ThreadsError).IsEqualTo("couldn't load comment threads: gh: HTTP 502: Bad Gateway");
        await Assert.That(d.Reviewers.Any(r => r.You)).IsFalse();
        await Assert.That(d.Checks.Count).IsEqualTo(3);
    }

    // ---- Azure DevOps ---------------------------------------------------------------------------------------------

    private static AdoDetailsAnswers AzAnswers(ToolResult? policies = null) =>
        new(Ok(PrDetailsJson.AzShow), policies ?? Ok(AzInboxJson.PassedPolicies), Ok(PrDetailsJson.AzWorkItems), Ok(PrDetailsJson.AzThreads));

    [Test]
    public async Task AzureDevOpsAnswersGiveReviewersPoliciesWorkItemsAndThreads()
    {
        // Arrange
        var item = PrDetailsJson.AzurePr();

        // Act
        var d = AzureDevOpsPullRequestDetails.From(item, AzAnswers(), AzInboxJson.MyId);

        // Assert
        await Assert.That(d.Error).IsNull();
        await Assert.That(d.HeadCommit).IsEqualTo("abcdef0123456789abcdef0123456789abcdef01");
        await Assert.That(d.BaseBranch).IsEqualTo("main");
        await Assert.That(d.CreatedAt).IsEqualTo("2026-12-03T09:14:03Z");
        await Assert.That(d.AutoMerge).IsEqualTo("auto-complete on, set by Dana Diaz");
        await Assert.That(d.Mergeable).IsEqualTo(CiMergeable.Blocked);
        await Assert.That(d.Reviewers.Select(r => $"{r.Name} {r.Vote}{(r.Required ? " required" : "")}{(r.Team ? " team" : "")}{(r.You ? " you" : "")}")).IsEquivalentTo(
            ["Fox Mulder Approved required", "web Team None team", "Me Myself WaitingForAuthor you"], CollectionOrdering.Matching);
        await Assert.That(d.Policies).IsTrue();
        await Assert.That(d.Checks.Select(c => $"{c.Name} {c.Mark} {c.Detail}")).IsEquivalentTo(
            ["Build validation: shop-ci Pass ", "Required reviewers Waiting 1 of 2"], CollectionOrdering.Matching);
        await Assert.That(d.Linked).IsEquivalentTo([new PrLinked("Bug #4211", "Totals round the wrong way", "Active")], CollectionOrdering.Matching);
        await Assert.That(d.Threads).IsEqualTo(new PrThreads(2, 2));
    }

    [Test]
    public async Task AFailedPolicyListIsALineAndTheRestStillShows()
    {
        // Arrange
        var item = PrDetailsJson.AzurePr();
        var offline = new ToolResult(1, "", "ERROR: HTTPSConnectionPool(host='dev.azure.com'): Max retries exceeded", false, null);

        // Act
        var d = AzureDevOpsPullRequestDetails.From(item, AzAnswers(offline), AzInboxJson.MyId);
        var lines = PullRequestDetailsView.Lines(item, d, Now);

        // Assert
        await Assert.That(d.ChecksError).IsEqualTo("couldn't load policies: Azure DevOps can't be reached");
        await Assert.That(lines.Select(l => l.Text)).Contains("POLICIES");
        await Assert.That(lines.Select(l => l.Text)).Contains(d.ChecksError!);
        await Assert.That(lines.Select(l => l.Text)).Contains("Fox Mulder");
        await Assert.That(lines.Select(l => l.Text)).Contains("Bug #4211  Totals round the wrong way");
    }

    [Test]
    public async Task WhenPrShowFailsTheWorkItemsAndThreadsStillShow()
    {
        // Arrange
        var item = PrDetailsJson.AzurePr();
        var answers = AzAnswers() with { Show = new ToolResult(1, "", "ERROR: TF401180: The requested pull request was not found.", false, null) };

        // Act
        var d = AzureDevOpsPullRequestDetails.From(item, answers, AzInboxJson.MyId);

        // Assert
        await Assert.That(d.Error).IsEqualTo("couldn't load the pull request: az: TF401180: The requested pull request was not found.");
        await Assert.That(d.Title).IsEqualTo("Checkout keeps the basket");
        await Assert.That(d.Linked.Count).IsEqualTo(1);
        await Assert.That(d.Threads).IsEqualTo(new PrThreads(2, 2));
    }

    [Test]
    public async Task AzureDevOpsCallsRunSideBySideWithTheOrganizationAndAskWhoYouAreOnce()
    {
        // Arrange
        var az = new FakeAz();
        az.Overrides["repos pr show"] = Ok(PrDetailsJson.AzShow);
        az.Overrides["work-item list"] = Ok(PrDetailsJson.AzWorkItems);
        az.Overrides["pullRequestThreads"] = Ok(PrDetailsJson.AzThreads);
        var inbox = new AzureDevOpsInbox(az.Run, () => 0, () => true);
        var item = PrDetailsJson.AzurePr();

        // Act
        var first = AzureDevOpsPullRequestDetails.Load(inbox, item);
        int firstCalls = az.Calls.Count;
        AzureDevOpsPullRequestDetails.Load(inbox, item);
        var calls = az.Calls;

        // Assert
        await Assert.That(firstCalls).IsEqualTo(5); // show, policies, work items, threads, and who you are
        await Assert.That(calls.Count).IsEqualTo(9); // the second time without the connection data
        await Assert.That(calls.Count(c => c.Contains("connectionData"))).IsEqualTo(1);
        await Assert.That(calls.All(c => c.Contains("--org") && c.Contains("https://dev.azure.com/contoso") && c.Contains("--detect") && c.Contains("false"))).IsTrue();
        await Assert.That(first.Reviewers.Single(r => r.You).Name).IsEqualTo("Me Myself");
        var threads = calls.First(c => c.Contains("pullRequestThreads"));
        await Assert.That(threads).Contains("project=web");
        await Assert.That(threads).Contains("repositoryId=shop");
        await Assert.That(threads).Contains("pullRequestId=128");
        await Assert.That(threads).Contains("GET");
        await Assert.That(threads).Contains("7.1");
    }

    [Test]
    public async Task EachHostsVotesAreReadAsTheirOwnWords()
    {
        // Act
        PrVote[] github = [.. new[] { "approved", "CHANGES_REQUESTED", "COMMENTED", "DISMISSED", "PENDING", null }.Select(GitHubPullRequestDetails.Vote)];
        PrVote[] azure = [.. new int?[] { 10, 5, 0, -5, -10, null }.Select(AzureDevOpsPullRequestDetails.Vote)];

        // Assert
        await Assert.That(github).IsEquivalentTo([PrVote.Approved, PrVote.ChangesRequested, PrVote.Commented, PrVote.Dismissed, PrVote.None, PrVote.None],
            CollectionOrdering.Matching);
        await Assert.That(azure).IsEquivalentTo([PrVote.Approved, PrVote.ApprovedWithSuggestions, PrVote.None, PrVote.WaitingForAuthor, PrVote.Rejected, PrVote.None],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnswersThatArentJsonAreLinesThatSaySo()
    {
        // Arrange
        var garbage = Ok("<html>a proxy's login page</html>");

        // Act
        var gh = GitHubPullRequestDetails.Conversation(garbage);
        var workItems = AzureDevOpsPullRequestDetails.WorkItems(garbage, PrDetailsJson.AzurePr());
        var threads = AzureDevOpsPullRequestDetails.Threads(garbage);

        // Assert
        await Assert.That(gh.Threads).IsNull();
        await Assert.That(gh.Error).StartsWith("couldn't load comment threads: ");
        await Assert.That(workItems.Linked).IsEmpty();
        await Assert.That(workItems.Error).IsEqualTo("couldn't load linked work items: az's answer couldn't be read");
        await Assert.That(threads.Error).IsEqualTo("couldn't load comment threads: az's answer couldn't be read");
    }

    [Test]
    public async Task AzureDevOpsDetailsOfAnItemWithoutItsProjectAreALineWithoutCallingAz()
    {
        // Arrange
        var az = new FakeAz();
        var inbox = new AzureDevOpsInbox(az.Run, () => 0, () => true);
        var item = PrDetailsJson.AzurePr();
        item.Project = null;

        // Act
        var d = AzureDevOpsPullRequestDetails.Load(inbox, item);

        // Assert
        await Assert.That(d.Error).IsEqualTo("couldn't load the pull request: it isn't an Azure DevOps pull request");
        await Assert.That(d.Title).IsEqualTo("Checkout keeps the basket");
        await Assert.That(az.Calls).IsEmpty();
    }

    // ---- The lines ------------------------------------------------------------------------------------------------

    [Test]
    public async Task EveryVoteHasItsWordsAndMark()
    {
        // Arrange
        PrReviewer[] reviewers =
        [
            new("a", PrVote.Dismissed), new("b", PrVote.Declined), new("c", PrVote.Commented), new("d", PrVote.Commented, Requested: true),
            new("e", PrVote.None), new("f", PrVote.ApprovedWithSuggestions),
        ];

        // Act
        var lines = reviewers.Select(PullRequestDetailsView.ReviewerLine).Select(l => $"{l.Text}: {l.Right} {l.Mark}").ToList();

        // Assert
        await Assert.That(lines).IsEquivalentTo(
        [
            "a: dismissed Skipped", "b: declined Skipped", "c: commented Queued", "d: commented, asked again Queued", "e: no vote yet Queued",
            "f: approved with suggestions Pass",
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ABlockedOrUnknownMergeSaysWhy()
    {
        // Arrange
        var blocked = new PullRequestDetails { Title = "t", Mergeable = CiMergeable.Blocked, BlockedBy = "2 approvals required" };
        var blockedWhyUnknown = blocked with { BlockedBy = null };
        var unknown = new PullRequestDetails { Title = "t" };

        // Act
        string[] said = [.. new[] { blocked, blockedWhyUnknown, unknown }.Select(PullRequestDetailsView.MergeLine).Select(l => $"{l.Text} {l.Mark}")];

        // Assert
        await Assert.That(said).IsEquivalentTo(
            ["blocked: 2 approvals required Waiting", "blocked: not mergeable yet Waiting", "mergeability not known yet Queued"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReviewersShowTheirVoteRequiredTeamAndYouRequiredFirst()
    {
        // Arrange
        var d = new PullRequestDetails
        {
            Title = "t",
            Reviewers =
            [
                new PrReviewer("Team A", PrVote.None, Team: true),
                new PrReviewer("Me", PrVote.Rejected, You: true),
                new PrReviewer("Fox", PrVote.ApprovedWithSuggestions, Required: true),
            ],
        };

        // Act
        var rows = PullRequestDetailsView.Lines(PrDetailsJson.AzurePr(), d, Now).SkipWhile(l => l.Text != "REVIEWERS").Skip(1).Take(3).ToList();

        // Assert
        await Assert.That(rows.Select(r => $"{r.Text} | {r.Right} | {r.Mark}")).IsEquivalentTo(
            ["Fox | approved with suggestions · required | Pass", "Team A | no vote yet · team | Queued", "Me (you) | rejected | Fail"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ChecksShowFailingFirstWithTheirCountsInTheHeading()
    {
        // Arrange
        var d = GitHubPullRequestDetails.From(PrDetailsJson.GitHubPr(), Ok(PrDetailsJson.GhView), Ok(PrDetailsJson.GhConversation));

        // Act
        var lines = PullRequestDetailsView.Lines(PrDetailsJson.GitHubPr(), d, Now);
        int heading = lines.FindIndex(l => l.Kind == CiLineKind.Header && l.Text.StartsWith("CHECKS", StringComparison.Ordinal));

        // Assert
        await Assert.That(lines[heading].Text).IsEqualTo("CHECKS · 1 FAILED, 1 RUNNING, 1 PASSED");
        await Assert.That(lines.Skip(heading + 1).Take(3).Select(l => l.Text)).IsEquivalentTo(["test", "sonarcloud", "build"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheHeaderSaysWhereWhenAndWhetherItMerges()
    {
        // Arrange
        var item = PrDetailsJson.GitHubPr();
        var d = GitHubPullRequestDetails.From(item, Ok(PrDetailsJson.GhView), Ok(PrDetailsJson.GhConversation));

        // Act
        var head = PullRequestDetailsView.Lines(item, d, Now).Take(5).Select(l => l.Text).ToList();

        // Assert
        await Assert.That(head).IsEquivalentTo(
            ["Fix the parser", "acme/app #7 · alice · fix/parser → main", "opened 4d ago · updated 2h ago", "conflicts with main", "auto-merge on (squash) by alice"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task WhileLoadingThePaneShowsWhatTheListKnows()
    {
        // Arrange
        var item = PrDetailsJson.GitHubPr();

        // Act
        var lines = PullRequestDetailsView.Lines(item, null, Now);

        // Assert
        await Assert.That(lines.Select(l => l.Text)).IsEquivalentTo(["Fix the parser", "acme/app #7 · alice · fix/parser → main", "loading…"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThreadsAreCountedInWords()
    {
        // Arrange
        PrThreads[] threads = [new(2, 5, 3), new(1, 0), new(0, 0)];

        // Act
        var texts = threads.Select(PullRequestDetailsView.ThreadsText).ToList();

        // Assert
        await Assert.That(texts).IsEquivalentTo(["2 open threads · 5 resolved · 3 comments", "1 open thread", "no comments"], CollectionOrdering.Matching);
    }

    // ---- The description ------------------------------------------------------------------------------------------

    [Test]
    public async Task TheDescriptionLosesControlCharactersCommentsImagesAndTags()
    {
        // Arrange
        string body = "Fixes it.\r\n\r\n<!-- template\nhint -->\r\n![shot](https://x/y.png) and ![](https://x/z.png)\r\n<img src=\"a.png\" alt=\"x\">\r\n" +
            "<details><summary>More</summary>\u001b[31mred\u001b[0m\u0007 ‮evil‬</details>\r\n\r\n\r\n\r\n- a < b > c\r\n\tcode";

        // Act
        string text = PullRequestDetailsView.Sanitize(body);

        // Assert
        await Assert.That(text).IsEqualTo("Fixes it.\n\n[image: shot] and [image]\n[image]\nMorered evil\n\n- a < b > c\n    code");
    }

    [Test]
    public async Task TheDescriptionIsCutWhenItIsVeryLong()
    {
        // Arrange
        string body = new('x', PullRequestDetailsView.MaxDescriptionChars + 50);

        // Act
        string text = PullRequestDetailsView.Sanitize(body);

        // Assert
        await Assert.That(text.Length).IsEqualTo(PullRequestDetailsView.MaxDescriptionChars + 1);
        await Assert.That(text).EndsWith("…");
    }

    [Test]
    public async Task LinesWrapAtWordsKeepTheirIndentAndBreakLongWords()
    {
        // Arrange: one unit per character
        static float Measure(string s) => s.Length;

        // Act
        var words = PullRequestDetailsView.WrapText("the quick brown fox jumps", Measure, 10);
        var indented = PullRequestDetailsView.WrapText("  - one two three", Measure, 10);
        var longWord = PullRequestDetailsView.WrapText("abcdefghijklmnopqrstuvwxyz", Measure, 10);
        var empty = PullRequestDetailsView.WrapText("", Measure, 10);

        // Assert
        await Assert.That(words).IsEquivalentTo(["the quick", "brown fox", "jumps"], CollectionOrdering.Matching);
        await Assert.That(indented).IsEquivalentTo(["  - one", "  two", "  three"], CollectionOrdering.Matching);
        await Assert.That(longWord).IsEquivalentTo(["abcdefghij", "klmnopqrst", "uvwxyz"], CollectionOrdering.Matching);
        await Assert.That(empty).IsEquivalentTo([""], CollectionOrdering.Matching);
    }

    [Test]
    public async Task WrappingSplitsTheTitleAndTheDescriptionOnly()
    {
        // Arrange
        List<CiLine> lines =
        [
            new(CiLineKind.Title, "a long title here"),
            new(CiLineKind.Sub, "a long sub line stays"),
            new(CiLineKind.Body, "body text that wraps"),
        ];

        // Act
        var wrapped = PullRequestDetailsView.Wrap(lines, (s, _) => s.Length, 10);

        // Assert
        await Assert.That(wrapped.Select(l => $"{l.Kind}:{l.Text}")).IsEquivalentTo(
            ["Title:a long", "Title:title here", "Sub:a long sub line stays", "Body:body text", "Body:that wraps"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheDescriptionIsTheLastPartOneLinePerLine()
    {
        // Arrange
        var item = PrDetailsJson.AzurePr();
        var d = AzureDevOpsPullRequestDetails.From(item, AzAnswers(), AzInboxJson.MyId);

        // Act
        var body = PullRequestDetailsView.Lines(item, d, Now).SkipWhile(l => l.Text != "DESCRIPTION").Skip(1).Select(l => $"{l.Kind}:{l.Text}").ToList();

        // Assert
        await Assert.That(body).IsEquivalentTo(["Body:Keeps the basket", "Body:", "Body:- [x] tests", "Body:    indented"], CollectionOrdering.Matching);
    }

    // ---- The cache ------------------------------------------------------------------------------------------------

    [Test]
    public async Task DetailsAreCachedByHeadCommitAndDroppedOnRefresh()
    {
        // Arrange
        int calls = 0;
        var gh = new GitHubInbox(argv =>
        {
            Interlocked.Increment(ref calls);
            return argv[1] == "pr" ? Ok(PrDetailsJson.GhView) : Ok(PrDetailsJson.GhConversation);
        }, () => 0, () => true);
        var loader = new PullRequestDetailsLoader(new InboxProviders(gh, new AzureDevOpsInbox(new FakeAz().Run, () => 0, () => true)));
        var item = PrDetailsJson.GitHubPr();
        loader.Load(item);

        // Act
        var sameHead = loader.Cached(item);
        var moved = PrDetailsJson.GitHubPr();
        moved.HeadCommit = "fedcba9876543210fedcba9876543210fedcba98";
        var newHead = loader.Cached(moved);
        var unknownHead = PrDetailsJson.GitHubPr();
        unknownHead.HeadCommit = null;
        var noHead = loader.Cached(unknownHead);
        loader.Drop(item);
        var dropped = loader.Cached(item);

        // Assert
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(sameHead).IsNotNull();
        await Assert.That(newHead).IsNull();
        await Assert.That(noHead).IsNotNull();
        await Assert.That(dropped).IsNull();
    }

    [Test]
    public async Task DetailsWhosePullRequestDidntComeAreNotCached()
    {
        // Arrange
        var gh = new GitHubInbox(_ => new ToolResult(1, "", "gh: Could not resolve to a PullRequest", false, null), () => 0, () => true);
        var loader = new PullRequestDetailsLoader(new InboxProviders(gh));
        var item = PrDetailsJson.GitHubPr();

        // Act
        var d = loader.Load(item);

        // Assert
        await Assert.That(d.Error).IsNotNull();
        await Assert.That(loader.Cached(item)).IsNull();
    }

    // ---- Layout ---------------------------------------------------------------------------------------------------

    [Test]
    public async Task DetailsSitBesideTheListInAWideWindowAndReplaceItInANarrowOne()
    {
        // Arrange
        var th = new Theme();
        var overlay = new InboxOverlay();
        overlay.Open(th, 0);
        overlay.Show(new InboxReport { Repos = ["acme/app"], Items = [PrDetailsJson.GitHubPr()] });
        var listOnly = overlay.Layout(th, new RectF(0, 0, 2400, 1200));
        overlay.HandleKey(Sdl.K_RIGHT, 0, 0);

        // Act
        var wide = overlay.Layout(th, new RectF(0, 0, 2400, 1200));
        var narrow = overlay.Layout(th, new RectF(0, 0, 1200, 900));

        // Assert
        await Assert.That(InboxOverlay.IsWide(2400, th)).IsTrue();
        await Assert.That(InboxOverlay.IsWide(1200, th)).IsFalse();
        await Assert.That(listOnly).IsEqualTo(new InboxOverlay.OverlayLayout(th.UiPx * InboxOverlay.ListEms, 0, true));
        await Assert.That(wide).IsEqualTo(new InboxOverlay.OverlayLayout(th.UiPx * InboxOverlay.ListEms, th.UiPx * InboxOverlay.DetailsEms, true));
        await Assert.That(narrow.ShowsList).IsFalse();
        await Assert.That(narrow.DetailsW).IsEqualTo(th.UiPx * InboxOverlay.ListEms);
    }

    // ---- Keys -----------------------------------------------------------------------------------------------------

    private sealed class Keys
    {
        public readonly InboxOverlay Overlay = new();
        public readonly List<string> Calls = [];

        public Keys()
        {
            Overlay.OpenDetails = i => Calls.Add($"details #{i.Number}");
            Overlay.RefreshDetails = i => Calls.Add($"refresh #{i.Number}");
            Overlay.Activate = i => Calls.Add($"open #{i.Number}");
            Overlay.Browse = i => Calls.Add($"browse #{i.Number}");
            Overlay.Refresh = () => Calls.Add("refresh list");
            Overlay.Open(new Theme(), 0);
            Overlay.Show(new InboxReport { Repos = ["acme/app", "acme/lib"], Items = GitHubInbox.Parse(GitHubInboxTests.Answer)! });
        }

        public void Key(uint key) => Overlay.HandleKey(key, 0, 0);
    }

    [Test]
    public async Task RightOrSpaceOnAPullRequestOpenItsDetailsAndLeftOrEscGoBackToTheSameRow()
    {
        // Arrange
        var k = new Keys();

        // Act
        k.Key(Sdl.K_RIGHT);
        bool byRight = k.Overlay.DetailsOpen;
        k.Key(Sdl.K_LEFT);
        bool backByLeft = !k.Overlay.DetailsOpen;
        k.Key(Sdl.K_SPACE);
        bool bySpace = k.Overlay.DetailsOpen;
        k.Key(Sdl.K_ESCAPE);

        // Assert
        await Assert.That(byRight).IsTrue();
        await Assert.That(backByLeft).IsTrue();
        await Assert.That(bySpace).IsTrue();
        await Assert.That(k.Overlay.DetailsOpen).IsFalse();
        await Assert.That(k.Overlay.IsOpen).IsTrue();
        await Assert.That(k.Overlay.Selected?.Number).IsEqualTo(7);
        await Assert.That(k.Calls).IsEquivalentTo(["details #7", "details #7"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task OnAnIssueRightOpensNoDetails()
    {
        // Arrange
        var k = new Keys();
        for (int i = 0; i < 20 && k.Overlay.Selected?.Number != 12; i++) k.Key(Sdl.K_DOWN);

        // Act
        k.Key(Sdl.K_RIGHT);

        // Assert
        await Assert.That(k.Overlay.Selected?.Number).IsEqualTo(12);
        await Assert.That(k.Overlay.DetailsOpen).IsFalse();
        await Assert.That(k.Calls).IsEmpty();
    }

    [Test]
    public async Task InTheDetailsEnterReviewsOBrowsesRRefreshesAndArrowsScroll()
    {
        // Arrange
        var k = new Keys();
        k.Key(Sdl.K_RIGHT);

        // Act
        k.Key(Sdl.K_DOWN);
        k.Key(Sdl.K_DOWN);
        k.Key(Sdl.K_UP);
        int scrolled = k.Overlay.DetailsScroll;
        k.Key(Sdl.K_HOME);
        int home = k.Overlay.DetailsScroll;
        k.Key('o');
        k.Key('r');
        k.Key('/');
        k.Overlay.HandleText("/abc");
        k.Key(Sdl.K_RETURN);

        // Assert
        await Assert.That(scrolled).IsEqualTo(1);
        await Assert.That(home).IsEqualTo(0);
        await Assert.That(k.Overlay.Filtering).IsFalse();
        await Assert.That(k.Overlay.Filter).IsEqualTo("");
        await Assert.That(k.Calls).IsEquivalentTo(["details #7", "browse #7", "refresh #7", "open #7"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task InTheDetailsJKPagesAndTheWheelScrollAndNothingGoesAboveTheTop()
    {
        // Arrange: before the pane is drawn a page is one line.
        var k = new Keys();
        k.Key(Sdl.K_RIGHT);
        var seen = new List<int>();
        void Note() => seen.Add(k.Overlay.DetailsScroll);

        // Act
        k.Key('j'); Note();
        k.Key(Sdl.K_PAGEDOWN); Note();
        k.Key(Sdl.K_SPACE); Note();
        k.Key('k'); Note();
        k.Key(Sdl.K_PAGEUP); Note();
        k.Overlay.HandleWheel(-2, 0); Note(); // two notches down: three lines each
        k.Overlay.HandleWheel(1, 0); Note();
        k.Key(Sdl.K_HOME); Note();
        k.Key(Sdl.K_UP); Note();
        k.Key(Sdl.K_END);
        bool endScrolled = k.Overlay.DetailsScroll > 0;

        // Assert
        await Assert.That(seen).IsEquivalentTo([1, 2, 3, 2, 1, 7, 4, 0, 0], CollectionOrdering.Matching);
        await Assert.That(endScrolled).IsTrue();
        await Assert.That(k.Overlay.Selected?.Number).IsEqualTo(7); // the wheel scrolled the pane, not the list
    }

    [Test]
    public async Task InTheDetailsLettersWithCtrlOrAltDoNothingAndNoTextReachesTheFilter()
    {
        // Arrange
        var k = new Keys();
        k.Key(Sdl.K_RIGHT);

        // Act
        bool ctrlTaken = k.Overlay.HandleKey('o', Sdl.KMOD_CTRL, 0);
        bool altTaken = k.Overlay.HandleKey('r', Sdl.KMOD_LALT, 0);
        k.Key('x');

        // Assert
        await Assert.That(ctrlTaken && altTaken).IsTrue();
        await Assert.That(k.Calls).IsEquivalentTo(["details #7"], CollectionOrdering.Matching);
        await Assert.That(k.Overlay.Filter).IsEqualTo("");
        await Assert.That(k.Overlay.DetailsOpen).IsTrue();
    }

    [Test]
    public async Task AnAnswerAfterGoingBackToTheListIsNotShown()
    {
        // Arrange
        var k = new Keys();
        k.Key(Sdl.K_RIGHT);
        k.Key(Sdl.K_ESCAPE);

        // Act
        k.Overlay.ShowDetails(PrDetailsJson.GitHubPr(), new PullRequestDetails { Title = "late" }, loading: false);

        // Assert
        await Assert.That(k.Overlay.DetailsOpen).IsFalse();
        await Assert.That(k.Overlay.Details).IsNull();
        await Assert.That(k.Overlay.DetailLines).IsEmpty();
    }

    [Test]
    public async Task WhileItFetchesAgainTheDetailsShownStay()
    {
        // Arrange
        var k = new Keys();
        k.Key(Sdl.K_RIGHT);
        k.Overlay.ShowDetails(PrDetailsJson.GitHubPr(), new PullRequestDetails { Title = "first" }, loading: false);

        // Act
        k.Key('r');
        k.Overlay.ShowDetails(PrDetailsJson.GitHubPr(), null, loading: true);

        // Assert
        await Assert.That(k.Overlay.DetailsLoading).IsTrue();
        await Assert.That(k.Overlay.Details?.Title).IsEqualTo("first");
        await Assert.That(k.Overlay.DetailLines.Select(l => l.Text)).Contains("first");
    }

    [Test]
    public async Task AnAnswerForAnotherPullRequestIsNotShown()
    {
        // Arrange
        var k = new Keys();
        k.Key(Sdl.K_RIGHT);
        var other = PrDetailsJson.GitHubPr();
        other.Number = 46;

        // Act
        k.Overlay.ShowDetails(other, new PullRequestDetails { Title = "other" }, loading: false);
        var stillLoading = k.Overlay.Details;
        k.Overlay.ShowDetails(PrDetailsJson.GitHubPr(), new PullRequestDetails { Title = "mine" }, loading: false);

        // Assert
        await Assert.That(stillLoading).IsNull();
        await Assert.That(k.Overlay.Details?.Title).IsEqualTo("mine");
    }
}
