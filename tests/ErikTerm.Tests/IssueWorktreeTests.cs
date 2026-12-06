using ErikTerm.App.Cli;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>New Agent Worktree from an issue or PR: #123 in the prompt, gh's recorded answers, the form, the CLI flags and the PR checkout.</summary>
public class IssueWorktreeTests
{
    // Recorded from gh api repos/{owner}/{repo}/issues/N and gh pr view N --json number,title,headRefName,url,state,isCrossRepository.
    private const string IssueJson = """
        {"url":"https://api.github.com/repos/erik/term/issues/123","html_url":"https://github.com/erik/term/issues/123","number":123,
         "title":"Crash when the config file is empty","state":"open","user":{"login":"someone"},
         "body":"<!-- Describe the bug -->\r\nOpening erikterm with an empty\r\nconfig.toml crashes.\r\n\r\nSteps:\r\n1. touch config.toml","labels":[]}
        """;

    private const string PrIssueJson = """
        {"html_url":"https://github.com/erik/term/pull/45","number":45,"title":"Add the thing","state":"open","body":"Adds it.",
         "pull_request":{"url":"https://api.github.com/repos/erik/term/pulls/45","html_url":"https://github.com/erik/term/pull/45","merged_at":null}}
        """;

    private const string PrJson = """
        {"headRefName":"feat/the-thing","isCrossRepository":false,"number":45,"state":"OPEN","title":"Add the thing","url":"https://github.com/erik/term/pull/45"}
        """;

    private const string ForkPrJson = """
        {"headRefName":"main","isCrossRepository":true,"number":46,"state":"OPEN","title":"From a fork","url":"https://github.com/erik/term/pull/46"}
        """;

    private static GitHubItem Issue => GitHubIssues.FromJson(IssueJson, null)!;
    private static GitHubItem Pr => GitHubIssues.FromJson(PrIssueJson, PrJson)!;

    // ---- #123 in the prompt ----------------------------------------------------------------------------

    [Test]
    [Arguments("#123", 123, "")]
    [Arguments("#123 and also X", 123, "and also X")]
    [Arguments("  #7: keep the tests green", 7, "keep the tests green")]
    [Arguments("#42.", 42, "")]
    public async Task AReferenceAtTheStartIsFound(string prompt, int number, string rest)
    {
        // Act
        var reference = IssueLink.Parse(prompt);

        // Assert
        await Assert.That(reference).IsEqualTo(new IssueReference(number, rest));
    }

    [Test]
    [Arguments("fix #123")]
    [Arguments("#12abc")]
    [Arguments("#0")]
    [Arguments("#")]
    [Arguments("")]
    [Arguments("#1234567890")]
    public async Task NoReferenceOtherwise(string prompt)
    {
        // Act
        var reference = IssueLink.Parse(prompt);

        // Assert
        await Assert.That(reference).IsNull();
    }

    // ---- gh's JSON ---------------------------------------------------------------------------------

    [Test]
    public async Task AnIssueIsReadFromTheIssuesEndpoint()
    {
        // Act
        var item = GitHubIssues.FromJson(IssueJson, null);

        // Assert
        await Assert.That(GitHubIssues.IsPullRequest(IssueJson)).IsFalse();
        await Assert.That(item!.Kind).IsEqualTo(GitHubItemKind.Issue);
        await Assert.That(item.Number).IsEqualTo(123);
        await Assert.That(item.Title).IsEqualTo("Crash when the config file is empty");
        await Assert.That(item.Url).IsEqualTo("https://github.com/erik/term/issues/123");
    }

    [Test]
    public async Task APullRequestHasAPullRequestKeyAndTakesItsHeadFromPrView()
    {
        // Act
        bool isPr = GitHubIssues.IsPullRequest(PrIssueJson);
        var item = GitHubIssues.FromJson(PrIssueJson, PrJson);

        // Assert
        await Assert.That(isPr).IsTrue();
        await Assert.That(item!.Kind).IsEqualTo(GitHubItemKind.PullRequest);
        await Assert.That(item.HeadBranch).IsEqualTo("feat/the-thing");
        await Assert.That(item.CrossRepository).IsFalse();
        await Assert.That(item.Body).IsEqualTo("Adds it.");
    }

