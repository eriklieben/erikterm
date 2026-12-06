using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.Ui;
using ErikTerm.Ui.Compare;

namespace ErikTerm.Tests;

/// <summary>Recorded gh answers for a PR's review threads, shaped like the real ones (trimmed to the fields that are read).</summary>
internal static class RecordedPr
{
    // gh pr view feature --json number,state,reviews
    public const string View = """
        {"number":12,"state":"OPEN","reviews":[
          {"author":{"login":"alice"},"state":"COMMENTED","body":""},
          {"author":{"login":"bob"},"state":"CHANGES_REQUESTED","body":"see the comments"},
          {"author":{"login":"erin"},"state":"APPROVED","body":""},
          {"author":{"login":"bob"},"state":"APPROVED","body":""},
          {"author":{"login":"erin"},"state":"DISMISSED","body":""}]}
        """;

    // gh api --paginate repos/{owner}/{repo}/pulls/12/comments?per_page=100: two pages, printed one after the other.
    public const string Comments = """
        [{"id":101,"pull_request_review_id":9,"path":"a.ts","line":8,"original_line":8,"start_line":null,"original_start_line":null,
          "side":"RIGHT","start_side":null,"subject_type":"line","diff_hunk":"@@ -5,4 +5,4 @@\n 5\n 6\n 7\n-8\n+h",
          "user":{"login":"alice"},"body":"Why h?"},
         {"id":102,"in_reply_to_id":101,"path":"a.ts","line":8,"original_line":8,"side":"RIGHT","subject_type":"line",
          "diff_hunk":"@@ -5,4 +5,4 @@\n 5\n 6\n 7\n-8\n+h","user":{"login":"bob"},"body":"It reads better"}]
        [{"id":201,"path":"a.ts","line":null,"original_line":2,"side":"RIGHT","subject_type":"line",
          "diff_hunk":"@@ -1,2 +1,2 @@\n 1\n-2\n+gone","user":{"login":"carol"},"body":"This went away"},
         {"id":301,"path":"a.ts","line":3,"original_line":3,"side":"RIGHT","subject_type":"line",
          "diff_hunk":"@@ -1,3 +1,3 @@\n 1\n-2\n+b\n 3","user":{"login":"dave"},"body":"Done already"}]
        """;

    // gh api graphql --paginate -F owner={owner} -F name={repo} -F number=12 -f query=...
    public const string Threads = """
        {"data":{"repository":{"pullRequest":{"reviewThreads":{"pageInfo":{"hasNextPage":false,"endCursor":"Y3Vyc29y"},"nodes":[
          {"isResolved":false,"comments":{"nodes":[{"databaseId":101}]}},
          {"isResolved":false,"comments":{"nodes":[{"databaseId":201}]}},
          {"isResolved":true,"comments":{"nodes":[{"databaseId":301}]}}]}}}}}
        """;

    public static ToolResult Ok(string stdout) => new(0, stdout, "", false, null);

    public static Func<string[], ToolResult> Gh(List<string[]> calls, params ToolResult[] answers)
    {
        int next = 0;
        return argv =>
        {
            calls.Add(argv);
            return next < answers.Length ? answers[next++] : new ToolResult(1, "", "unexpected call", false, null);
        };
    }

    public static GitHubReviewLoad Load() => GitHubReviewComments.Load(Gh([], Ok(View), Ok(Comments), Ok(Threads)), "feature");
}

