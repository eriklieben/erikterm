using System.Text.Json;
using ErikTerm.App.Host;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>Issues &amp; PRs' groups: the bot branch patterns, the title fold, your own vote, which group wins, and what the CLI gets.</summary>
public class InboxGroupsTests
{
    private const string MyId = AzInboxJson.MyId;

    private static InboxItem Pr(int number, string section = InboxSection.ReviewRequested, string repo = "acme/app", string? branch = null,
        string? vote = null, bool draft = false, string? author = "alice", string title = "Change", int hoursAgo = 1) => new()
    {
        Section = section, Repo = repo, Number = number, HeadBranch = branch, MyVote = vote, IsDraft = draft, Author = author, Title = title,
        UpdatedAt = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero).AddHours(-hoursAgo).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
    };

    private static InboxItem AzurePr(int number, string org, string project, string repo) => new()
    {
        Provider = InboxProvider.AzureDevOps, Section = InboxSection.ReviewRequested, Organization = org, Project = project, Repo = repo, Number = number,
    };

    private static readonly string[] Bots = ["renovate/*", "dependabot/**"];

    // ---- Branch patterns ----------------------------------------------------------------------------------------

    [Test]
    [Arguments("renovate/*", "renovate/react-19.x", true)]
    [Arguments("renovate/*", "renovate/npm/react", false)]
    [Arguments("renovate/*", "renovate", false)]
    [Arguments("dependabot/**", "dependabot/npm_and_yarn/lodash-4.17.21", true)]
    [Arguments("dependabot/**", "dependabot/nuget/x", true)]
    [Arguments("**/bump-*", "a/b/bump-deps", true)]
    [Arguments("**/bump-*", "bump-deps", true)]
    [Arguments("ai-agent/*", "ai-agent/fix-login", true)]
    [Arguments("ai-agent/*", "feature/ai-agent", false)]
    [Arguments("release-*-rc", "release-1.2-rc", true)]
    [Arguments("release-*-rc", "release-1.2", false)]
    [Arguments("main", "main", true)]
    [Arguments("main", "Main", false)]
    public async Task BranchPatternsMatchBySegment(string pattern, string branch, bool expected)
    {
        // Act
        bool matches = BranchGlob.Matches(pattern, branch);

        // Assert
        await Assert.That(matches).IsEqualTo(expected);
    }

    [Test]
    [Arguments("renovate/*", null)]
    [Arguments("", "is empty")]
    [Arguments("refs/heads/renovate/*", "starts with refs/ (write the branch without refs/heads/)")]
    [Arguments("bots/a b", "has a character a branch can't have")]
    [Arguments("bots/[ab]", "has a character a branch can't have")]
    [Arguments("/bots", "has an empty path segment")]
    [Arguments("bots//x", "has an empty path segment")]
    [Arguments("bots/**x", "uses ** inside a segment (** stands alone between slashes)")]
    public async Task ABranchPatternSaysWhatIsWrongWithIt(string pattern, string? problem)
    {
        // Act
        string? found = BranchGlob.Problem(pattern);

        // Assert
        await Assert.That(found).IsEqualTo(problem);
    }

    [Test]
    public async Task TheBotBranchSettingDefaultsToTheDependencyBotsAndReportsBadPatterns()
    {
        // Act
        var none = SettingsLoader.Parse("").Settings;
        var result = SettingsLoader.Parse("inbox_bot_branches = [\"renovate/*\", \" ai-agent/* \", \"refs/heads/x\", \"\"]");
        var off = SettingsLoader.Parse("inbox_bot_branches = []").Settings;

        // Assert
        await Assert.That(none.InboxBotBranches).IsEquivalentTo(["renovate/**", "dependabot/**"], CollectionOrdering.Matching);
        await Assert.That(result.Settings.InboxBotBranches).IsEquivalentTo(["renovate/*", "ai-agent/*"], CollectionOrdering.Matching);
        await Assert.That(result.Diagnostics.Count(d => d.Contains("inbox_bot_branches"))).IsEqualTo(2);
        await Assert.That(off.InboxBotBranches).IsEmpty();
    }

    // ---- The title fold -----------------------------------------------------------------------------------------

    [Test]
    [Arguments("Update dependency react to v19.1.0", "Update dependency react to")]
    [Arguments("chore(deps): bump lodash from 4.17.20 to 4.17.21", "chore(deps): bump lodash from to")]
    [Arguments("Update typescript-eslint monorepo to ^7.2.0", "Update typescript-eslint monorepo to")]
    [Arguments("Bump actions/checkout from v3 to v4", "Bump actions/checkout from to")]
    [Arguments("Update node to 2.x (major)", "Update node to (major)")]
    [Arguments("Pin 1.0.0-beta.1 of utf8 for s3", "Pin of utf8 for s3")]
    public async Task VersionNumbersLeaveTheTitle(string title, string expected)
    {
        // Act
        string plain = InboxGrouping.Unversioned(title);

        // Assert
        await Assert.That(plain).IsEqualTo(expected);
    }

    [Test]
    public async Task TheSameUpdateByTheSameAuthorFolds()
    {
        // Arrange
        InboxItem[] items =
        [
            Pr(1, repo: "acme/app", author: "renovate[bot]", title: "Update dependency vite to v6.0.2"),
            Pr(2, repo: "acme/lib", author: "renovate[bot]", title: "Update dependency vite to v6.0.1"),
            Pr(3, repo: "acme/web", author: "someone", title: "Update dependency vite to v6.0.1"),
            Pr(4, repo: "acme/web", author: "Renovate[bot]", title: "update dependency VITE to v5"),
            Pr(5, repo: "acme/app", author: "renovate[bot]", title: "Update dependency react to v19"),
        ];

        // Act
        var folds = InboxGrouping.Folds(items).Select(f => string.Join(",", f.Select(i => i.Number))).ToList();

        // Assert
        await Assert.That(folds).IsEquivalentTo(["1,2,4", "3", "5"], CollectionOrdering.Matching);
    }

    // ---- Your own vote ------------------------------------------------------------------------------------------

    [Test]
    [Arguments(10, InboxVote.Approved)]
    [Arguments(5, InboxVote.Approved)]
    [Arguments(0, null)]
    [Arguments(-5, InboxVote.WaitingForAuthor)]
    [Arguments(-10, InboxVote.Rejected)]
    public async Task AnAzureVoteIsMineOnlyByMyId(int vote, string? expected)
    {
        // Arrange: another reviewer approved; my vote is the one that counts
        List<AdoInboxReviewer> reviewers =
        [
            new() { DisplayName = "Bo", Id = "6b1e2c3d-0000-0000-0000-000000000001", Vote = 10 },
            new() { DisplayName = "Me Myself", Id = MyId.ToUpperInvariant(), Vote = vote },
        ];

        // Act
        string? mine = AzureDevOpsInbox.MyVote(reviewers, MyId);

        // Assert
        await Assert.That(mine).IsEqualTo(expected);
    }

    [Test]
    public async Task WithoutMeAmongTheReviewersOrMyIdThereIsNoVote()
    {
        // Arrange
        List<AdoInboxReviewer> others = [new() { DisplayName = "Bo", Id = "6b1e2c3d-0000-0000-0000-000000000001", Vote = 10 }];
        List<AdoInboxReviewer> me = [new() { DisplayName = "Me Myself", Id = MyId, Vote = 10 }];

        // Act
        string?[] votes = [AzureDevOpsInbox.MyVote(others, MyId), AzureDevOpsInbox.MyVote(me, "me"), AzureDevOpsInbox.MyVote(null, MyId)];

        // Assert
        await Assert.That(votes.All(v => v is null)).IsTrue();
    }

    [Test]
    public async Task AzureReviewRequestsCarryMyVoteButNotTheOthers()
    {
        // Arrange
        var az = new FakeAz();

        // Act
        var items = new AzureDevOpsInbox(az.Run, () => 0, () => true)
            .Load(InboxScope.Empty.WithAzureDevOps([], [new InboxAzureDevOpsSettings("contoso", "web", "web Team")]), force: true).Items;

        // Assert: 127 has Bo's approval and my "waiting for author"; 131 my 0; 128 is mine, approved by Ann
        await Assert.That(items.Single(i => i.Number == 127).MyVote).IsEqualTo(InboxVote.WaitingForAuthor);
        await Assert.That(items.Single(i => i.Number == 131).MyVote).IsNull();
        await Assert.That(items.Single(i => i.Number == 128).MyVote).IsNull();
        await Assert.That(items.Single(i => i.Number == 128).ReviewDecision).IsEqualTo(InboxVote.Approved);
    }

    [Test]
    [Arguments("APPROVED", InboxVote.Approved)]
    [Arguments("CHANGES_REQUESTED", InboxVote.ChangesRequested)]
    [Arguments("COMMENTED", null)]
    [Arguments("DISMISSED", null)]
    [Arguments("PENDING", null)]
    [Arguments(null, null)]
    public async Task MyLatestGitHubReviewIsMyVote(string? state, string? expected)
    {
        // Act
        string? vote = GitHubInbox.MyReview(state);

        // Assert
        await Assert.That(vote).IsEqualTo(expected);
    }

    [Test]
    public async Task GitHubsAnswerGivesMyLatestReviewAndTheQueryAsksForIt()
    {
        // Arrange
        const string answer = """
            {"data":{"r0":{"nodes":[
              {"number":3,"title":"x","url":"https://github.com/acme/app/pull/3","updatedAt":"2026-12-05T10:00:00Z","headRefName":"b",
               "reviewDecision":"APPROVED","viewerLatestReview":{"state":"APPROVED"},"author":{"login":"bob"},"repository":{"nameWithOwner":"acme/app"}},
              {"number":4,"title":"y","url":"https://github.com/acme/app/pull/4","updatedAt":"2026-12-05T10:00:00Z","headRefName":"c",
               "reviewDecision":"APPROVED","viewerLatestReview":null,"author":{"login":"bob"},"repository":{"nameWithOwner":"acme/app"}}]}}}
            """;

        // Act
        var items = GitHubInbox.Parse(answer)!;
        string query = GitHubInbox.Arguments(["acme/app"])[4];

        // Assert
        await Assert.That(items.Single(i => i.Number == 3).MyVote).IsEqualTo(InboxVote.Approved);
        await Assert.That(items.Single(i => i.Number == 4).MyVote).IsNull();
        await Assert.That(query).Contains("viewerLatestReview{state}");
    }

    [Test]
    public async Task ARowSaysWhoseVoteItIs()
    {
        // Arrange
        var mine = Pr(1, vote: InboxVote.Approved);
        var others = Pr(2);
        others.ReviewDecision = InboxVote.Approved;
        var myOwn = Pr(3, section: InboxSection.MyPullRequest);
        myOwn.ReviewDecision = InboxVote.Approved;

        // Act
        string?[] words = [InboxText.VoteText(mine), InboxText.VoteText(others), InboxText.VoteText(myOwn), InboxText.VoteText(Pr(4))];

        // Assert
        await Assert.That(words).IsEquivalentTo(["approved", "others: approved", "approved", null], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAzurePullRequestsAgeIsSinceItOpened()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var pr = AzurePr(1, "contoso", "web", "shop");
        pr.UpdatedAt = "2026-12-10T12:00:00Z";
        var gh = Pr(2, hoursAgo: 48);

        // Act
        string[] ages = [InboxText.AgeText(pr, now), InboxText.AgeText(gh, now)];

        // Assert
        await Assert.That(ages).IsEquivalentTo(["opened 2d", "2d"], CollectionOrdering.Matching);
    }

    // ---- Which group --------------------------------------------------------------------------------------------

    [Test]
    public async Task EveryPullRequestGoesToOneGroupByVote()
    {
        // Arrange
        var grouping = new InboxGrouping(null, Bots);
        var mineDraft = Pr(6, section: InboxSection.MyPullRequest, draft: true);
        var issue = new InboxItem { Section = InboxSection.AssignedIssue, Repo = "acme/app", Number = 8 };

        // Act
        string[] groups =
        [
            grouping.GroupOf(Pr(1)), grouping.GroupOf(Pr(2, vote: InboxVote.Approved)), grouping.GroupOf(Pr(3, vote: InboxVote.WaitingForAuthor)),
            grouping.GroupOf(Pr(4, vote: InboxVote.Rejected)), grouping.GroupOf(Pr(5, vote: InboxVote.ChangesRequested)), grouping.GroupOf(Pr(9, draft: true)),
            grouping.GroupOf(mineDraft), grouping.GroupOf(Pr(7, section: InboxSection.MyPullRequest)), grouping.GroupOf(issue),
        ];

        // Assert
        await Assert.That(groups).IsEquivalentTo(
        [
            InboxGroup.NeedsMyVote, InboxGroup.ApprovedByMe, InboxGroup.WaitingForAuthor, InboxGroup.WaitingForAuthor, InboxGroup.WaitingForAuthor,
            InboxGroup.Drafts, InboxGroup.Drafts, InboxGroup.MyPullRequests, InboxGroup.WorkItems,
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ATeamsReviewRequestWithoutMyVoteNeedsMyVote()
    {
        // Arrange
        var team = Pr(1);
        team.Team = true;

        // Act
        string group = new InboxGrouping(null, Bots).GroupOf(team);

        // Assert
        await Assert.That(group).IsEqualTo(InboxGroup.NeedsMyVote);
    }

    [Test]
    public async Task ThisRepositoryWinsThenBotsThenTheVote()
    {
        // Arrange
        var grouping = new InboxGrouping(InboxHere.GitHub("ACME/app"), Bots);
        var hereBot = Pr(1, branch: "renovate/vite");
        var elsewhereBot = Pr(2, repo: "acme/lib", branch: "renovate/vite", vote: InboxVote.Approved);
        var mineBot = Pr(3, section: InboxSection.MyPullRequest, repo: "acme/lib", branch: "dependabot/npm/x");
        var approved = Pr(4, repo: "acme/lib", vote: InboxVote.Approved);
        var hereIssue = new InboxItem { Section = InboxSection.AssignedIssue, Repo = "acme/app", Number = 5 };

        // Act
        string[] groups = [grouping.GroupOf(hereBot), grouping.GroupOf(elsewhereBot), grouping.GroupOf(mineBot), grouping.GroupOf(approved), grouping.GroupOf(hereIssue)];

        // Assert
        await Assert.That(groups).IsEquivalentTo(
            [InboxGroup.ThisRepository, InboxGroup.BotUpdates, InboxGroup.BotUpdates, InboxGroup.ApprovedByMe, InboxGroup.WorkItems], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAzureRepositoryIsHereByOrganizationProjectAndName()
    {
        // Arrange
        var here = InboxHere.AzureDevOps("Contoso", "web", "Shop");

        // Act
        bool[] holds =
        [
            here.Holds(AzurePr(1, "contoso", "WEB", "shop")), here.Holds(AzurePr(2, "contoso", "mobile", "shop")),
            here.Holds(AzurePr(3, "fabrikam", "web", "shop")), here.Holds(Pr(4, repo: "shop")),
        ];

        // Assert
        await Assert.That(holds).IsEquivalentTo([true, false, false, false], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AssignCopiesInGroupOrderNewestFirst()
    {
        // Arrange
        var old = Pr(1, hoursAgo: 9);
        var newer = Pr(2, hoursAgo: 1);
        var bot = Pr(3, branch: "renovate/x", hoursAgo: 5);
        var mine = Pr(4, section: InboxSection.MyPullRequest, hoursAgo: 0);

        // Act
        var assigned = new InboxGrouping(null, Bots).Assign([mine, old, bot, newer]);

        // Assert
        await Assert.That(assigned.Select(i => $"{i.Group} #{i.Number}")).IsEquivalentTo(
            ["needs_my_vote #2", "needs_my_vote #1", "bot_updates #3", "my_pull_requests #4"], CollectionOrdering.Matching);
        await Assert.That(assigned.Single(i => i.Number == 3).Bot).IsTrue();
        await Assert.That(old.Group).IsNull(); // the report's own item is shared: it stays as it was
        await Assert.That(bot.Bot).IsFalse();
    }

    [Test]
    public async Task OnlyTheBotGroupFolds()
    {
        // Arrange: the same title in two groups
        var assigned = new InboxGrouping(null, Bots).Assign(
        [
            Pr(1, repo: "acme/app", branch: "renovate/a", title: "Update x to v2"), Pr(2, repo: "acme/lib", branch: "renovate/a", title: "Update x to v3"),
            Pr(3, repo: "acme/app", title: "Update x to v2"), Pr(4, repo: "acme/lib", title: "Update x to v3"),
        ]);

        // Act
        var groups = InboxGrouping.Groups(assigned).Select(g => $"{g.Group} {g.Count} {g.Entries.Count}").ToList();

        // Assert
        await Assert.That(groups).IsEquivalentTo(["needs_my_vote 2 2", "bot_updates 2 1"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheSummaryCountsReviewsTheOnesThatNeedYouAndBots()
    {
        // Arrange
        var team = Pr(5);
        team.Team = true;
        var assigned = new InboxGrouping(null, Bots).Assign(
        [
            Pr(1), Pr(2, vote: InboxVote.Approved), Pr(3, draft: true), Pr(4, branch: "renovate/x"), team, Pr(6, section: InboxSection.MyPullRequest, branch: "dependabot/x"),
        ]);

        // Act
        var summary = InboxSummary.Of(assigned);

        // Assert
        await Assert.That(summary).IsEqualTo(new InboxSummary(5, 2, 2));
        await Assert.That(summary.Text()).IsEqualTo("5 to review · 2 need you · 2 bots");
        await Assert.That(new InboxSummary(1, 1, 0).Text()).IsEqualTo("1 to review · 1 needs you");
        await Assert.That(new InboxSummary(0, 0, 0).Text()).IsEqualTo("");
    }

    // ---- The CLI ------------------------------------------------------------------------------------------------

    [Test]
    public async Task TheCliGetsTheGroupsMyVoteAndBotsInItsJson()
    {
        // Arrange: acme/app #7 is this repository's; GitHub's other review request is a draft
        var providers = new InboxProviders(new GitHubInbox(_ => new ToolResult(0, GitHubInboxTests.Answer, "", false, null), () => 0, () => true));
        var grouping = new InboxGrouping(InboxHere.GitHub("acme/app"), ["feat/**"]);

        // Act
        var response = IpcRequests.InboxResponse(providers, InboxScope.Build([("acme/app", "/src/app")], []), grouping);
        string json = JsonSerializer.Serialize(response.Inbox!, IpcJson.Pretty.InboxReport);
        var back = JsonSerializer.Deserialize(json, IpcJson.Default.InboxReport)!;

        // Assert
        await Assert.That(back.Items.Select(i => $"{i.Group} #{i.Number}")).IsEquivalentTo(
            ["this_repository #46", "this_repository #7", "this_repository #47", "drafts #9", "work_items #12"], CollectionOrdering.Matching);
        await Assert.That(json).Contains("\"group\": \"this_repository\"");
        await Assert.That(json).Contains("\"bot\": true");
        await Assert.That(json).Contains("\"section\": \"review_requested\"");
        await Assert.That(json).Contains("\"head_branch\": \"fix/parser\"");
        await Assert.That(json).DoesNotContain("my_vote"); // nobody voted
    }

    [Test]
    public async Task MyVoteIsInTheJson()
    {
        // Arrange
        var report = new InboxReport { Items = new InboxGrouping(null, Bots).Assign([Pr(1, vote: InboxVote.WaitingForAuthor)]) };

        // Act
        string json = JsonSerializer.Serialize(report, IpcJson.Pretty.InboxReport);

        // Assert
        await Assert.That(json).Contains("\"my_vote\": \"WAITING_FOR_AUTHOR\"");
        await Assert.That(json).Contains("\"group\": \"waiting_for_author\"");
        await Assert.That(json).Contains("\"bot\": false");
    }

    [Test]
    public async Task TheCliTableShowsTheGroupWhenItHasOne()
    {
        // Arrange
        var report = new InboxReport { Repos = ["acme/app"], Items = InboxGrouping.Default.Assign(GitHubInbox.Parse(GitHubInboxTests.Answer)!) };

        // Act
        string[] lines = InboxProviders.FormatText(report).TrimEnd('\n').Split('\n');

        // Assert
        await Assert.That(lines[0]).Contains("UPDATED GROUP");
        await Assert.That(lines[1]).StartsWith("review   acme/app#7");
        await Assert.That(lines[1]).Contains("needs_my_vote");
    }
}
