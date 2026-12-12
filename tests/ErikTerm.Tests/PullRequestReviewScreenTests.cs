using ErikTerm.Ui;
using ErikTerm.Ui.Compare;

namespace ErikTerm.Tests;

/// <summary>A pull request's review screen: no uncommitted changes, and its own keys to vote and start a worktree.</summary>
public class PullRequestReviewScreenTests
{
    private sealed class InlineBackground : IBackground
    {
        public void Run<T>(Func<T> work, Action<T> done) => done(work());
    }

    private sealed class Source(ReviewSnapshot snapshot) : IReviewSource
    {
        public ReviewSnapshot Load(string? baseOverride) => snapshot;
        public (CompareSide Left, CompareSide Right) Sides(ReviewSnapshot s, ReviewFile file, ReviewScope scope) =>
            (new CompareSide(file.Path, "base", TextDocument.FromText("a\n")), new CompareSide(file.Path, "head", TextDocument.FromText("b\n")));
        public IReadOnlyList<ReviewFile> CommitFiles(ReviewSnapshot s, ReviewCommit commit) => [];
        public ConflictPrediction Predict(ReviewSnapshot s) => new(true, true, null, [], null);
        public IReadOnlyList<string> Branches(ReviewSnapshot s) => [];
        public string? Fetch(ReviewSnapshot s) => null;
        public string? RequestFinish(ReviewSnapshot s) => null;
    }

    private sealed class Host : IReviewPullRequestHost
    {
        public readonly List<(ReviewVote Vote, string? Message)> Votes = [];
        public readonly List<string> Worktrees = [];

        public string? Vote(ReviewPullRequest pr, ReviewVote vote, string? message)
        {
            Votes.Add((vote, message));
            return null;
        }

        public string? Worktree(ReviewPullRequest pr, string root)
        {
            Worktrees.Add(root);
            return null;
        }
    }

    private static (ReviewScreen Screen, Host Host) Start(string repo)
    {
        var pr = new ReviewPullRequest(repo, 42, "Fix it", "fix/parser", "origin", "origin/main");
        var file = new ReviewFile("a.ts", null, ReviewChange.Modified, 1, 1);
        var snapshot = new ReviewSnapshot
        {
            State = ReviewState.Ok, Root = "/src/app", Branch = "fix/parser", HeadOid = "1111111", Base = "origin/main", BaseOid = "2222222", MergeBase = "3333333",
            Committed = [file], WithUncommitted = [file], PullRequest = pr,
        };
        var host = new Host();
        var screen = new ReviewScreen(new InlineBackground(), new Source(snapshot), pullRequests: host);
        screen.Start();
        return (screen, host);
    }

    private static void Type(ReviewScreen screen, string text)
    {
        foreach (char c in text) screen.OnKey(KeyEvent.OfChar(c));
    }

    [Test]
    public async Task APullRequestsReviewShowsNoUncommittedChangesAndUExplainsWhy()
    {
        // Arrange
        var (screen, _) = Start("acme/app");

        // Act
        screen.OnKey(KeyEvent.OfChar('u'));

        // Assert
        await Assert.That(screen.PullRequestMode).IsTrue();
        await Assert.That(screen.Uncommitted).IsFalse();
        await Assert.That(screen.Status).Contains("not your working tree");
    }

    [Test]
    public async Task AAsksToApproveAndWWithAMessageAsksToRequestChangesOnGitHub()
    {
        // Arrange
        var (screen, host) = Start("acme/app");

        // Act
        screen.OnKey(KeyEvent.OfChar('A'));
        screen.OnKey(KeyEvent.OfChar('W'));
        bool editor = screen.VoteEditorOpen;
        screen.OnKey(new KeyEvent(TuiKey.Enter)); // empty: GitHub needs a message
        bool stillOpen = screen.VoteEditorOpen;
        Type(screen, "Add a test");
        screen.OnKey(new KeyEvent(TuiKey.Enter));

        // Assert
        await Assert.That(editor && stillOpen).IsTrue();
        await Assert.That(screen.VoteEditorOpen).IsFalse();
        await Assert.That(host.Votes).IsEquivalentTo([(ReviewVote.Approve, (string?)null), (ReviewVote.WaitForAuthor, "Add a test")], CollectionOrdering.Matching);
        await Assert.That(screen.Status).Contains("Confirm it in erikterm's bar");
    }

    [Test]
    public async Task GitHubHasNoRejectButAzureDevOpsWaitsAndRejectsWithoutAMessage()
    {
        // Arrange
        var (github, githubHost) = Start("acme/app");
        var (azure, azureHost) = Start("contoso/web/shop");

        // Act
        github.OnKey(KeyEvent.OfChar('X'));
        azure.OnKey(KeyEvent.OfChar('W'));
        azure.OnKey(KeyEvent.OfChar('X'));

        // Assert
        await Assert.That(githubHost.Votes).IsEmpty();
        await Assert.That(github.Status).Contains("GitHub has no reject");
        await Assert.That(azureHost.Votes).IsEquivalentTo([(ReviewVote.WaitForAuthor, (string?)null), (ReviewVote.Reject, (string?)null)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task LowercaseWStartsAWorktreeOfThePullRequestInItsCheckout()
    {
        // Arrange
        var (screen, host) = Start("acme/app");

        // Act
        screen.OnKey(KeyEvent.OfChar('w'));

        // Assert
        await Assert.That(host.Worktrees).IsEquivalentTo(["/src/app"]);
        await Assert.That(screen.Status).Contains("new tab");
    }

    [Test]
    public async Task VotingKeysDoNothingInABranchsOwnReview()
    {
        // Arrange
        var host = new Host();
        var file = new ReviewFile("a.ts", null, ReviewChange.Modified, 1, 1);
        var snapshot = new ReviewSnapshot { State = ReviewState.Ok, Root = "/src/app", Branch = "feature", Base = "main", Committed = [file], WithUncommitted = [file] };
        var screen = new ReviewScreen(new InlineBackground(), new Source(snapshot), pullRequests: host);
        screen.Start();

        // Act
        Type(screen, "AWXw");

        // Assert
        await Assert.That(host.Votes).IsEmpty();
        await Assert.That(host.Worktrees).IsEmpty();
        await Assert.That(screen.Uncommitted).IsTrue();
    }

    [Test]
    public async Task GitHubCommentsLoadByNumberInAPullRequestsReview()
    {
        // Arrange
        var pr = new ReviewPullRequest("acme/app", 42, "t", "fix/parser", "origin", "origin/main");
        var snapshot = new ReviewSnapshot { State = ReviewState.Ok, Branch = "fix/parser" };

        // Act
        string? branch = ReviewRules.GitHubSelector(snapshot);
        string? github = ReviewRules.GitHubSelector(snapshot with { PullRequest = pr });
        string? azure = ReviewRules.GitHubSelector(snapshot with { PullRequest = pr with { Repo = "contoso/web/shop" } });

        // Assert
        await Assert.That(branch).IsEqualTo("fix/parser");
        await Assert.That(github).IsEqualTo("42");
        await Assert.That(azure).IsNull();
    }
}