public class GitHubReviewCommentsTests
{
    [Test]
    public async Task LoadAsksGhForThePrItsCommentsAndWhichThreadsAreResolved()
    {
        // Arrange
        var calls = new List<string[]>();

        // Act
        var load = GitHubReviewComments.Load(RecordedPr.Gh(calls, RecordedPr.Ok(RecordedPr.View), RecordedPr.Ok(RecordedPr.Comments), RecordedPr.Ok(RecordedPr.Threads)), "feature");

        // Assert
        await Assert.That(calls[0]).IsEquivalentTo(["gh", "pr", "view", "feature", "--json", "number,state,reviews"]);
        await Assert.That(calls[1]).IsEquivalentTo(["gh", "api", "--paginate", "repos/{owner}/{repo}/pulls/12/comments?per_page=100"]);
        await Assert.That(calls[2][..9]).IsEquivalentTo(["gh", "api", "graphql", "--paginate", "-F", "owner={owner}", "-F", "name={repo}", "-F"]);
        await Assert.That(calls[2][9]).IsEqualTo("number=12");
        await Assert.That(calls[2][11]).StartsWith("query=query(");
        await Assert.That(load.PrNumber).IsEqualTo(12);
        await Assert.That(load.ResolvedKnown).IsTrue();
        await Assert.That(load.Problem).IsNull();
        await Assert.That(load.Threads.Count).IsEqualTo(3);
        await Assert.That(load.Reviews).IsEqualTo("bob approved");
    }

    [Test]
    public async Task ARepliesJoinTheThreadTheyAnswer()
    {
        // Arrange
        var load = RecordedPr.Load();

        // Act
        var thread = load.Threads.Single(t => t.RootId == 101);

        // Assert
        await Assert.That(thread.Author).IsEqualTo("alice");
        await Assert.That(thread.LastId).IsEqualTo(102);
        await Assert.That(thread.Body).IsEqualTo("Why h?\n\nbob replied: It reads better");
        await Assert.That(thread.StartLine).IsEqualTo(8);
        await Assert.That(thread.Quoted).IsEquivalentTo(["h"]);
        await Assert.That(thread.Outdated).IsFalse();
        await Assert.That(thread.Resolved).IsFalse();
    }

    [Test]
    public async Task ACommentWithoutALineAnymoreIsOutdatedAtItsOriginalLine()
    {
        // Arrange
        var load = RecordedPr.Load();

        // Act
        var thread = load.Threads.Single(t => t.RootId == 201);

        // Assert
        await Assert.That(thread.Outdated).IsTrue();
        await Assert.That(thread.StartLine).IsEqualTo(2);
        await Assert.That(thread.Quoted).IsEquivalentTo(["gone"]);
    }

    [Test]
    public async Task ResolvedComesFromTheGraphQlThreads()
    {
        // Arrange
        var load = RecordedPr.Load();

        // Act
        var resolved = load.Threads.Where(t => t.Resolved).Select(t => t.RootId).ToList();

        // Assert
        await Assert.That(resolved).IsEquivalentTo([301L]);
    }

    [Test]
    public async Task WithoutTheGraphQlAnswerEveryThreadShowsAndItSaysSo()
    {
        // Arrange
        var gh = RecordedPr.Gh([], RecordedPr.Ok(RecordedPr.View), RecordedPr.Ok(RecordedPr.Comments), new ToolResult(1, "", "GraphQL: Something went wrong", false, null));

        // Act
        var load = GitHubReviewComments.Load(gh, "feature");

        // Assert
        await Assert.That(load.ResolvedKnown).IsFalse();
        await Assert.That(load.Threads.Any(t => t.Resolved)).IsFalse();
        await Assert.That(load.Threads.Count).IsEqualTo(3);
    }

    [Test]
    public async Task NoPrOrAClosedOneGivesNothingQuietly()
    {
        // Arrange
        var noPr = RecordedPr.Gh([], new ToolResult(1, "", "no pull requests found for branch \"feature\"", false, null));
        var closed = RecordedPr.Gh([], RecordedPr.Ok("""{"number":3,"state":"MERGED","reviews":[]}"""));

        // Act
        var none = GitHubReviewComments.Load(noPr, "feature");
        var merged = GitHubReviewComments.Load(closed, "feature");

        // Assert
        await Assert.That(none.PrNumber).IsEqualTo(0);
        await Assert.That(none.Problem).IsNull();
        await Assert.That(merged.PrNumber).IsEqualTo(0);
        await Assert.That(merged.Problem).IsNull();
    }