    [Test]
    [Arguments("{\"number\":45,\"pull_request\":{}}", null)]
    [Arguments("{\"number\":45,\"pull_request\":{}}", "{\"number\":45}")]
    [Arguments("not json", null)]
    [Arguments("{\"title\":\"no number\"}", null)]
    public async Task UnusableAnswersGiveNothing(string issueJson, string? prJson)
    {
        // Act
        var item = GitHubIssues.FromJson(issueJson, prJson);

        // Assert
        await Assert.That(item).IsNull();
    }

    [Test]
    public async Task AUrlThatIsNotHttpsIsDropped()
    {
        // Arrange
        const string json = "{\"number\":1,\"title\":\"t\",\"html_url\":\"javascript:alert(1)\"}";

        // Act
        var item = GitHubIssues.FromJson(json, null);

        // Assert
        await Assert.That(item!.Url).IsEqualTo("");
    }

    // ---- The lookup, with gh's answers recorded --------------------------------------------------------

    private static Func<string[], ToolResult> Gh(List<string[]> calls, params ToolResult[] answers)
    {
        var queue = new Queue<ToolResult>(answers);
        return argv => { calls.Add(argv); return queue.Dequeue(); };
    }

    private static ToolResult Answer(string json) => new(0, json, "", false, null);

    [Test]
    public async Task AnIssueTakesOneCall()
    {
        // Arrange
        var calls = new List<string[]>();

        // Act
        var found = GitHubIssues.Lookup(Gh(calls, Answer(IssueJson)), 123);

        // Assert
        await Assert.That(found.Item!.Number).IsEqualTo(123);
        await Assert.That(found.Error).IsNull();
        await Assert.That(calls.Count).IsEqualTo(1);
        await Assert.That(string.Join(' ', calls[0])).IsEqualTo("gh api repos/{owner}/{repo}/issues/123");
    }

    [Test]
    public async Task APullRequestTakesPrViewForItsBranch()
    {
        // Arrange
        var calls = new List<string[]>();

        // Act
        var found = GitHubIssues.Lookup(Gh(calls, Answer(PrIssueJson), Answer(PrJson)), 45, GitHubItemKind.PullRequest);

        // Assert
        await Assert.That(found.Item!.HeadBranch).IsEqualTo("feat/the-thing");
        await Assert.That(string.Join(' ', calls[1])).IsEqualTo("gh pr view 45 --json number,title,headRefName,url,state,isCrossRepository");
    }

    [Test]
    public async Task ALookupFailureIsTold()
    {
        // Act
        var notFound = GitHubIssues.Lookup(Gh([], new ToolResult(1, "", "gh: Not Found (HTTP 404)", false, null)), 9);
        var prFailed = GitHubIssues.Lookup(Gh([], Answer(PrIssueJson), new ToolResult(-1, "", "", true, null)), 45);
        var unreadable = GitHubIssues.Lookup(Gh([], Answer("[]")), 3);
        var fork = GitHubIssues.Lookup(Gh([], Answer(PrIssueJson), Answer(ForkPrJson)), 45);

        // Assert
        await Assert.That(notFound.Error).IsEqualTo("there is no issue or pull request #9 in this repository");
        await Assert.That(prFailed.Error).IsEqualTo("GitHub didn't answer in time");
        await Assert.That(unreadable.Error).IsEqualTo("gh's answer couldn't be read");
        await Assert.That(fork.Item).IsNull();
        await Assert.That(fork.Error!).Contains("from a fork");
    }

    // ---- Prompt and branch -----------------------------------------------------------------------------

    [Test]
    public async Task AnIssueGivesAFixPromptOnOneLine()
    {
        // Act
        string prompt = IssueLink.Prompt(Issue, "and also X");

        // Assert
        await Assert.That(prompt).IsEqualTo(
            "Fix #123: Crash when the config file is empty. The issue says: Opening erikterm with an empty config.toml crashes. Steps: 1. touch config.toml. and also X");
    }

