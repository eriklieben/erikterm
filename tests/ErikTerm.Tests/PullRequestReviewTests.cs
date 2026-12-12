using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Worktrees;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.Compare;

namespace ErikTerm.Tests;

/// <summary>
/// git in a pull request's checkouts, as a test sees it: a folder is a repository when <see cref="Remotes"/> has its
/// <c>git config --get-regexp ^remote\..*\.url$</c> output; every call is kept.
/// </summary>
internal sealed class FakeGit
{
    public readonly Dictionary<string, string> Remotes = new(StringComparer.Ordinal);
    public readonly Dictionary<string, string> TopLevels = new(StringComparer.Ordinal);
    public readonly List<GitCall> Calls = [];
    public string PrRefs = "";
    public string? RemoteHead;
    public ToolResult FetchAnswer = Ok("");
    public ToolResult CloneAnswer = Ok("");

    public static ToolResult Ok(string stdout) => new(0, stdout, "", false, null);
    public static ToolResult Fail(string stderr = "fatal: not a git repository") => new(128, "", stderr, false, null);

    public ToolResult Run(GitCall call)
    {
        Calls.Add(call);
        return call.Args[0] switch
        {
            "config" => Remotes.TryGetValue(call.Cwd, out var remotes) ? Ok(remotes) : Fail(),
            "rev-parse" => Remotes.ContainsKey(call.Cwd) ? Ok(TopLevels.GetValueOrDefault(call.Cwd, call.Cwd) + "\n") : Fail(),
            "for-each-ref" => Ok(PrRefs),
            "update-ref" => Ok(""),
            "fetch" => FetchAnswer,
            "clone" => CloneAnswer,
            "symbolic-ref" => RemoteHead is { } head ? Ok(head + "\n") : Fail(),
            _ => Fail(),
        };
    }

    public IEnumerable<string[]> Of(string command) => Calls.Where(c => c.Args[0] == command).Select(c => c.Args);
}

/// <summary>
/// Reviewing a pull request in a local checkout: finding the checkout by its remotes, fetching it into
/// refs/erikterm/pr/N, the review's range, voting from the review (commands, questions), its keys, and cloning.
/// </summary>
public class PullRequestReviewTests
{
    private static InboxItem GitHubPr(int number = 42, string repo = "acme/app", string? head = "fix/parser", string? @base = "main", bool fork = false) => new()
    {
        Section = InboxSection.ReviewRequested, Repo = repo, Number = number, Title = "Fix the parser", Url = $"https://github.com/{repo}/pull/{number}",
        HeadBranch = head, BaseBranch = @base, CrossRepository = fork,
    };

    private static InboxItem AzurePr(int number = 128, string repo = "shop") => new()
    {
        Provider = InboxProvider.AzureDevOps, Section = InboxSection.ReviewRequested, Organization = "contoso", Project = "web", Repo = repo,
        Number = number, Title = "Cache the price list", HeadBranch = "feature/prices", BaseBranch = "develop",
    };

    // ---- Matching a checkout by its remotes ------------------------------------------------------------------------

    [Test]
    [Arguments("https://github.com/acme/app.git")]
    [Arguments("https://github.com/Acme/App")]
    [Arguments("git@github.com:acme/app.git")]
    [Arguments("ssh://git@github.com/acme/app.git")]
    public async Task AGitHubRemoteMatchesInEveryUrlFormAndCase(string url)
    {
        // Arrange
        string config = $"remote.origin.url {url}\n";

        // Act
        string? remote = PullRequestCheckouts.RemoteFor(config, GitHubPr());

        // Assert
        await Assert.That(remote).IsEqualTo("origin");
    }

    [Test]
    [Arguments("https://dev.azure.com/contoso/web/_git/shop")]
    [Arguments("https://me@dev.azure.com/Contoso/Web/_git/Shop")]
    [Arguments("git@ssh.dev.azure.com:v3/contoso/web/shop")]
    [Arguments("https://contoso.visualstudio.com/DefaultCollection/web/_git/shop")]
    [Arguments("contoso@vs-ssh.visualstudio.com:v3/contoso/web/shop")]
    public async Task AnAzureDevOpsRemoteMatchesInEveryUrlFormAndCase(string url)
    {
        // Arrange
        string config = $"remote.origin.url {url}\n";

        // Act
        string? remote = PullRequestCheckouts.RemoteFor(config, AzurePr());

        // Assert
        await Assert.That(remote).IsEqualTo("origin");
    }