    [Test]
    public async Task FailuresSayWhyInAFewWords()
    {
        // Arrange
        ToolResult[] answers =
        [
            new(-1, "", "", true, null),
            new(-1, "", "", false, "No such file"),
            new(4, "", "To get started with GitHub CLI, please run:  gh auth login", false, null),
            new(1, "", "HTTP 403: API rate limit exceeded", false, null),
            new(1, "", "\n  could not resolve \u001b[31mhost\n", false, null),
            new(2, "", "", false, null),
        ];

        // Act
        var reasons = answers.Select(a => GitHubReviewComments.Load(RecordedPr.Gh([], a), "feature").Problem ?? "").ToList();

        // Assert
        await Assert.That(reasons).IsEquivalentTo(
        [
            "gh timed out", "gh couldn't start: No such file", "gh isn't logged in (gh auth login)",
            "GitHub's rate limit was hit; try again later", "could not resolve [31mhost", "gh failed (exit 2)",
        ]);
    }

    [Test]
    public async Task AFailedOrUnreadableCommentListIsAProblem()
    {
        // Arrange
        var failed = RecordedPr.Gh([], RecordedPr.Ok(RecordedPr.View), new ToolResult(1, "", "HTTP 404: Not Found", false, null));
        var unreadable = RecordedPr.Gh([], RecordedPr.Ok(RecordedPr.View), RecordedPr.Ok("[{\"id\":"));
        var badView = RecordedPr.Gh([], RecordedPr.Ok("not json"));

        // Act
        var a = GitHubReviewComments.Load(failed, "feature");
        var b = GitHubReviewComments.Load(unreadable, "feature");
        var c = GitHubReviewComments.Load(badView, "feature");

        // Assert
        await Assert.That(a.Problem).IsEqualTo("HTTP 404: Not Found");
        await Assert.That(b.Problem).IsEqualTo("gh's answer couldn't be read");
        await Assert.That(c.Problem).IsEqualTo("gh's answer couldn't be read");
    }

    [Test]
    public async Task ABranchThatCouldBeAnOptionIsNeverPassedToGh()
    {
        // Arrange
        var calls = new List<string[]>();

        // Act
        var load = GitHubReviewComments.Load(RecordedPr.Gh(calls), "--web");
        bool detached = GitHubReviewComments.IsBranchName("HEAD at 1234567");

        // Assert
        await Assert.That(calls).IsEmpty();
        await Assert.That(load.PrNumber).IsEqualTo(0);
        await Assert.That(detached).IsFalse();
        await Assert.That(GitHubReviewComments.IsBranchName("feat/review-comments")).IsTrue();
    }

    [Test]
    public async Task ARangeQuotesItsLinesFromTheHunk()
    {
        // Arrange
        const string Json = """
            [{"id":5,"path":"x.cs","line":4,"start_line":3,"side":"RIGHT","diff_hunk":"@@ -1,3 +1,4 @@\n a\n+b\n+c\n d","user":{"login":"z"},"body":"b"}]
            """;
        var comments = GitHubReviewComments.Pages(Json, GhReviewJsonContext.Default.ListGhReviewComment)!.Single();

        // Act
        var thread = GitHubReviewComments.Threads(comments, null).Single();

        // Assert
        await Assert.That((thread.StartLine, thread.EndLine)).IsEqualTo((3, 4));
        await Assert.That(thread.Quoted).IsEquivalentTo(["c", "d"]);
    }

    [Test]
    public async Task ACommentOnRemovedCodeQuotesTheOldSide()
    {
        // Arrange
        string hunk = "@@ -1,3 +1,2 @@\n a\n-gone line  \n+new\n\\ No newline at end of file";

        // Act
        string[] old = GitHubReviewComments.QuoteFromHunk(hunk, ReviewCommentSide.Old, 1);
        string[] none = GitHubReviewComments.QuoteFromHunk(null, ReviewCommentSide.New, 1);

        // Assert
        await Assert.That(old).IsEquivalentTo(["gone line"]);
        await Assert.That(none).IsEmpty();
    }