    [Test]
    public async Task ALongBodyIsCutAtAWord()
    {
        // Arrange
        var item = Issue with { Body = string.Join(' ', Enumerable.Repeat("word", 1000)) };

        // Act
        string prompt = IssueLink.Prompt(item, "");

        // Assert
        await Assert.That(prompt).Contains("word word…");
        await Assert.That(prompt.Length).IsLessThan(IssueLink.MaxBodyChars + 120);
    }

    [Test]
    public async Task APullRequestPromptNamesThePrAndItsBranch()
    {
        // Act
        string prompt = IssueLink.Prompt(Pr, "");

        // Assert
        await Assert.That(prompt).IsEqualTo("Work on pull request #45 (branch feat/the-thing): Add the thing. The pull request says: Adds it.");
    }

    [Test]
    [Arguments("Crash when the config file is empty", 123, "123-crash-when-the-config-file-is-empty")]
    [Arguments("Ünïcode: «quotes» & stuff!", 9, "9-n-code-quotes-stuff")]
    [Arguments("日本語のみ", 5, "issue-5")]
    public async Task AnIssueBranchIsTheNumberAndTheSluggedTitle(string title, int number, string expected)
    {
        // Arrange
        var item = Issue with { Title = title, Number = number };

        // Act
        string branch = IssueLink.BranchFor(item);

        // Assert
        await Assert.That(branch).IsEqualTo(expected);
    }

    [Test]
    public async Task ALongTitleIsSluggedAtAWord()
    {
        // Arrange
        var item = Issue with { Title = string.Join(' ', Enumerable.Repeat("refactor", 20)) };

        // Act
        string branch = IssueLink.BranchFor(item);

        // Assert
        await Assert.That(branch).StartsWith("123-refactor-");
        await Assert.That(branch.EndsWith('-')).IsFalse();
        await Assert.That(branch.Length).IsLessThanOrEqualTo(4 + 48);
    }

    [Test]
    public async Task APullRequestBranchIsItsHead()
    {
        // Act
        string branch = IssueLink.BranchFor(Pr);

        // Assert
        await Assert.That(branch).IsEqualTo("feat/the-thing");
    }

    [Test]
    public async Task TheConfirmationShowsNumberTitleAndState()
    {
        // Act
        string issue = IssueLink.Confirmation(Issue with { State = "closed" });
        string pr = IssueLink.Confirmation(Pr);

        // Assert
        await Assert.That(issue).IsEqualTo("✓ #123 Crash when the config file is empty (closed)");
        await Assert.That(pr).IsEqualTo("✓ PR #45 Add the thing · branch feat/the-thing");
    }

    // ---- Refusals and failures ---------------------------------------------------------------------

    [Test]
    public async Task AForkPullRequestIsRefused()
    {
        // Arrange
        var fork = GitHubIssues.FromJson(PrIssueJson.Replace("45", "46", StringComparison.Ordinal), ForkPrJson)!;

        // Act
        string? refusal = IssueLink.Refusal(fork);

        // Assert
        await Assert.That(refusal!).Contains("from a fork");
        await Assert.That(refusal!).Contains("gh pr checkout 46");
    }

    [Test]
    public async Task TheWrongKindIsRefusedForTheCli()
    {
        // Act
        string? prAsIssue = IssueLink.Refusal(Pr, GitHubItemKind.Issue);
        string? issueAsPr = IssueLink.Refusal(Issue, GitHubItemKind.PullRequest);
        string? fine = IssueLink.Refusal(Issue, GitHubItemKind.Issue);

        // Assert
        await Assert.That(prAsIssue).IsEqualTo("#45 is a pull request, not an issue: use --pr 45");
        await Assert.That(issueAsPr).IsEqualTo("#123 is an issue, not a pull request: use --issue 123");
        await Assert.That(fine).IsNull();
    }

