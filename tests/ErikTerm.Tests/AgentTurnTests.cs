using ErikTerm.App.Agents;
using ErikTerm.App.Compare;
using ErikTerm.Ui.AgentStatus;
using ErikTerm.Ui.Compare;

namespace ErikTerm.Tests;

/// <summary>"What did this agent change?": turn snapshots, their diff and undo, against real git in temp repositories.</summary>
public class AgentTurnTests
{
    private const string RefDir = "refs/erikterm/turns/1-7";

    /// <summary>A committed a.txt, b.txt and gone.txt, an uncommitted change to b.txt and an untracked notes.txt: the turn starts here.</summary>
    private static TempRepo StartingRepo()
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "a\n");
        repo.Write("b.txt", "b\n");
        repo.Write("gone.txt", "gone\n");
        repo.Write(".gitignore", "*.log\n");
        repo.CommitAll("base");
        repo.Write("b.txt", "b, edited before the turn\n");
        repo.Write("notes.txt", "the user's untracked notes\n");
        return repo;
    }

    /// <summary>What the agent does in its turn: a modified, an added, a deleted and an untracked file deleted.</summary>
    private static void AgentTurn(TempRepo repo)
    {
        repo.Write("a.txt", "a, changed by the agent\n");
        repo.Write("src/new.txt", "added by the agent\n");
        File.Delete(Path.Combine(repo.Dir, "gone.txt"));
        File.Delete(Path.Combine(repo.Dir, "notes.txt"));
        repo.Write("build.log", "ignored\n");
    }

    [Test]
    public async Task SnapshotRecordsTheWorkingTreeWithoutTouchingTheIndexOrBranches()
    {
        // Arrange
        using var repo = StartingRepo();
        string status = repo.Git("status", "--porcelain");
        string head = repo.Git("rev-parse", "HEAD");
        byte[] index = File.ReadAllBytes(Path.Combine(repo.Dir, ".git", "index"));

        // Act
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1);

        // Assert
        await Assert.That(snapshot).IsNotNull();
        await Assert.That(snapshot!.Ref).IsEqualTo(RefDir + "/1");
        await Assert.That(repo.Git("rev-parse", snapshot.Ref).Trim()).IsEqualTo(snapshot.Tree);
        await Assert.That(repo.Git("show", $"{snapshot.Tree}:b.txt")).IsEqualTo("b, edited before the turn\n");
        await Assert.That(repo.Git("show", $"{snapshot.Tree}:notes.txt")).IsEqualTo("the user's untracked notes\n");
        await Assert.That(repo.Git("status", "--porcelain")).IsEqualTo(status);
        await Assert.That(repo.Git("rev-parse", "HEAD")).IsEqualTo(head);
        await Assert.That(File.ReadAllBytes(Path.Combine(repo.Dir, ".git", "index"))).IsEquivalentTo(index);
    }

    [Test]
    public async Task ASnapshotSurvivesGarbageCollection()
    {
        // Arrange
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;

        // Act
        repo.Git("gc", "-q", "--prune=now");

        // Assert
        await Assert.That(repo.Git("cat-file", "-t", snapshot.Tree).Trim()).IsEqualTo("tree");
    }

    [Test]
    public async Task NothingChangedSinceTheLastSnapshotReusesIt()
    {
        // Arrange
        using var repo = StartingRepo();
        var first = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;

        // Act
        var second = AgentTurnGit.Take(repo.Dir, RefDir, 2, first);

        // Assert
        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(AgentTurnGit.Refs(repo.Dir, RefDir)).IsEquivalentTo([RefDir + "/1"]);
    }

    [Test]
    public async Task ChangesListModifiedAddedDeletedAndUntrackedFiles()
    {
        // Arrange
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;
        AgentTurn(repo);

        // Act
        var files = AgentTurnGit.Changes(repo.Dir, snapshot.Tree)!;

        // Assert
        await Assert.That(files.Select(f => (f.Path, f.Change))).IsEquivalentTo(new[]
        {
            ("a.txt", ReviewChange.Modified),
            ("gone.txt", ReviewChange.Deleted),
            ("notes.txt", ReviewChange.Deleted),
            ("src/new.txt", ReviewChange.Added),
        });
        await Assert.That(files.Single(f => f.Path == "a.txt").Added).IsEqualTo(1);
    }

    [Test]
    public async Task ChangesBeforeTheTurnAreNotTheAgents()
    {
        // Arrange
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;

        // Act
        var files = AgentTurnGit.Changes(repo.Dir, snapshot.Tree)!;

        // Assert
        await Assert.That(files).IsEmpty();
    }

    [Test]
    public async Task UndoRestoresExactlyTheTurnsFiles()
    {
        // Arrange
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;
        AgentTurn(repo);
        var files = AgentTurnGit.Changes(repo.Dir, snapshot.Tree)!;
        repo.Write("b.txt", "edited by the user after the comparison\n"); // not in the list: left alone
        byte[] index = File.ReadAllBytes(Path.Combine(repo.Dir, ".git", "index"));

        // Act
        var result = AgentTurnGit.Undo(repo.Dir, snapshot.Tree, files);

        // Assert
        await Assert.That(result.Error).IsNull();
        await Assert.That(result.Restored).IsEqualTo(3);
        await Assert.That(result.Deleted).IsEqualTo(1);
        await Assert.That(repo.Read("a.txt")).IsEqualTo("a\n");
        await Assert.That(repo.Read("gone.txt")).IsEqualTo("gone\n");
        await Assert.That(repo.Read("notes.txt")).IsEqualTo("the user's untracked notes\n");
        await Assert.That(repo.Exists("src/new.txt")).IsFalse();
        await Assert.That(repo.Read("b.txt")).IsEqualTo("edited by the user after the comparison\n");
        await Assert.That(repo.Exists("build.log")).IsTrue();
        await Assert.That(File.ReadAllBytes(Path.Combine(repo.Dir, ".git", "index"))).IsEquivalentTo(index);
    }

    [Test]
    public async Task UndoNeverDeletesOutsideTheRepository()
    {
        // Arrange: a file next to the repository, named by a path that climbs out of it
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;
        string outside = Path.Combine(Path.GetDirectoryName(repo.Dir)!, "outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "keep me");
        ReviewFile[] files = [new("../" + Path.GetFileName(outside), null, ReviewChange.Added), new(outside, null, ReviewChange.Added)];

        // Act
        var result = AgentTurnGit.Undo(repo.Dir, snapshot.Tree, files);

        // Assert
        await Assert.That(File.Exists(outside)).IsTrue();
        await Assert.That(result.Deleted).IsEqualTo(0);
        await Assert.That(result.Error).Contains("outside the repository");
        File.Delete(outside);
    }

    [Test]
    public async Task UndoLeavesCommitsAndBranchesAlone()
    {
        // Arrange
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;
        repo.Write("a.txt", "committed by the agent\n");
        repo.Git("add", "a.txt");
        repo.Git("commit", "-q", "-m", "agent");
        string head = repo.Git("rev-parse", "HEAD");
        var files = AgentTurnGit.Changes(repo.Dir, snapshot.Tree)!;

        // Act
        AgentTurnGit.Undo(repo.Dir, snapshot.Tree, files);

        // Assert
        await Assert.That(repo.Read("a.txt")).IsEqualTo("a\n");
        await Assert.That(repo.Git("rev-parse", "HEAD")).IsEqualTo(head);
    }

    [Test]
    public async Task PruneKeepsOnlyTheGivenRefs()
    {
        // Arrange
        using var repo = StartingRepo();
        var refs = new List<string>();
        for (int n = 1; n <= 4; n++)
        {
            repo.Write("a.txt", $"turn {n}\n");
            refs.Add(AgentTurnGit.Take(repo.Dir, RefDir, n)!.Ref);
        }

        // Act
        AgentTurnGit.Prune(repo.Dir, RefDir, refs[2..]);

        // Assert
        await Assert.That(AgentTurnGit.Refs(repo.Dir, RefDir)).IsEquivalentTo(refs[2..]);
    }

    [Test]
    public async Task PruneWithNothingToKeepRemovesThePanesRefsOnly()
    {
        // Arrange
        using var repo = StartingRepo();
        AgentTurnGit.Take(repo.Dir, RefDir, 1);
        const string other = "refs/erikterm/turns/1-8";
        AgentTurnGit.Take(repo.Dir, other, 1);

        // Act
        AgentTurnGit.Prune(repo.Dir, RefDir, []);

        // Assert
        await Assert.That(AgentTurnGit.Refs(repo.Dir, RefDir)).IsEmpty();
        await Assert.That(AgentTurnGit.Refs(repo.Dir, other)).IsEquivalentTo([other + "/1"]);
    }

    [Test]
    public async Task PruneOrphansRemovesRefsOfProcessesThatAreGone()
    {
        // Arrange
        using var repo = StartingRepo();
        string mine = AgentTurnGit.PaneRefDir(Environment.ProcessId, 3);
        string gone = AgentTurnGit.PaneRefDir(int.MaxValue - 1, 3); // no such process
        AgentTurnGit.Take(repo.Dir, mine, 1);
        AgentTurnGit.Take(repo.Dir, gone, 1);

        // Act
        AgentTurnGit.PruneOrphans(repo.Dir, Environment.ProcessId);

        // Assert
        await Assert.That(AgentTurnGit.Refs(repo.Dir, AgentTurnGit.RefRoot)).IsEquivalentTo([mine + "/1"]);
    }

    [Test]
    public async Task OutsideARepositoryThereIsNoSnapshot()
    {
        // Arrange
        var dir = Directory.CreateTempSubdirectory("etturn");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "a.txt"), "a\n");

            // Act
            var snapshot = AgentTurnGit.Take(dir.FullName, RefDir, 1);

            // Assert
            await Assert.That(snapshot).IsNull();
        }
        finally { dir.Delete(recursive: true); }
    }

    [Test]
    public async Task AnEmptyRepositoryCanBeSnapshotted()
    {
        // Arrange
        using var repo = new TempRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;
        repo.Write("first.txt", "1\n");

        // Act
        var files = AgentTurnGit.Changes(repo.Dir, snapshot.Tree)!;

        // Assert
        await Assert.That(files.Select(f => (f.Path, f.Change))).IsEquivalentTo(new[] { ("first.txt", ReviewChange.Added) });
    }

    [Test]
    public async Task TheTurnReviewShowsTheTurnsChanges()
    {
        // Arrange
        using var repo = StartingRepo();
        var snapshot = AgentTurnGit.Take(repo.Dir, RefDir, 1)!;
        AgentTurn(repo);
        var source = new GitReviewSource(repo.Dir, new ReviewTurn(snapshot.Tree, "the turn's start"));

        // Act
        var review = source.Load(null);
        var (left, right) = source.Sides(review, review.WithUncommitted.Single(f => f.Path == "a.txt"), new ReviewScope(ReviewScopeKind.Uncommitted));

        // Assert
        await Assert.That(review.State).IsEqualTo(ReviewState.Ok);
        await Assert.That(review.Turn).IsEqualTo("the turn's start");
        await Assert.That(review.WithUncommitted.Select(f => f.Path)).IsEquivalentTo(["a.txt", "gone.txt", "notes.txt", "src/new.txt"]);
        await Assert.That(left.Document!.RawLines[0]).IsEqualTo("a\n");
        await Assert.That(right.Document!.RawLines[0]).IsEqualTo("a, changed by the agent\n");
    }

    [Test]
    public async Task TheTurnReviewSaysWhenTheSnapshotIsGone()
    {
        // Arrange
        using var repo = StartingRepo();
        var source = new GitReviewSource(repo.Dir, new ReviewTurn("0123456789abcdef0123456789abcdef01234567", "the turn's start"));

        // Act
        var review = source.Load(null);

        // Assert
        await Assert.That(review.State).IsNotEqualTo(ReviewState.Ok);
        await Assert.That(review.Problem).Contains("gone");
    }
}