    [Test]
    public async Task OddCommentsAreKeptOrSkippedSensibly()
    {
        // Arrange
        var comments = new List<GhReviewComment>
        {
            new() { Id = 1, Path = "f.cs", SubjectType = "file", Body = "whole file" },
            new() { Id = 2, Path = null, Line = 1, Body = "no path" },
            new() { Id = 3, InReplyToId = 99, Path = "g.cs", Line = 2, StartLine = 5, Side = "LEFT", Body = "reply to a deleted comment" },
        };

        // Act
        var threads = GitHubReviewComments.Threads(comments, new Dictionary<long, bool>());

        // Assert
        await Assert.That(threads.Count).IsEqualTo(2);
        await Assert.That(threads[0] is { StartLine: 0, Outdated: false, Author: "ghost" }).IsTrue();
        await Assert.That(threads[1] is { StartLine: 2, EndLine: 2, Side: ReviewCommentSide.Old }).IsTrue();
    }

    [Test]
    public async Task AnUnexpectedGraphQlAnswerMeansUnknown()
    {
        // Arrange
        const string NoRepository = """{"data":{"repository":null}}""";

        // Act
        var a = GitHubReviewComments.ResolvedThreads(NoRepository);
        var b = GitHubReviewComments.ResolvedThreads("");
        var c = GitHubReviewComments.ResolvedThreads(RecordedPr.Threads + RecordedPr.Threads);

        // Assert
        await Assert.That(a).IsNull();
        await Assert.That(b).IsNull();
        await Assert.That(c!.Count).IsEqualTo(3);
    }

    [Test]
    public async Task VerdictsKeepEachReviewersLastOne()
    {
        // Arrange
        var reviews = new List<GhPrReview>
        {
            new() { Author = new() { Login = "a" }, State = "CHANGES_REQUESTED" },
            new() { Author = new() { Login = "b" }, State = "APPROVED" },
            new() { Author = null, State = "APPROVED" },
            new() { Author = new() { Login = "c" }, State = "PENDING" },
        };

        // Act
        string? words = GitHubReviewComments.Verdicts(reviews);

        // Assert
        await Assert.That(words).IsEqualTo("a requested changes, b approved");
        await Assert.That(GitHubReviewComments.Verdicts(null)).IsNull();
        await Assert.That(GitHubReviewComments.Verdicts([])).IsNull();
    }

    [Test]
    public async Task TheHostAsksItsGitHubSource()
    {
        // Arrange
        (string, string)? asked = null;
        var host = new ReviewCommentHost(Path.GetTempPath(), github: (root, branch) => { asked = (root, branch); return new GitHubReviewLoad(4, []); });

        // Act
        var load = host.LoadGitHub("/repo", "feature");

        // Assert
        await Assert.That(asked).IsEqualTo(("/repo", "feature"));
        await Assert.That(load.PrNumber).IsEqualTo(4);
    }
}

public class GitHubThreadSetTests
{
    private static GitHubReviewThread T(long root, bool resolved = false, long last = 0) =>
        new(root, last == 0 ? root : last, "alice", "a.ts", ReviewCommentSide.New, 1, 1, ["1"], "x", false, resolved);

    [Test]
    public async Task ResolvedThreadsHideUntilAskedFor()
    {
        // Arrange
        var set = new GitHubThreadSet();
        set.Apply(new GitHubReviewLoad(7, [T(1), T(2, resolved: true)]));
        string? hiddenNote = set.Note();

        // Act
        set.ToggleResolved();

        // Assert
        await Assert.That(hiddenNote).IsEqualTo("PR #7: 1 GitHub thread, 1 resolved hidden (H shows)");
        await Assert.That(set.Visible.Count).IsEqualTo(2);
        await Assert.That(set.Note()).IsEqualTo("PR #7: 2 GitHub threads, 1 resolved shown (H hides)");
        await Assert.That(set.Visible.All(c => GitHubThreadSet.IsGitHub(c.Id) && c.Author == "alice" && c.Commit is null)).IsTrue();
    }