    [Test]
    [Arguments("https://github.com/acme/lib.git")]
    [Arguments("https://gitlab.com/acme/app.git")]
    [Arguments("https://dev.azure.com/contoso/web/_git/app")]
    public async Task ARemoteOfAnotherRepositoryDoesNotMatch(string url)
    {
        // Arrange
        string config = $"remote.origin.url {url}\n";

        // Act
        string? remote = PullRequestCheckouts.RemoteFor(config, GitHubPr());

        // Assert
        await Assert.That(remote).IsNull();
    }

    [Test]
    public async Task OriginWinsOverUpstreamWhichWinsOverAnyOtherRemote()
    {
        // Arrange
        const string all = "remote.mine.url https://github.com/acme/app\nremote.upstream.url git@github.com:acme/app.git\nremote.origin.url https://github.com/acme/app.git\n";
        const string noOrigin = "remote.mine.url https://github.com/acme/app\nremote.upstream.url git@github.com:acme/app.git\n";
        const string fork = "remote.origin.url https://github.com/me/app\nremote.mine.url https://github.com/acme/app\n";

        // Act
        var picks = new[] { all, noOrigin, fork }.Select(c => PullRequestCheckouts.RemoteFor(c, GitHubPr())).ToList();

        // Assert
        await Assert.That(picks).IsEquivalentTo(new string?[] { "origin", "upstream", "mine" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task CandidatesComeInOrderEachOnceWithTheReposRootsNamesakeFirst()
    {
        // Arrange
        var checkouts = new PullRequestCheckouts(new FakeGit().Run, dir => dir == "/r" ? ["/r/aaa", "/r/app", "/r/zzz"] : []);
        var places = new PullRequestPlaces("/src/app", ["/src/lib", "/src/app/"], ["/home/me/notes", "/src/lib"], "/r");

        // Act
        var candidates = checkouts.Candidates(places, GitHubPr());

        // Assert
        await Assert.That(candidates).IsEquivalentTo(["/src/app", "/src/lib", "/home/me/notes", "/r/app", "/r/aaa", "/r/zzz"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task LocateTakesTheFirstFolderWithAMatchingRemoteAtItsTopLevel()
    {
        // Arrange
        var git = new FakeGit();
        git.Remotes["/src/lib"] = "remote.origin.url https://github.com/acme/lib\n";
        git.Remotes["/src/app/docs"] = "remote.origin.url git@github.com:acme/app.git\n";
        git.TopLevels["/src/app/docs"] = "/src/app";
        git.Remotes["/r/app"] = "remote.origin.url git@github.com:acme/app.git\n";
        var checkouts = new PullRequestCheckouts(git.Run);

        // Act
        var at = checkouts.Locate(GitHubPr(), ["/nowhere", "/src/lib", "/src/app/docs", "/r/app"]);

        // Assert
        await Assert.That(at).IsEqualTo(new PullRequestCheckoutAt("/src/app", "origin"));
        await Assert.That(git.Of("config").Count()).IsEqualTo(3); // it stops at the first match
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task ReposRootIsScannedOneLevelDeepForRepositories()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("etrepos");
        try
        {
            Directory.CreateDirectory(Path.Join(root.FullName, "app", ".git"));
            Directory.CreateDirectory(Path.Join(root.FullName, "worktree"));
            File.WriteAllText(Path.Join(root.FullName, "worktree", ".git"), "gitdir: elsewhere\n");
            Directory.CreateDirectory(Path.Join(root.FullName, "plain"));
            Directory.CreateDirectory(Path.Join(root.FullName, "plain", "nested", ".git"));

            // Act
            var found = new PullRequestCheckouts(new FakeGit().Run).ReposUnder(root.FullName, GitHubPr()).Select(Path.GetFileName).ToList();

            // Assert
            await Assert.That(found).IsEquivalentTo(new string?[] { "app", "worktree" }, CollectionOrdering.Matching);
        }
        finally { root.Delete(recursive: true); }
    }

    [Test]
    public async Task AReposRootThatIsntThereHasNoRepositories()
    {
        // Arrange
        string missing = Path.Join(Path.GetTempPath(), "etrepos-" + Guid.NewGuid().ToString("N"));

        // Act
        var found = new PullRequestCheckouts(new FakeGit().Run).ReposUnder(missing, GitHubPr()).ToList();

        // Assert
        await Assert.That(found).IsEmpty();
    }

    [Test]
    public async Task ATildeInReposRootIsTheHomeFolder()
    {
        // Arrange
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // Act
        string? expanded = PullRequestCheckouts.ExpandHome("~/Repository");

        // Assert
        await Assert.That(expanded).IsEqualTo(Path.Join(home, "Repository"));
        await Assert.That(PullRequestCheckouts.ExpandHome("  ")).IsNull();
    }

    // ---- Fetching ------------------------------------------------------------------------------------------------

    [Test]
    public async Task GitHubFetchesThePullRequestsHeadRefAndItsTarget()
    {
        // Act
        var args = PullRequestCheckouts.FetchArgs(azureDevOps: false, 42, "fix/parser", "origin", "main");

        // Assert
        await Assert.That(args).IsEquivalentTo(["fetch", "--no-tags", "--recurse-submodules=no", "--", "origin",
            "+refs/pull/42/head:refs/erikterm/pr/42", "+refs/heads/main:refs/remotes/origin/main"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AzureDevOpsFetchesTheSourceBranchAndItsTarget()
    {
        // Act
        var args = PullRequestCheckouts.FetchArgs(azureDevOps: true, 128, "feature/prices", "upstream", "develop");

        // Assert
        await Assert.That(args).IsEquivalentTo(["fetch", "--no-tags", "--recurse-submodules=no", "--", "upstream",
            "+refs/heads/feature/prices:refs/erikterm/pr/128", "+refs/heads/develop:refs/remotes/upstream/develop"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("-upload-pack=evil")]
    [Arguments("a:b")]
    [Arguments("a b")]
    [Arguments("x/../y")]
    [Arguments("")]
    public async Task ABranchThatCantBeFetchedSafelyIsRefused(string branch)
    {
        // Act
        var args = PullRequestCheckouts.FetchArgs(azureDevOps: true, 128, branch, "origin", "main");

        // Assert
        await Assert.That(args).IsNull();
    }

    [Test]
    public async Task FetchRemovesTheRefsOfPullRequestsNoLongerListedThenFetches()
    {
        // Arrange
        var git = new FakeGit { PrRefs = "refs/erikterm/pr/7\nrefs/erikterm/pr/42\nrefs/erikterm/pr/99\nrefs/erikterm/pr/notes\n" };
        var checkouts = new PullRequestCheckouts(git.Run);

        // Act
        var fetched = checkouts.Fetch(new PullRequestCheckoutAt("/src/app", "origin"), GitHubPr(), [7]);

        // Assert
        await Assert.That(fetched).IsEqualTo(new PullRequestFetch(null, "origin/main"));
        await Assert.That(git.Of("update-ref").Select(a => a[2])).IsEquivalentTo(["refs/erikterm/pr/99"]);
        await Assert.That(git.Calls.Single(c => c.Args[0] == "fetch").Network).IsTrue();
        await Assert.That(git.Calls.Select(c => c.Cwd).Distinct()).IsEquivalentTo(["/src/app"]);
    }

    [Test]
    public async Task WithoutTheTargetTheRemotesDefaultBranchIsTheBase()
    {
        // Arrange
        var git = new FakeGit { RemoteHead = "origin/trunk" };

        // Act
        var fetched = new PullRequestCheckouts(git.Run).Fetch(new PullRequestCheckoutAt("/src/app", "origin"), GitHubPr(@base: null), []);

        // Assert
        await Assert.That(fetched.Base).IsEqualTo("origin/trunk");
        await Assert.That(git.Of("fetch").Single()).DoesNotContain("+refs/heads/:refs/remotes/origin/");
    }

    [Test]
    public async Task AFailedFetchSaysWhyInGitsFirstLine()
    {
        // Arrange
        var git = new FakeGit { FetchAnswer = FakeGit.Fail("fatal: couldn't find remote ref refs/pull/42/head\nmore") };

        // Act
        var fetched = new PullRequestCheckouts(git.Run).Fetch(new PullRequestCheckoutAt("/src/app", "origin"), GitHubPr(), []);

        // Assert
        await Assert.That(fetched.Error).IsEqualTo("fatal: couldn't find remote ref refs/pull/42/head");
    }

    [Test]
    public async Task StaleRefsAreThoseOfUnlistedPullRequestsOnly()
    {
        // Act
        var stale = PullRequestCheckouts.StaleRefs("refs/erikterm/pr/1\nrefs/erikterm/pr/2\nrefs/heads/main\nrefs/erikterm/pr/x\n", new HashSet<int> { 2 });

        // Assert
        await Assert.That(stale).IsEquivalentTo(["refs/erikterm/pr/1"]);
    }

    [Test]
    public async Task TheReviewArgumentsNameThePullRequestItsHeadRemoteAndBase()
    {
        // Arrange
        var at = new PullRequestCheckoutAt("/src/app", "upstream");

        // Act
        var github = PullRequestCheckouts.ReviewArgs(GitHubPr(fork: true), "acme/app", at, "upstream/main");
        var azure = PullRequestCheckouts.ReviewArgs(AzurePr(), PullRequestCheckouts.RepoSpec(AzurePr())!, at, "upstream/develop");

        // Assert
        await Assert.That(github).IsEquivalentTo(["review", "--pr", "42", "--pr-repo", "acme/app", "--pr-title", "Fix the parser", "--pr-head", "fix/parser",
            "--pr-remote", "upstream", "--base", "upstream/main", "--pr-fork"], CollectionOrdering.Matching);
        await Assert.That(azure[4]).IsEqualTo("contoso/web/shop");
    }

    [Test]
    public async Task TheReviewParsesItsPullRequestArguments()
    {
        // Act
        var parsed = ReviewTool.Parse(["--pr", "128", "--pr-repo", "contoso/web/shop", "--pr-title", "Cache\nprices", "--pr-head", "feature/prices",
            "--pr-remote", "origin", "--base", "origin/develop"], out string? unknown);
        var incomplete = ReviewTool.Parse(["--pr", "128", "--base", "origin/main"], out string? why);

        // Assert
        await Assert.That(unknown).IsNull();
        await Assert.That(parsed!.PullRequest).IsEqualTo(new ReviewPullRequest("contoso/web/shop", 128, "Cache prices", "feature/prices", "origin", "origin/develop"));
        await Assert.That(parsed.PullRequest!.Label).IsEqualTo("web/shop !128");
        await Assert.That(incomplete).IsNull();
        await Assert.That(why).StartsWith("--pr");
    }

    // ---- The review's range, in a real repository ------------------------------------------------------------------

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task APullRequestsReviewComparesItsFetchedHeadFromTheMergeBaseWithoutTheWorkingTree()
    {
        // Arrange
        using var repo = new TempRepo();
        repo.Write("a.txt", "one\n");
        repo.CommitAll("base");
        repo.Git("switch", "-q", "-c", "contributor");
        repo.Write("pr.txt", "from the pull request\n");
        repo.CommitAll("the pull request");
        repo.Git("update-ref", "refs/erikterm/pr/5", "HEAD");
        repo.Git("update-ref", "refs/remotes/origin/main", "main");
        repo.Git("switch", "-q", "main");
        repo.Write("main-only.txt", "later on main\n");
        repo.CommitAll("on main");
        repo.Git("update-ref", "refs/remotes/origin/main", "main");
        repo.Write("a.txt", "an edit you haven't committed\n");
        repo.Write("untracked.txt", "yours\n");
        var pr = new ReviewPullRequest("acme/app", 5, "Add pr.txt", "contributor", "origin", "origin/main");

        // Act
        var snapshot = new GitReviewSource(repo.Dir, pullRequest: pr).Load(null);

        // Assert
        await Assert.That(snapshot.State).IsEqualTo(ReviewState.Ok);
        await Assert.That(snapshot.Committed.Select(f => f.Path)).IsEquivalentTo(["pr.txt"]);
        await Assert.That(snapshot.WithUncommitted.Select(f => f.Path)).IsEquivalentTo(["pr.txt"]);
        await Assert.That(snapshot.UncommittedCount).IsEqualTo(0);
        await Assert.That(snapshot.Commits.Select(c => c.Subject)).IsEquivalentTo(["the pull request"]);
        await Assert.That(snapshot.Base).IsEqualTo("origin/main");
        await Assert.That(snapshot.PullRequest).IsEqualTo(pr);
        await Assert.That(repo.Git("symbolic-ref", "--short", "HEAD").Trim()).IsEqualTo("main"); // your branch stays checked out
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task APullRequestNotFetchedYetSaysSoAndKeepsItsKeys()
    {
        // Arrange
        using var repo = new TempRepo();
        repo.Write("a.txt", "one\n");
        repo.CommitAll("base");
        var pr = new ReviewPullRequest("acme/app", 6, "Gone", "x", "origin", "origin/main");

        // Act
        var snapshot = new GitReviewSource(repo.Dir, pullRequest: pr).Load(null);

        // Assert
        await Assert.That(snapshot.State).IsNotEqualTo(ReviewState.Ok);
        await Assert.That(snapshot.Problem).Contains("F fetches it");
        await Assert.That(snapshot.PullRequest).IsEqualTo(pr);
    }

    private const string Branch = "feature/x";

    private static string Oid(TempRepo repo, string rev) => repo.Git("rev-parse", rev).Trim();

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task FInAPullRequestsReviewFetchesItsHeadAndTargetFromItsRemote()
    {
        // Arrange: the host's repository with a pull request's head (GitHub's refs/pull/N/head) and an Azure DevOps branch.
        using var host = new TempRepo();
        host.Write("a.txt", "one\n");
        host.CommitAll("base");
        host.Git("branch", "-M", "main");
        host.Git("switch", "-q", "-c", Branch);
        host.Write("pr.txt", "from the pull request\n");
        host.CommitAll("the pull request");
        host.Git("update-ref", "refs/pull/9/head", "HEAD");
        host.Git("switch", "-q", "main");
        using var checkout = new TempRepo();
        checkout.Git("remote", "add", "upstream", host.Dir);
        var github = new ReviewPullRequest("acme/app", 9, "Add pr.txt", Branch, "upstream", "upstream/main");
        var azure = new ReviewPullRequest("contoso/web/app", 10, "Add pr.txt", Branch, "upstream", "upstream/main");
        var snapshot = new ReviewSnapshot { State = ReviewState.Ok, Root = checkout.Dir, Base = "upstream/main" };

        // Act
        string? githubError = new GitReviewSource(checkout.Dir, pullRequest: github).Fetch(snapshot with { PullRequest = github });
        string? azureError = new GitReviewSource(checkout.Dir, pullRequest: azure).Fetch(snapshot with { PullRequest = azure });

        // Assert
        string head = Oid(host, Branch);
        await Assert.That(githubError).IsNull();
        await Assert.That(azureError).IsNull();
        await Assert.That(Oid(checkout, "refs/erikterm/pr/9")).IsEqualTo(head);
        await Assert.That(Oid(checkout, "refs/erikterm/pr/10")).IsEqualTo(head);
        await Assert.That(Oid(checkout, "refs/remotes/upstream/main")).IsEqualTo(Oid(host, "main"));
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task FInAPullRequestsReviewSaysWhyItCouldntFetch()
    {
        // Arrange: a remote that isn't there, and a pull request whose remote can't be in a refspec.
        using var checkout = new TempRepo();
        checkout.Git("remote", "add", "origin", Path.Join(checkout.Dir, "no-such-remote"));
        var pr = new ReviewPullRequest("acme/app", 9, "t", "fix", "origin", "origin/main");
        var odd = pr with { Remote = "-oops" };
        var snapshot = new ReviewSnapshot { State = ReviewState.Ok, Root = checkout.Dir, Base = "origin/main" };

        // Act
        string? missing = new GitReviewSource(checkout.Dir, pullRequest: pr).Fetch(snapshot with { PullRequest = pr });
        string? refused = new GitReviewSource(checkout.Dir, pullRequest: odd).Fetch(snapshot with { PullRequest = odd });

        // Assert
        await Assert.That(missing).IsNotNull();
        await Assert.That(missing!).DoesNotContain("\n");
        await Assert.That(refused).IsEqualTo("acme/app #9 can't be fetched from here");
    }

    // ---- Voting --------------------------------------------------------------------------------------------------

    private static PullRequestVote Vote(string repo, ReviewVote vote, string? text = null)
    {
        var parsed = PullRequestVotes.From(new IpcRequest { Command = "pr-vote", Repository = repo, PullRequest = 42, Title = "Fix it", Vote = PullRequestVotes.Name(vote), Text = text }, out string? error);
        return parsed ?? throw new InvalidOperationException(error);
    }

    [Test]
    public async Task GitHubApprovesAndRequestsChangesThroughGhPrReview()
    {
        // Act
        var approve = PullRequestVotes.Argv(Vote("acme/app", ReviewVote.Approve));
        var changes = PullRequestVotes.Argv(Vote("acme/app", ReviewVote.WaitForAuthor, "Please add a test"));

        // Assert
        await Assert.That(approve).IsEquivalentTo(["gh", "pr", "review", "42", "-R", "acme/app", "--approve"], CollectionOrdering.Matching);
        await Assert.That(changes).IsEquivalentTo(["gh", "pr", "review", "42", "-R", "acme/app", "--request-changes", "-b", "Please add a test"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(ReviewVote.Approve, "approve")]
    [Arguments(ReviewVote.WaitForAuthor, "wait-for-author")]
    [Arguments(ReviewVote.Reject, "reject")]
    public async Task AzureDevOpsVotesThroughAzReposPrSetVote(ReviewVote vote, string name)
    {
        // Act
        var argv = PullRequestVotes.Argv(Vote("contoso/web/shop", vote));

        // Assert
        await Assert.That(argv).IsEquivalentTo(["az", "repos", "pr", "set-vote", "--id", "42", "--vote", name, "--org", "https://dev.azure.com/contoso",
            "--detect", "false", "--only-show-errors", "--output", "json"], CollectionOrdering.Matching);
        await Assert.That(argv).DoesNotContain("--bypass-policy");
    }

    [Test]
    [Arguments("acme/app", "reject", null, "GitHub has no reject")]
    [Arguments("acme/app", "wait-for-author", "  ", "needs a message")]
    [Arguments("acme/app", "merge", null, "unknown vote")]
    [Arguments("-x/app", "approve", null, "not a GitHub repository")]
    [Arguments("acme", "approve", null, "needs the repository")]
    public async Task AVoteThatCantBeCastIsRefusedWithAReason(string repo, string vote, string? text, string reason)
    {
        // Act
        var parsed = PullRequestVotes.From(new IpcRequest { Command = "pr-vote", Repository = repo, PullRequest = 42, Vote = vote, Text = text }, out string? error);

        // Assert
        await Assert.That(parsed).IsNull();
        await Assert.That(error).Contains(reason);
    }

    [Test]
    [Arguments("acme/app", ReviewVote.Approve, "Approve acme/app #42?", "Approve", "Approved acme/app #42", InboxVote.Approved)]
    [Arguments("acme/app", ReviewVote.WaitForAuthor, "Request changes on acme/app #42?", "Request Changes", "Requested changes on acme/app #42", InboxVote.ChangesRequested)]
    [Arguments("contoso/web/shop", ReviewVote.Approve, "Approve web/shop !42?", "Approve", "Approved web/shop !42", InboxVote.Approved)]
    [Arguments("contoso/web/shop", ReviewVote.WaitForAuthor, "Wait for the author on web/shop !42?", "Wait for Author", "Waiting for the author on web/shop !42", InboxVote.WaitingForAuthor)]
    [Arguments("contoso/web/shop", ReviewVote.Reject, "Reject web/shop !42?", "Reject", "Rejected web/shop !42", InboxVote.Rejected)]
    public async Task EachVoteHasItsQuestionButtonToastAndKeptVote(string repo, ReviewVote vote, string question, string button, string done, string kept)
    {
        // Arrange
        var v = Vote(repo, vote, vote == ReviewVote.WaitForAuthor ? "Add a test" : null);

        // Act
        string[] said = [PullRequestVotes.Question(v), PullRequestVotes.Button(v), PullRequestVotes.Done(v), PullRequestVotes.MyVote(v)];

        // Assert
        await Assert.That(said).IsEquivalentTo([question, button, done, kept], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheQuestionNamesTheVoteAndTheCommandIsQuotedLikeAShell()
    {
        // Arrange
        var changes = Vote("acme/app", ReviewVote.WaitForAuthor, "Don't merge yet");
        var wait = Vote("contoso/web/shop", ReviewVote.WaitForAuthor);

        // Act
        string question = PullRequestVotes.Question(changes), button = PullRequestVotes.Button(changes);
        string command = PullRequestVotes.CommandText(PullRequestVotes.Argv(changes));

        // Assert
        await Assert.That(question).IsEqualTo("Request changes on acme/app #42?");
        await Assert.That(button).IsEqualTo("Request Changes");
        await Assert.That(command).IsEqualTo("gh pr review 42 -R acme/app --request-changes -b 'Don'\\''t merge yet'");
        await Assert.That(PullRequestVotes.Question(wait)).IsEqualTo("Wait for the author on web/shop !42?");
        await Assert.That(PullRequestVotes.MyVote(wait)).IsEqualTo(InboxVote.WaitingForAuthor);
        await Assert.That(PullRequestVotes.MyVote(changes)).IsEqualTo(InboxVote.ChangesRequested);
    }

    [Test]
    public async Task TheReviewAsksErikTermWithTheVoteAndForAWorktreeOfTheBranch()
    {
        // Arrange
        var sent = new List<IpcRequest>();
        var host = new ReviewPullRequestHost((_, request) => { sent.Add(request); return IpcResponse.Success(); }, "/run/fake.sock");
        var pr = new ReviewPullRequest("acme/app", 42, "Fix it", "fix/parser", "upstream", "upstream/main");

        // Act
        string? voted = host.Vote(pr, ReviewVote.WaitForAuthor, "Add a test");
        string? worktree = host.Worktree(pr, "/src/app");
        string? forked = host.Worktree(pr with { Fork = true }, "/src/app");

        // Assert
        await Assert.That(new[] { voted, worktree, forked }.All(p => p is null)).IsTrue();
        await Assert.That((sent[0].Command, sent[0].Repository, sent[0].PullRequest, sent[0].Vote, sent[0].Text)).IsEqualTo(("pr-vote", "acme/app", 42, "wait-for-author", "Add a test"));
        await Assert.That((sent[1].Command, sent[1].Cwd, sent[1].PullRequest, sent[1].Branch, sent[1].Remote)).IsEqualTo(("new-worktree", "/src/app", 42, "fix/parser", "upstream"));
        await Assert.That((sent[2].PullRequest, sent[2].Branch, sent[2].Base)).IsEqualTo(((int?)null, "pr-42", "refs/erikterm/pr/42"));
    }

    [Test]
    public async Task AWorktreeFromTheReviewUsesTheRemoteItNamesWithoutLookingItUp()
    {
        // Arrange
        var request = new IpcRequest { Command = "new-worktree", PullRequest = 128, Branch = "feature/prices", Remote = "upstream", Title = "Cache" };
        const string remotes = "remote.origin.url https://dev.azure.com/me/web/_git/shop\nremote.upstream.url https://dev.azure.com/contoso/web/_git/shop\n";

        // Act
        var linked = WindowWorktrees<ErikTerm.App.Panes.Pane>.ReviewedPullRequest(request);
        string? named = WorktreeGit.RemoteOf(remotes, new PullRequestCheckout(128, "feature/prices", "", "upstream"));
        string? missing = WorktreeGit.RemoteOf(remotes, new PullRequestCheckout(128, "feature/prices", "", "fork"));

        // Assert
        await Assert.That(linked).IsEqualTo(new GitHubItem(GitHubItemKind.PullRequest, 128, "Cache", "", "", "OPEN", "feature/prices"));
        await Assert.That(named).IsEqualTo("upstream");
        await Assert.That(missing).IsNull();
    }

    // ---- Cloning ------------------------------------------------------------------------------------------------

    [Test]
    public async Task ACloneGoesIntoReposRootWithGhOnGitHubAndGitOnAzureDevOps()
    {
        // Act
        string? githubDir = PullRequestCheckouts.CloneDirectory("/r", GitHubPr());
        var github = PullRequestCheckouts.CloneArgv(GitHubPr(), githubDir!);
        var azure = PullRequestCheckouts.CloneArgv(AzurePr(repo: "pricing service"), "/r/pricing service");

        // Assert
        await Assert.That(githubDir).IsEqualTo(Path.Join("/r", "app"));
        await Assert.That(github).IsEquivalentTo(["gh", "repo", "clone", "acme/app", Path.Join("/r", "app")], CollectionOrdering.Matching);
        await Assert.That(azure).IsEquivalentTo(["git", "clone", "--", "https://dev.azure.com/contoso/web/_git/pricing%20service", "/r/pricing service"], CollectionOrdering.Matching);
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task CloneRunsGhForGitHubAndGitInReposRootForAzureDevOps()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("etclone");
        try
        {
            string reposRoot = Path.Join(root.FullName, "repos");
            var git = new FakeGit();
            var tools = new List<string[]>();
            var checkouts = new PullRequestCheckouts(git.Run, tool: (argv, _) => { tools.Add(argv); return FakeGit.Ok(""); });

            // Act
            var github = checkouts.Clone(GitHubPr(), reposRoot);
            var azure = checkouts.Clone(AzurePr(), reposRoot);

            // Assert
            await Assert.That(github).IsEqualTo((new PullRequestCheckoutAt(Path.Join(reposRoot, "app"), "origin"), (string?)null));
            await Assert.That(azure).IsEqualTo((new PullRequestCheckoutAt(Path.Join(reposRoot, "shop"), "origin"), (string?)null));
            await Assert.That(Directory.Exists(reposRoot)).IsTrue();
            await Assert.That(tools.Single()).IsEquivalentTo(["gh", "repo", "clone", "acme/app", Path.Join(reposRoot, "app")], CollectionOrdering.Matching);
            var clone = git.Calls.Single();
            await Assert.That(clone.Cwd).IsEqualTo(reposRoot);
            await Assert.That(clone.Network).IsTrue();
            await Assert.That(clone.Args).IsEquivalentTo(["clone", "--", "https://dev.azure.com/contoso/web/_git/shop", Path.Join(reposRoot, "shop")], CollectionOrdering.Matching);
        }
        finally { root.Delete(recursive: true); }
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task CloneLeavesAFolderThatIsThereAloneAndSaysWhyAFailedCloneFailed()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("etclone");
        try
        {
            Directory.CreateDirectory(Path.Join(root.FullName, "app"));
            ToolResult answer = default;
            var checkouts = new PullRequestCheckouts(new FakeGit().Run, tool: (_, _) => answer);
            var unnamed = GitHubPr(repo: "acme/..");

            // Act
            var there = checkouts.Clone(GitHubPr(), root.FullName);
            var bad = checkouts.Clone(unnamed, root.FullName);
            var outcomes = new List<string?>();
            foreach (var r in new ToolResult[]
            {
                new(-2, "", "", true, null),
                new(-1, "", "gh: not found", false, "gh: not found"),
                new(1, "", "Cloning into 'lib'...\nfatal: repository not found\n\n", false, null),
                new(1, "", "", false, null),
            })
            {
                answer = r;
                outcomes.Add(checkouts.Clone(GitHubPr(repo: "acme/lib"), root.FullName).Error);
            }

            // Assert
            await Assert.That(there.At).IsNull();
            await Assert.That(there.Error).IsEqualTo($"{Path.Join(root.FullName, "app")} is there already, but isn't a checkout of acme/app");
            await Assert.That(bad.Error).IsEqualTo($"acme/.. can't be cloned into {root.FullName}");
            await Assert.That(outcomes).IsEquivalentTo(new string?[] { "The clone timed out", "gh: not found", "fatal: repository not found", "The clone failed" }, CollectionOrdering.Matching);
        }
        finally { root.Delete(recursive: true); }
    }

    // ---- The setting -------------------------------------------------------------------------------------------

    [Test]
    public async Task ReposRootIsReadWithItsTildeExpanded()
    {
        // Act
        var settings = SettingsLoader.Parse("repos_root = \"~/Repository\"").Settings;
        var unset = SettingsLoader.Parse("").Settings;

        // Assert
        await Assert.That(settings.ReposRoot).IsEqualTo(SettingsLoader.ExpandHome("~/Repository"));
        await Assert.That(settings.ReposRoot).DoesNotStartWith("~");
        await Assert.That(unset.ReposRoot).IsNull();
    }

    [Test]
    public async Task ThePullRequestsTargetBranchComesFromBothHosts()
    {
        // Arrange
        var ado = new AdoInboxPr { PullRequestId = 5, SourceRefName = "refs/heads/feature/x", TargetRefName = "refs/heads/release/2.0" };

        // Act
        var item = AzureDevOpsInbox.PrItem(ado, new InboxAzureProject("contoso", "web", []), InboxSection.ReviewRequested);
        var github = GitHubInbox.Parse("""{"data":{"r0":{"nodes":[{"number":7,"title":"t","headRefName":"fix","baseRefName":"main","repository":{"nameWithOwner":"acme/app"}}]}}}""");

        // Assert
        await Assert.That(item.BaseBranch).IsEqualTo("release/2.0");
        await Assert.That(github!.Single().BaseBranch).IsEqualTo("main");
    }
}
