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

    /// <summary>Work waits until <see cref="RunPending"/>: what the screen shows while a vote or a fetch runs.</summary>
    private sealed class QueuedBackground : IBackground
    {
        private readonly Queue<Action> _pending = new();
        public void Run<T>(Func<T> work, Action<T> done) => _pending.Enqueue(() => done(work()));
        public void RunPending() { while (_pending.TryDequeue(out var a)) a(); }
    }

    private sealed class Host : IReviewPullRequestHost
    {
        public readonly List<(ReviewVote Vote, string? Message)> Votes = [];
        public readonly List<string> Worktrees = [];
        /// <summary>What both calls answer: null when erikterm took them, else why not.</summary>
        public string? Problem;

        public string? Vote(ReviewPullRequest pr, ReviewVote vote, string? message)
        {
            Votes.Add((vote, message));
            return Problem;
        }

        public string? Worktree(ReviewPullRequest pr, string root)
        {
            Worktrees.Add(root);
            return Problem;
        }
    }

    private static ReviewSnapshot Snapshot(string repo)
    {
        var pr = new ReviewPullRequest(repo, 42, "Fix it", "fix/parser", "origin", "origin/main");
        var file = new ReviewFile("a.ts", null, ReviewChange.Modified, 1, 1);
        return new ReviewSnapshot
        {
            State = ReviewState.Ok, Root = "/src/app", Branch = "fix/parser", HeadOid = "1111111", Base = "origin/main", BaseOid = "2222222", MergeBase = "3333333",
            Committed = [file], WithUncommitted = [file], PullRequest = pr, HasOrigin = true, LinkedWorktree = true,
        };
    }

    private static (ReviewScreen Screen, Host Host) Start(string repo, IBackground? background = null, bool noHost = false)
    {
        var host = new Host();
        var screen = new ReviewScreen(background ?? new InlineBackground(), new Source(Snapshot(repo)), pullRequests: noHost ? null : host);
        screen.Start();
        return (screen, host);
    }

    private static string Render(ReviewScreen screen)
    {
        var frame = new Frame(170, 30);
        screen.Render(frame);
        return frame.AllText();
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

    [Test]
    public async Task TheHeaderNamesThePullRequestAndTheFooterItsOwnKeysPerHost()
    {
        // Arrange
        var (github, _) = Start("acme/app");
        var (azure, _) = Start("contoso/web/shop");

        // Act
        string githubText = Render(github);
        string azureText = Render(azure);

        // Assert: the repository, number and title instead of a branch; no u pill or Finish worktree; each host's votes.
        await Assert.That(githubText).Contains("acme/app #42 Fix it");
        await Assert.That(githubText).Contains("W request changes");
        await Assert.That(githubText).DoesNotContain("X reject");
        await Assert.That(githubText).DoesNotContain("u uncommitted");
        await Assert.That(githubText).DoesNotContain("Finish worktree");
        await Assert.That(githubText).Contains("acme/app #42 as fetched from origin into refs/erikterm/pr/42");
        await Assert.That(azureText).Contains("shop !42 Fix it");
        await Assert.That(azureText).Contains("W wait for author");
        await Assert.That(azureText).Contains("X reject");
        await Assert.That(azureText).DoesNotContain("R GitHub");
    }

    [Test]
    public async Task FFetchesThePullRequestAgainAndSaysSoWhileItRuns()
    {
        // Arrange
        var background = new QueuedBackground();
        var (screen, _) = Start("acme/app", background);
        background.RunPending();

        // Act
        screen.OnKey(KeyEvent.OfChar('F'));
        string fetching = Render(screen);
        background.RunPending();

        // Assert
        await Assert.That(fetching).Contains("Fetching acme/app #42 from origin ...");
        await Assert.That(screen.Status).IsEqualTo("Fetched acme/app #42 from origin");
    }

    [Test]
    public async Task LowercaseFSaysFinishWorktreeIsForYourOwnBranches()
    {
        // Arrange
        var (screen, host) = Start("acme/app");

        // Act
        screen.OnKey(KeyEvent.OfChar('f'));

        // Assert
        await Assert.That(screen.Status).Contains("w starts a worktree of this pull request");
        await Assert.That(host.Worktrees).IsEmpty();
    }

    [Test]
    public async Task TheRequestForChangesIsTypedPastedAndShownInItsPopup()
    {
        // Arrange
        var (screen, host) = Start("acme/app");
        screen.OnKey(KeyEvent.OfChar('W'));

        // Act
        Type(screen, "Add ");
        screen.OnPaste("a test");
        string popup = Render(screen);
        screen.OnKey(new KeyEvent(TuiKey.Enter));

        // Assert
        await Assert.That(popup).Contains("Request changes on acme/app #42: what should change?");
        await Assert.That(popup).Contains("Add a test");
        await Assert.That(popup).Contains("Esc cancel");
        await Assert.That(host.Votes).IsEquivalentTo([(ReviewVote.WaitForAuthor, (string?)"Add a test")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task EscOrCtrlCCloseTheRequestForChangesWithoutAVote()
    {
        // Arrange
        var (screen, host) = Start("acme/app");

        // Act
        screen.OnKey(KeyEvent.OfChar('W'));
        Type(screen, "never mind");
        screen.OnKey(new KeyEvent(TuiKey.Esc));
        bool closedByEsc = !screen.VoteEditorOpen;
        screen.OnKey(KeyEvent.OfChar('W'));
        screen.OnKey(KeyEvent.CtrlOf('c'));

        // Assert
        await Assert.That(closedByEsc).IsTrue();
        await Assert.That(screen.VoteEditorOpen).IsFalse();
        await Assert.That(host.Votes).IsEmpty();
        await Assert.That(Render(screen)).DoesNotContain("what should change?");
    }

    [Test]
    public async Task WhileAVoteIsAskedForAnotherKeyAsksNothingMore()
    {
        // Arrange
        var background = new QueuedBackground();
        var (screen, host) = Start("contoso/web/shop", background);
        background.RunPending();

        // Act
        screen.OnKey(KeyEvent.OfChar('A'));
        screen.OnKey(KeyEvent.OfChar('X'));
        screen.OnKey(KeyEvent.OfChar('w'));
        background.RunPending();

        // Assert
        await Assert.That(host.Votes).IsEquivalentTo([(ReviewVote.Approve, (string?)null)], CollectionOrdering.Matching);
        await Assert.That(host.Worktrees).IsEmpty();
        await Assert.That(screen.Status).IsEqualTo("Approve !42? Confirm it in erikterm's bar above");
    }

    [Test]
    public async Task WhenErikTermCantVoteOrStartAWorktreeTheStatusSaysWhy()
    {
        // Arrange
        var (screen, host) = Start("contoso/web/shop");
        host.Problem = "erikterm isn't answering";

        // Act
        screen.OnKey(KeyEvent.OfChar('X'));
        string vote = screen.Status;
        screen.OnKey(KeyEvent.OfChar('w'));

        // Assert
        await Assert.That(vote).IsEqualTo("erikterm isn't answering");
        await Assert.That(screen.Status).IsEqualTo("erikterm isn't answering");
        await Assert.That(host.Worktrees).IsEquivalentTo(["/src/app"]);
    }

    [Test]
    public async Task OutsideErikTermVotesAndWorktreesSayTheyNeedIt()
    {
        // Arrange
        var (screen, _) = Start("acme/app", noHost: true);

        // Act
        screen.OnKey(KeyEvent.OfChar('A'));
        string vote = screen.Status;
        screen.OnKey(KeyEvent.OfChar('w'));

        // Assert
        await Assert.That(vote).IsEqualTo("Voting needs erikterm around the review");
        await Assert.That(screen.Status).IsEqualTo("A worktree needs erikterm around the review");
    }
}