    [Test]
    public async Task ASetAsideThreadComesBackWithANewReply()
    {
        // Arrange
        var set = new GitHubThreadSet();
        set.Apply(new GitHubReviewLoad(7, [T(1), T(2)]));
        set.SetAside([set.Visible[0].Id, 5]);
        int afterSend = set.Visible.Count;
        string? note = set.Note();

        // Act
        set.Apply(new GitHubReviewLoad(7, [T(1, last: 9), T(2)], Reviews: "bob approved"));

        // Assert
        await Assert.That(afterSend).IsEqualTo(1);
        await Assert.That(note).IsEqualTo("PR #7: 1 GitHub thread, 1 sent or hidden");
        await Assert.That(set.Visible.Count).IsEqualTo(2);
        await Assert.That(set.Note()).IsEqualTo("PR #7: 2 GitHub threads, bob approved");
    }

    [Test]
    public async Task UnknownResolutionAndClearing()
    {
        // Arrange
        var set = new GitHubThreadSet();
        set.Apply(new GitHubReviewLoad(3, [T(1)], ResolvedKnown: false));
        string? unknown = set.Note();

        // Act
        set.Clear();

        // Assert
        await Assert.That(unknown).IsEqualTo("PR #3: 1 GitHub thread, resolved or not is unknown, all shown");
        await Assert.That(set.Note()).IsNull();
        await Assert.That(set.Visible).IsEmpty();
        await Assert.That(GitHubReviewLoad.Failed("x").Problem).IsEqualTo("x");
    }
}

public class GitHubReviewScreenTests
{
    private const string Left = "1\n2\n3\n4\n5\n6\n7\n8\n9\n", Right = "1\nb\n3\n4\n5\n6\n7\nh\n9\n";

    private sealed class InlineBackground : IBackground
    {
        public void Run<T>(Func<T> work, Action<T> done) => done(work());
    }

    private sealed class Source(string? turn = null) : IReviewSource
    {
        public ReviewSnapshot Load(string? baseOverride) => new()
        {
            State = ReviewState.Ok, Root = "/repo", Branch = "feature", HeadOid = "1111111", Base = "main", BaseOid = "2222222", MergeBase = "3333333",
            Committed = [new ReviewFile("a.ts", null, ReviewChange.Modified, 2, 2)],
            WithUncommitted = [new ReviewFile("a.ts", null, ReviewChange.Modified, 2, 2)],
            Turn = turn,
        };

        public (CompareSide Left, CompareSide Right) Sides(ReviewSnapshot snapshot, ReviewFile file, ReviewScope scope) =>
            (new CompareSide(file.Path, "main", TextDocument.FromText(Left)), new CompareSide(file.Path, "branch", TextDocument.FromText(Right)));

        public IReadOnlyList<ReviewFile> CommitFiles(ReviewSnapshot snapshot, ReviewCommit commit) => [];
        public ConflictPrediction Predict(ReviewSnapshot snapshot) => new(true, true, null, [], null);
        public IReadOnlyList<string> Branches(ReviewSnapshot snapshot) => [];
        public string? Fetch(ReviewSnapshot snapshot) => null;
        public string? RequestFinish(ReviewSnapshot snapshot) => null;
    }

    private sealed class Host : IReviewCommentHost
    {
        public List<ReviewComment> Stored = [];
        public List<string> Sent = [];
        public Queue<GitHubReviewLoad> Loads = new([RecordedPr.Load()]);
        public int GitHubLoads;