    [Test]
    [Arguments(1, "none of the git remotes configured for this repository point to a known GitHub host. To tell gh about a new GitHub host, please use `gh auth login`", LookupFailure.NotGitHub)]
    [Arguments(1, "failed to run git: fatal: not a git repository (or any of the parent directories): .git", LookupFailure.NotGitHub)]
    [Arguments(1, "gh: Not Found (HTTP 404)", LookupFailure.NotFound)]
    [Arguments(1, "GraphQL: Could not resolve to a PullRequest with the number of 99. (repository.pullRequest)", LookupFailure.NotFound)]
    [Arguments(4, "To get started with GitHub CLI, please run:  gh auth login", LookupFailure.SignedOut)]
    [Arguments(1, "gh: Bad credentials (HTTP 401)", LookupFailure.SignedOut)]
    [Arguments(1, "error connecting to api.github.com", LookupFailure.Other)]
    public async Task GhFailuresAreTold(int exitCode, string stderr, LookupFailure expected)
    {
        // Act
        var failure = IssueLink.Classify(exitCode, stderr, timedOut: false, notStarted: false);

        // Assert
        await Assert.That(failure).IsEqualTo(expected);
    }

    [Test]
    public async Task ATimeoutAndAMissingGhComeFirst()
    {
        // Act
        var timedOut = IssueLink.Classify(-1, "", timedOut: true, notStarted: false);
        var missing = IssueLink.Classify(-1, "", timedOut: false, notStarted: true);

        // Assert
        await Assert.That(timedOut).IsEqualTo(LookupFailure.TimedOut);
        await Assert.That(missing).IsEqualTo(LookupFailure.GhMissing);
    }

    [Test]
    [Arguments(LookupFailure.GhMissing, "#123 not looked up: gh isn't installed")]
    [Arguments(LookupFailure.SignedOut, "#123 not looked up: gh isn't signed in (gh auth login)")]
    [Arguments(LookupFailure.NotGitHub, "#123 not looked up: this repository has no GitHub remote")]
    [Arguments(LookupFailure.NotFound, "#123 not looked up: there is no issue or pull request #123 in this repository")]
    [Arguments(LookupFailure.TimedOut, "#123 not looked up: GitHub didn't answer in time")]
    public async Task FailureMessagesAreOneQuietLine(LookupFailure failure, string expected)
    {
        // Act
        string note = IssueLink.FormNote(123, IssueLink.Reason(failure, 123));

        // Assert
        await Assert.That(note).IsEqualTo(expected);
    }

    [Test]
    public async Task AnOtherFailureQuotesGhsFirstLine()
    {
        // Act
        string reason = IssueLink.Reason(LookupFailure.Other, 1, "error connecting to api.github.com\ncheck your internet connection");

        // Assert
        await Assert.That(reason).IsEqualTo("gh: error connecting to api.github.com");
    }

    // ---- Which remote has the PR's branch -------------------------------------------------------------

    [Test]
    [Arguments("https://github.com/erik/term/pull/45", "erik/term")]
    [Arguments("https://github.com/erik/term.git", "erik/term")]
    [Arguments("git@github.com:erik/term.git", "erik/term")]
    [Arguments("ssh://git@github.com/erik/term", "erik/term")]
    [Arguments("term", null)]
    public async Task RepoOfReadsOwnerAndName(string url, string? expected)
    {
        // Act
        string? repo = IssueLink.RepoOf(url);

        // Assert
        await Assert.That(repo).IsEqualTo(expected);
    }

    [Test]
    public async Task TheRemoteIsTheOneThatNamesThePrsRepositoryOriginFirst()
    {
        // Arrange
        const string remotes = "remote.fork.url git@github.com:me/term.git\nremote.upstream.url https://github.com/Erik/Term.git\nremote.origin.url git@github.com:erik/term.git\n";
        const string upstreamOnly = "remote.origin.url git@github.com:me/term.git\nremote.upstream.url https://github.com/erik/term\n";

        // Act
        string? both = IssueLink.RemoteFor(remotes, "https://github.com/erik/term/pull/45");
        string? upstream = IssueLink.RemoteFor(upstreamOnly, "https://github.com/erik/term/pull/45");
        string? none = IssueLink.RemoteFor("remote.origin.url git@github.com:me/term.git\n", "https://github.com/erik/term/pull/45");

        // Assert
        await Assert.That(both).IsEqualTo("origin");
        await Assert.That(upstream).IsEqualTo("upstream");
        await Assert.That(none).IsNull();
    }