/// <summary>When a turn starts, the per-pane snapshot list and the undo question's words.</summary>
public class AgentTurnRuleTests
{
    [Test]
    [Arguments(AgentState.Idle, true)]
    [Arguments(AgentState.Done, true)]
    [Arguments(AgentState.None, true)]
    [Arguments(AgentState.Waiting, false)]
    public async Task WorkingStartsATurnOnlyFromRest(AgentState from, bool starts)
    {
        // Arrange
        var t = new AgentTransition(from, AgentState.Working, null, null, AgentSource.Osc7501);

        // Act
        bool result = AgentTurnRules.StartsTurn(t);

        // Assert
        await Assert.That(result).IsEqualTo(starts);
    }

    [Test]
    public async Task TheListKeepsTheLastFewAndKnowsTheTurnBefore()
    {
        // Arrange
        var turns = new AgentTurns();

        // Act
        List<string> keep = [];
        for (int n = 1; n <= AgentTurnGit.Keep + 2; n++) keep = turns.Add(new TurnSnapshot("/repo", $"tree{n}", $"refs/erikterm/turns/1-1/{n}", DateTime.Now));

        // Assert
        await Assert.That(turns.Snapshots.Count).IsEqualTo(AgentTurnGit.Keep);
        await Assert.That(turns.Last!.Tree).IsEqualTo($"tree{AgentTurnGit.Keep + 2}");
        await Assert.That(turns.BeforeLast!.Tree).IsEqualTo($"tree{AgentTurnGit.Keep + 1}");
        await Assert.That(keep).DoesNotContain("refs/erikterm/turns/1-1/1");
    }

    [Test]
    public async Task TheTurnBeforeMustBeInTheSameRepository()
    {
        // Arrange
        var turns = new AgentTurns();
        turns.Add(new TurnSnapshot("/one", "t1", "r1", DateTime.Now));

        // Act
        turns.Add(new TurnSnapshot("/two", "t2", "r2", DateTime.Now));

        // Assert
        await Assert.That(turns.BeforeLast).IsNull();
    }

    [Test]
    public async Task TheUndoQuestionListsWhatHappensToEachFile()
    {
        // Arrange
        ReviewFile[] files =
        [
            new("a.txt", null, ReviewChange.Modified),
            new("gone.txt", null, ReviewChange.Deleted),
            new("new.txt", null, ReviewChange.Added),
        ];

        // Act
        string question = AgentTurnText.UndoQuestion(files);
        string list = AgentTurnText.FileList(files);

        // Assert
        await Assert.That(question).IsEqualTo("Undo this turn's 3 files?");
        await Assert.That(list).IsEqualTo("restore a.txt, gone.txt  ·  delete new.txt");
    }
}