        public IReadOnlyList<ReviewComment> Load(string root, string branch) => Stored;
        public string? Save(string root, string branch, IReadOnlyList<ReviewComment> comments) { Stored = [.. comments]; return null; }
        public ReviewAgentSearch FindAgents(string root) => new([new("s", 4, "Claude Code", "Tab 2 · ~/w", "idle")]);
        public string? Send(ReviewAgentTarget target, string prompt) { Sent.Add(prompt); return null; }

        public GitHubReviewLoad LoadGitHub(string root, string branch)
        {
            GitHubLoads++;
            return Loads.Count > 1 ? Loads.Dequeue() : Loads.Peek();
        }
    }

    private static (ReviewScreen Screen, Host Host) Start(Host? host = null, string? turn = null)
    {
        host ??= new Host();
        var screen = new ReviewScreen(new InlineBackground(), new Source(turn), comments: host);
        screen.Start();
        return (screen, host);
    }

    private static void Press(ReviewScreen screen, char c) => screen.OnKey(KeyEvent.OfChar(c));

    private static string Draw(ReviewScreen screen, int width = 140, int height = 40)
    {
        var frame = new Frame(width, height);
        screen.Render(frame);
        return frame.AllText();
    }

    [Test]
    public async Task OpeningTheReviewShowsThePrThreadsOnTheirLines()
    {
        // Arrange
        var (screen, host) = Start();

        // Act
        string text = Draw(screen);

        // Assert
        await Assert.That(host.GitHubLoads).IsEqualTo(1);
        await Assert.That(text).Contains("GitHub · alice L8  Why h?");
        await Assert.That(text).Contains("bob replied: It reads better");
        await Assert.That(text).Contains("PR #12: 2 GitHub threads, 1 resolved hidden (H shows), bob approved");
        await Assert.That(text).Contains("s send 2 comments");
        await Assert.That(text).DoesNotContain("Done already");
    }

    [Test]
    public async Task AnOutdatedThreadIsListedAboveTheLines()
    {
        // Arrange
        var (screen, _) = Start();
        screen.OnKey(new KeyEvent(TuiKey.Home));

        // Act
        string text = Draw(screen);

        // Assert
        await Assert.That(text).Contains("Not on the current diff  ·  1 comment");
        await Assert.That(text).Contains("GitHub · carol was L2  This went away");
        await Assert.That(text.IndexOf("Not on the current diff", StringComparison.Ordinal)).IsLessThan(text.IndexOf("Why h?", StringComparison.Ordinal));
    }

    [Test]
    public async Task HShowsTheResolvedThreads()
    {
        // Arrange
        var (screen, _) = Start();

        // Act
        Press(screen, 'H');
        string shown = Draw(screen);
        Press(screen, 'H');
        string hidden = Draw(screen);

        // Assert
        await Assert.That(shown).Contains("GitHub · dave L3  Done already");
        await Assert.That(hidden).DoesNotContain("Done already");
        await Assert.That(screen.Status).IsEqualTo("Resolved threads hidden");
    }

    [Test]
    public async Task SendingTakesTheGitHubThreadsWithTheLocalComments()
    {
        // Arrange
        var (screen, host) = Start();
        Press(screen, 'a');
        Press(screen, 'o');
        screen.OnKey(new KeyEvent(TuiKey.Enter));

        // Act
        Press(screen, 's');
        screen.OnKey(new KeyEvent(TuiKey.Enter));

        // Assert
        string prompt = host.Sent.Single();
        await Assert.That(prompt).Contains("The ones marked GitHub are review threads on pull request #12, replies included.");
        await Assert.That(prompt).Contains("a.ts:8 (GitHub review by alice)\n   > h\n   Why h?\n   \n   bob replied: It reads better");
        await Assert.That(prompt).Contains("a.ts:2 (GitHub review by carol; this code has changed since the comment; the quote shows what it was)");
        await Assert.That(prompt).Contains("a.ts:2\n   > b\n   o");
        await Assert.That(prompt).DoesNotContain("Done already");
        await Assert.That(screen.Status).IsEqualTo("Sent 3 comments to Claude Code, Tab 2 · ~/w");
        await Assert.That(screen.GitHubThreads.Visible).IsEmpty();
        await Assert.That(host.Stored).IsEmpty();
    }