    // ---- The form ------------------------------------------------------------------------------------

    private static WorktreeForm Form(IReadOnlyCollection<string>? branches = null) =>
        new(new WorktreeFormOptions
        {
            Cwd = "/src/term",
            RepoName = "term",
            MainRoot = "/src/term",
            Home = "/home/u",
            DirTemplate = WorktreeLauncher.DefaultDirTemplate,
            DefaultBase = "main",
            Agents = WorktreeLauncher.BuiltIn,
            Branches = branches ?? [],
            PathExists = _ => false,
            NameSeed = 7,
        });

    private static WorktreeForm Typed(string prompt, IReadOnlyCollection<string>? branches = null)
    {
        var form = Form(branches);
        form.Prompt.Insert(prompt);
        form.Changed(WorktreeField.Prompt);
        return form;
    }

    [Test]
    public async Task AnIssueFillsInThePromptAndTheBranch()
    {
        // Arrange
        var form = Typed("#123 and also X");
        form.BeginLookup(123);

        // Act
        form.CompleteLookup(123, Issue, null);

        // Assert
        await Assert.That(form.Prompt.Text).StartsWith("Fix #123: Crash when the config file is empty.");
        await Assert.That(form.Prompt.Text).EndsWith("and also X");
        await Assert.That(form.Branch.Text).IsEqualTo("123-crash-when-the-config-file-is-empty");
        await Assert.That(form.LinkNote).IsEqualTo("✓ #123 Crash when the config file is empty");
        await Assert.That(form.Resolving).IsFalse();
    }

    [Test]
    public async Task ABranchTheUserTypedIsKept()
    {
        // Arrange
        var form = Typed("#123");
        form.Branch.Set("my-branch");
        form.Changed(WorktreeField.Branch);
        form.BeginLookup(123);

        // Act
        form.CompleteLookup(123, Issue, null);

        // Assert
        await Assert.That(form.Branch.Text).IsEqualTo("my-branch");
    }

    [Test]
    public async Task ATakenIssueBranchGetsTheNextFreeName()
    {
        // Arrange
        var form = Typed("#123", branches: ["123-crash-when-the-config-file-is-empty"]);

        // Act
        form.Link(Issue, "");

        // Assert
        await Assert.That(form.Branch.Text).IsEqualTo("123-crash-when-the-config-file-is-empty-2");
    }

    [Test]
    public async Task APullRequestChecksOutItsBranchEvenWhenItExistsLocally()
    {
        // Arrange
        var form = Typed("#45", branches: ["feat/the-thing"]);
        form.BeginLookup(45);
        form.CompleteLookup(45, Pr, null);

        // Act
        var request = form.TrySubmit();

        // Assert
        await Assert.That(form.Error).IsNull();
        await Assert.That(request!.Branch).IsEqualTo("feat/the-thing");
        await Assert.That(request.PullRequest).IsEqualTo(new PullRequestCheckout(45, "feat/the-thing", "https://github.com/erik/term/pull/45"));
        await Assert.That(request.AgentArgv[^1]).StartsWith("Work on pull request #45");
    }

    [Test]
    public async Task AnIssueLaunchCreatesABranchAsBefore()
    {
        // Arrange
        var form = Typed("#123");
        form.Link(Issue, "");

        // Act
        var request = form.TrySubmit();

        // Assert
        await Assert.That(request!.PullRequest).IsNull();
        await Assert.That(request.Base).IsEqualTo("main");
    }

    [Test]
    public async Task AFailureLeavesThePromptAsTypedAndIsNotRetried()
    {
        // Arrange
        var form = Typed("#123 and also X");
        form.BeginLookup(123);

        // Act
        form.CompleteLookup(123, null, IssueLink.Reason(LookupFailure.GhMissing, 123));

        // Assert
        await Assert.That(form.Prompt.Text).IsEqualTo("#123 and also X");
        await Assert.That(form.Linked).IsNull();
        await Assert.That(form.LinkNote).IsEqualTo("#123 not looked up: gh isn't installed");
        await Assert.That(form.ReferenceToResolve()).IsNull();
        await Assert.That(form.TrySubmit()).IsNotNull();
    }

    [Test]
    public async Task AnAnswerForANumberNoLongerTypedIsIgnored()
    {
        // Arrange
        var form = Typed("#12");
        form.BeginLookup(12);
        form.Prompt.Insert("3");
        form.Changed(WorktreeField.Prompt);

        // Act
        form.CompleteLookup(12, Issue with { Number = 12 }, null);

        // Assert
        await Assert.That(form.Prompt.Text).IsEqualTo("#123");
        await Assert.That(form.Linked).IsNull();
        await Assert.That(form.ReferenceToResolve()).IsEqualTo(123);
    }

    [Test]
    public async Task NothingLaunchesWhileALookupRuns()
    {
        // Arrange
        var form = Typed("#123");
        form.BeginLookup(123);

        // Act
        var request = form.TrySubmit();

        // Assert
        await Assert.That(form.Resolving).IsTrue();
        await Assert.That(request).IsNull();
        await Assert.That(form.ReferenceToResolve()).IsNull();
    }

    [Test]
    public async Task EmptyingThePromptDropsTheLink()
    {
        // Arrange
        var form = Typed("#45");
        form.Link(Pr, "");

        // Act
        form.Prompt.Clear();
        form.Changed(WorktreeField.Prompt);

        // Assert
        await Assert.That(form.Linked).IsNull();
        await Assert.That(form.LinkNote).IsNull();
        await Assert.That(form.Branch.Text).IsNotEqualTo("feat/the-thing");
    }

    // ---- erikterm cli new-worktree --issue / --pr -------------------------------------------------------

    private static IpcRequest Req(params string[] args) => CliParser.Parse(args).Request;

    [Test]
    public async Task IssueAndPrFlagsAreParsed()
    {
        // Act
        var issue = Req("new-worktree", "--issue", "123", "--agent", "claude", "--prompt", "and also X");
        var pr = Req("new-worktree", "--pr", "45");

        // Assert
        await Assert.That(issue.Issue).IsEqualTo(123);
        await Assert.That(issue.PullRequest).IsNull();
        await Assert.That(pr.PullRequest).IsEqualTo(45);
    }

    [Test]
    [Arguments("--issue", "1", "--pr", "2")]
    [Arguments("--pr", "45", "--branch", "x")]
    [Arguments("--pr", "45", "--base", "main")]
    [Arguments("--issue", "0", "", "")]
    [Arguments("--issue", "abc", "", "")]
    public async Task BadIssueOrPrFlagsAreUsageErrors(string a, string b, string c, string d)
    {
        // Arrange
        string[] args = c.Length > 0 ? ["new-worktree", a, b, c, d] : ["new-worktree", a, b];

        // Act
        var thrown = Assert.Throws<CliUsageException>(() => CliParser.Parse(args));

        // Assert
        await Assert.That(thrown.Message.Length).IsGreaterThan(0);
    }

    // ---- A pull request's worktree, in real repositories ---------------------------------------------

    private static string Git(string cwd, params string[] arguments)
    {
        var result = ToolRunner.Run(["git", "-C", cwd, .. arguments], null, 30_000);
        if (!result.Ok) throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {result.Stderr}");
        return result.Stdout;
    }