    [Test]
    public async Task AGitHubThreadCantBeEditedButCanBeHidden()
    {
        // Arrange
        var (screen, _) = Start();
        screen.OnKey(new KeyEvent(TuiKey.Home));
        Press(screen, 'j'); // onto carol's thread under the heading

        // Act
        Press(screen, 'a');
        string refused = screen.Status;
        Press(screen, 'x');
        string armed = screen.Status;
        Press(screen, 'x');

        // Assert
        await Assert.That(refused).StartsWith("A GitHub comment is read-only here");
        await Assert.That(screen.CommentEditorOpen).IsFalse();
        await Assert.That(armed).IsEqualTo("Press x again to hide this GitHub thread");
        await Assert.That(screen.GitHubThreads.Visible.Count).IsEqualTo(1);
        await Assert.That(Draw(screen)).DoesNotContain("Not on the current diff");
    }

    [Test]
    public async Task RReloadsAndSaysWhatHappened()
    {
        // Arrange
        var host = new Host { Loads = new([RecordedPr.Load(), GitHubReviewLoad.Failed("gh timed out"), GitHubReviewLoad.None]) };
        var (screen, _) = Start(host);

        // Act
        Press(screen, 'R');
        string failed = screen.Status;
        int keptAfterFailure = screen.GitHubThreads.Visible.Count;
        Press(screen, 'R');

        // Assert
        await Assert.That(failed).IsEqualTo("GitHub comments: gh timed out");
        await Assert.That(keptAfterFailure).IsEqualTo(2);
        await Assert.That(screen.Status).IsEqualTo("This branch has no open pull request on GitHub");
        await Assert.That(screen.GitHubThreads.Visible).IsEmpty();
        await Assert.That(host.GitHubLoads).IsEqualTo(3);
    }

    [Test]
    public async Task RSaysHowManyThreadsCameIn()
    {
        // Arrange
        var (screen, _) = Start();

        // Act
        Press(screen, 'R');

        // Assert
        await Assert.That(screen.Status).IsEqualTo("PR #12: 2 GitHub threads");
    }

    [Test]
    public async Task WithoutAPrHHasNothingToShow()
    {
        // Arrange
        var (screen, _) = Start(new Host { Loads = new([GitHubReviewLoad.None]) });

        // Act
        Press(screen, 'H');

        // Assert
        await Assert.That(screen.Status).IsEqualTo("No pull request comments: R loads them from GitHub");
    }

    [Test]
    public async Task ATurnReviewLeavesGitHubAlone()
    {
        // Arrange
        var (screen, host) = Start(turn: "the turn's start");

        // Act
        Press(screen, 'R');

        // Assert
        await Assert.That(host.GitHubLoads).IsEqualTo(0);
        await Assert.That(screen.Status).IsEqualTo("This review shows one agent turn: pull request comments are in Compare with main");
    }

    [Test]
    public async Task ThePaneListsNotesOnNoLineAboveTheRest()
    {
        // Arrange
        var notes = new ComparePane(new InlineBackground());
        notes.Show(new CompareSide("a", "l", TextDocument.FromText("x\n")), new CompareSide("a", "r", TextDocument.FromText("y\n")));

        // Act
        notes.SetNotes([new CompareNote(1, -1, -1, "GitHub · z file", "about the file", true, " x hide ", Remote: true), new CompareNote(2, -1, 0, "L1", "local", false)]);
        var frame = new Frame(100, 12);
        notes.Render(frame, 0, 0, 100, 12);
        string text = frame.AllText();

        // Assert
        await Assert.That(text).Contains("Not on the current diff  ·  1 comment");
        await Assert.That(text).Contains("GitHub · z file  about the file");
        await Assert.That(text).Contains("L1  local");
    }
}