    /// <summary>
    /// A "GitHub" remote (a bare repository the github.com URL is rewritten to) with main and feat/the-thing, and a
    /// --single-branch clone of main, whose fetch refspec doesn't cover the PR's branch.
    /// </summary>
    private static (string Parent, string Clone) PrRepos()
    {
        string parent = Directory.CreateTempSubdirectory("etwt pr").FullName;
        string bare = Path.Combine(parent, "remote.git"), seed = Path.Combine(parent, "seed"), clone = Path.Combine(parent, "term");
        Git(parent, "init", "-q", "--bare", "-b", "main", bare);
        Git(parent, "init", "-q", "-b", "main", seed);
        Git(seed, "-c", "user.email=t@example.invalid", "-c", "user.name=t", "-c", "commit.gpgsign=false", "commit", "-q", "--allow-empty", "-m", "first");
        Git(seed, "branch", "feat/the-thing");
        Git(seed, "-c", "user.email=t@example.invalid", "-c", "user.name=t", "-c", "commit.gpgsign=false", "commit", "-q", "--allow-empty", "-m", "second");
        Git(seed, "push", "-q", bare, "main", "feat/the-thing");
        Git(parent, "clone", "-q", "--single-branch", "-b", "main", bare, clone);
        Git(clone, "remote", "set-url", "origin", "https://github.com/erik/term.git");
        Git(clone, "config", $"url.{bare}.insteadOf", "https://github.com/erik/term.git");
        return (parent, clone);
    }

    private static WorktreeRequest PrRequest(string clone, string directory) =>
        new("feat/the-thing", directory, "main", WorktreeLauncher.BuiltIn[0], "", [], null, clone)
        {
            PullRequest = new PullRequestCheckout(45, "feat/the-thing", "https://github.com/erik/term/pull/45"),
        };

    [Test]
    [NotInParallel(Isolation.Processes)]
    [ExcludeOn(OS.Windows)]
    public async Task APullRequestBranchOnlyOnTheRemoteIsFetchedAndTracked()
    {
        // Arrange
        var (parent, clone) = PrRepos();
        try
        {
            string directory = Path.Combine(parent, "wt");

            // Act
            string? error = WorktreeGit.Create(PrRequest(clone, directory));

            // Assert
            await Assert.That(error).IsNull();
            await Assert.That(Git(directory, "rev-parse", "--abbrev-ref", "HEAD").Trim()).IsEqualTo("feat/the-thing");
            await Assert.That(Git(clone, "config", "branch.feat/the-thing.remote").Trim()).IsEqualTo("origin");
            await Assert.That(Git(clone, "config", "branch.feat/the-thing.merge").Trim()).IsEqualTo("refs/heads/feat/the-thing");
            await Assert.That(Git(directory, "rev-parse", "HEAD").Trim()).IsEqualTo(Git(clone, "rev-parse", "origin/feat/the-thing").Trim());
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    [ExcludeOn(OS.Windows)]
    public async Task AnExistingLocalBranchIsCheckedOutAsItIs()
    {
        // Arrange
        var (parent, clone) = PrRepos();
        try
        {
            Git(clone, "branch", "feat/the-thing", "main");
            string directory = Path.Combine(parent, "wt");

            // Act
            string? error = WorktreeGit.Create(PrRequest(clone, directory));

            // Assert
            await Assert.That(error).IsNull();
            await Assert.That(Git(directory, "rev-parse", "HEAD").Trim()).IsEqualTo(Git(clone, "rev-parse", "main").Trim());
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    [ExcludeOn(OS.Windows)]
    public async Task APullRequestOfAnotherRepositoryIsRefused()
    {
        // Arrange
        var (parent, clone) = PrRepos();
        try
        {
            var request = PrRequest(clone, Path.Combine(parent, "wt")) with
            {
                PullRequest = new PullRequestCheckout(45, "feat/the-thing", "https://github.com/someone/else/pull/45"),
            };

            // Act
            string? error = WorktreeGit.Create(request);

            // Assert
            await Assert.That(error).IsEqualTo("No remote of this repository points at someone/else");
            await Assert.That(Directory.Exists(Path.Combine(parent, "wt"))).IsFalse();
        }
        finally { Directory.Delete(parent, recursive: true); }
    }
}
