using System.Text.Json;
using ErikTerm.App.Cli;
using ErikTerm.App.Host;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The GitHub part of Issues &amp; PRs: the gh query, reading its answer (recorded JSON), the scope, the cache and the CLI's text.</summary>
public class GitHubInboxTests
{
    /// <summary>An answer of <c>gh api graphql</c> in the shape gh gives it, one batch of repositories.</summary>
    internal const string Answer = """
        {"data":{
          "r0":{"nodes":[
            {"number":7,"title":"Fix the parser","url":"https://github.com/acme/app/pull/7","isDraft":false,"updatedAt":"2026-12-05T10:00:00Z",
             "headRefName":"fix/parser","isCrossRepository":false,"reviewDecision":"REVIEW_REQUIRED","author":{"login":"alice"},
             "repository":{"nameWithOwner":"acme/app"},"commits":{"nodes":[{"commit":{"statusCheckRollup":{"state":"SUCCESS"}}}]}},
            {"number":9,"title":"Newer one","url":"https://github.com/acme/lib/pull/9","isDraft":true,"updatedAt":"2026-12-06T09:00:00Z",
             "headRefName":"main","isCrossRepository":true,"reviewDecision":null,"author":{"login":"bob"},
             "repository":{"nameWithOwner":"acme/lib"},"commits":{"nodes":[{"commit":{"statusCheckRollup":null}}]}},
            {}
          ]},
          "m0":{"nodes":[
            {"number":46,"title":"feat: status","url":"https://github.com/acme/app/pull/46","isDraft":false,"updatedAt":"2026-12-06T15:11:16Z",
             "headRefName":"feat/status","isCrossRepository":false,"reviewDecision":"CHANGES_REQUESTED","author":{"login":"me"},
             "repository":{"nameWithOwner":"acme/app"},"commits":{"nodes":[{"commit":{"statusCheckRollup":{"state":"FAILURE"}}}]}},
            {"number":47,"title":"feat: more","url":"http://evil.example/acme/app/pull/47","isDraft":false,"updatedAt":"2026-12-01T00:00:00Z",
             "headRefName":"feat/more","isCrossRepository":false,"reviewDecision":"APPROVED","author":{"login":"me"},
             "repository":{"nameWithOwner":"acme/app"},"commits":{"nodes":[{"commit":{"statusCheckRollup":{"state":"PENDING"}}}]}}
          ]},
          "a0":{"nodes":[
            {"number":12,"title":"Crash on\nempty config","url":"https://github.com/acme/app/issues/12","updatedAt":"2026-12-04T08:00:00Z",
             "author":{"login":"carol"},"repository":{"nameWithOwner":"acme/app"}},
            {"number":13,"title":"Bad repo","url":"https://github.com/x/y/issues/13","updatedAt":"2026-12-04T08:00:00Z",
             "author":null,"repository":{"nameWithOwner":"not a repo"}}
          ]},
          "r1":{"nodes":[
            {"number":7,"title":"Fix the parser","url":"https://github.com/acme/app/pull/7","isDraft":false,"updatedAt":"2026-12-05T10:00:00Z",
             "headRefName":"fix/parser","isCrossRepository":false,"author":{"login":"alice"},"repository":{"nameWithOwner":"acme/app"},
             "commits":{"nodes":[]}}
          ]}
        }}
        """;

    private static InboxScope Scope(params string[] repos) => InboxScope.Build(repos.Select(r => (r, "/src/" + r)), []);

    /// <summary>A gh that records its calls and answers with <paramref name="answer"/>.</summary>
    private sealed class FakeGh(ToolResult answer)
    {
        public readonly List<string[]> Calls = [];
        public ToolResult Answer = answer;

        public ToolResult Run(string[] argv)
        {
            Calls.Add(argv);
            return Answer;
        }
    }

    private static ToolResult Ok(string stdout) => new(0, stdout, "", false, null);

    // ---- Reading the answer -------------------------------------------------------------------------------------

    [Test]
    public async Task TheAnswerBecomesItemsBySectionNewestFirstAndOnce()
    {
        // Act
        var items = GitHubInbox.Parse(Answer)!;

        // Assert
        await Assert.That(items.Select(i => $"{i.Section} {i.Repo}#{i.Number}")).IsEquivalentTo(
        [
            "review_requested acme/lib#9", "review_requested acme/app#7",
            "my_pull_request acme/app#46", "my_pull_request acme/app#47",
            "assigned_issue acme/app#12",
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ItemsKeepTheirChecksDraftsBranchesAndDecisions()
    {
        // Act
        var items = GitHubInbox.Parse(Answer)!;
        var review = items.Single(i => i.Number == 7);
        var draft = items.Single(i => i.Number == 9);
        var failing = items.Single(i => i.Number == 46);
        var pending = items.Single(i => i.Number == 47);
        var issue = items.Single(i => i.Number == 12);

        // Assert
        await Assert.That(review.Checks).IsEqualTo("pass");
        await Assert.That(review.HeadBranch).IsEqualTo("fix/parser");
        await Assert.That(review.Author).IsEqualTo("alice");
        await Assert.That(review.IsPullRequest).IsTrue();
        await Assert.That(draft.IsDraft).IsTrue();
        await Assert.That(draft.CrossRepository).IsTrue();
        await Assert.That(draft.Checks).IsNull();
        await Assert.That(failing.Checks).IsEqualTo("fail");
        await Assert.That(failing.ReviewDecision).IsEqualTo("CHANGES_REQUESTED");
        await Assert.That(pending.Checks).IsEqualTo("pending");
        await Assert.That(issue.IsPullRequest).IsFalse();
        await Assert.That(issue.Checks).IsNull();
        await Assert.That(issue.Title).IsEqualTo("Crash on empty config");
    }

    [Test]
    public async Task OnlyGitHubLinksAreKept()
    {
        // Act
        var items = GitHubInbox.Parse(Answer)!;

        // Assert
        await Assert.That(items.Single(i => i.Number == 46).Url).IsEqualTo("https://github.com/acme/app/pull/46");
        await Assert.That(items.Single(i => i.Number == 47).Url).IsEqualTo("");
    }

    [Test]
    [Arguments("ERROR", "fail")]
    [Arguments("EXPECTED", "pending")]
    [Arguments("NEUTRAL", null)]
    public async Task OtherRollupStatesMapToo(string state, string? expected)
    {
        // Arrange
        const string template = """
            {"data":{"m0":{"nodes":[{"number":1,"title":"t","url":"https://github.com/a/b/pull/1","repository":{"nameWithOwner":"a/b"},
              "commits":{"nodes":[{"commit":{"statusCheckRollup":{"state":"STATE"}}}]}}]}}}
            """;
        string json = template.Replace("STATE", state, StringComparison.Ordinal);

        // Act
        var item = GitHubInbox.Parse(json)!.Single();

        // Assert
        await Assert.That(item.Checks).IsEqualTo(expected);
    }

    [Test]
    [Arguments("not json")]
    [Arguments("{\"errors\":[{\"message\":\"bad\"}]}")]
    [Arguments("{\"data\":null}")]
    public async Task AnAnswerWithoutDataCantBeRead(string json)
    {
        // Act
        var items = GitHubInbox.Parse(json);

        // Assert
        await Assert.That(items).IsNull();
    }

    [Test]
    public async Task UnknownSearchesAndMissingNodesAreSkipped()
    {
        // Arrange
        const string json = """{"data":{"x0":{"nodes":[{"number":1}]},"r":{"nodes":[]},"m0":{},"a0":{"nodes":[{"number":0,"repository":{"nameWithOwner":"a/b"}}]}}}""";

        // Act
        var items = GitHubInbox.Parse(json);

        // Assert
        await Assert.That(items).IsNotNull();
        await Assert.That(items!).IsEmpty();
    }

    // ---- The query ----------------------------------------------------------------------------------------------

    [Test]
    public async Task OneCallSearchesEachSectionWithTheRepositoriesAsVariables()
    {
        // Act
        var argv = GitHubInbox.Arguments(["acme/app", "acme/lib"]);

        // Assert
        await Assert.That(argv[..3]).IsEquivalentTo(["gh", "api", "graphql"], CollectionOrdering.Matching);
        await Assert.That(argv[3]).IsEqualTo("-f");
        await Assert.That(argv[4]).StartsWith("query=query($r0:String!,$m0:String!,$a0:String!){r0:search(query:$r0,type:ISSUE,first:50)");
        await Assert.That(argv[4]).DoesNotContain("acme");
        await Assert.That(argv[5..]).IsEquivalentTo(
        [
            "-f", "r0=is:pr is:open archived:false review-requested:@me sort:updated-desc repo:acme/app repo:acme/lib",
            "-f", "m0=is:pr is:open archived:false author:@me sort:updated-desc repo:acme/app repo:acme/lib",
            "-f", "a0=is:issue is:open archived:false assignee:@me sort:updated-desc repo:acme/app repo:acme/lib",
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ManyRepositoriesAreSplitSoEachSearchStaysUnderGitHubsLimit()
    {
        // Arrange
        var repos = Enumerable.Range(0, 20).Select(i => $"some-organization/repository-{i:00}").ToList();

        // Act
        var batches = GitHubInbox.Batches(repos);
        var argv = GitHubInbox.Arguments(repos);
        var searches = argv.Where(a => a.Length > 3 && a[0] is 'r' or 'm' or 'a' && char.IsAsciiDigit(a[1])).ToList();

        // Assert
        await Assert.That(batches.Count).IsGreaterThan(1);
        await Assert.That(batches.SelectMany(b => b)).IsEquivalentTo(repos, CollectionOrdering.Matching);
        await Assert.That(searches.Count).IsEqualTo(3 * batches.Count);
        foreach (string search in searches)
            await Assert.That(search[(search.IndexOf('=') + 1)..].Length).IsLessThanOrEqualTo(GitHubInbox.MaxQueryChars);
        await Assert.That(argv[4]).Contains($"a{batches.Count - 1}:search(");
    }

    // ---- Scope --------------------------------------------------------------------------------------------------

    [Test]
    public async Task TheScopeIsThePanesRepositoriesAndTheConfiguredOnesOnceEach()
    {
        // Arrange
        (string, string)[] panes = [("acme/app", "/src/app"), ("ACME/App", "/src/app-wt"), ("acme/lib", "/src/lib"), ("bad slug", "/x")];

        // Act
        var scope = InboxScope.Build(panes, ["other/tool", " acme/lib ", "nope", "a/.."]);

        // Assert
        await Assert.That(scope.Repos).IsEquivalentTo(["acme/app", "acme/lib", "other/tool"], CollectionOrdering.Matching);
        await Assert.That(scope.CheckoutOf("Acme/APP")).IsEqualTo("/src/app");
        await Assert.That(scope.CheckoutOf("other/tool")).IsNull();
    }

    [Test]
    public async Task TheSameRepositoriesInAnyOrderAreTheSameScope()
    {
        // Act
        var one = InboxScope.Build([], ["b/two", "a/one"]);
        var other = InboxScope.Build([("A/One", "/a")], ["B/Two"]);

        // Assert
        await Assert.That(one.Key).IsEqualTo(other.Key);
    }

    [Test]
    public async Task TheScopeIsCapped()
    {
        // Act
        var scope = InboxScope.Build([], Enumerable.Range(0, 50).Select(i => $"o/r{i:00}"));

        // Assert
        await Assert.That(scope.Repos.Count).IsEqualTo(InboxScope.MaxRepos);
    }

    // ---- Loading and the cache ----------------------------------------------------------------------------------

    [Test]
    public async Task AFreshReportComesFromTheCache()
    {
        // Arrange
        long now = 1000;
        var gh = new FakeGh(Ok(Answer));
        var inbox = new GitHubInbox(gh.Run, () => now, () => true);
        var scope = Scope("acme/app");

        // Act
        var first = inbox.Load(scope, force: false);
        now += GitHubInbox.FreshMs - 1;
        var second = inbox.Load(scope, force: false);

        // Assert
        await Assert.That(gh.Calls.Count).IsEqualTo(1);
        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(inbox.IsFresh(second)).IsTrue();
        await Assert.That(inbox.Cached(scope)).IsSameReferenceAs(first);
    }

    [Test]
    public async Task AnOldReportOrRefreshAsksAgain()
    {
        // Arrange
        long now = 1000;
        var gh = new FakeGh(Ok(Answer));
        var inbox = new GitHubInbox(gh.Run, () => now, () => true);
        var scope = Scope("acme/app");
        inbox.Load(scope, force: false);

        // Act
        now += GitHubInbox.FreshMs;
        bool stale = inbox.IsFresh(inbox.Cached(scope)!);
        inbox.Load(scope, force: false);
        inbox.Load(scope, force: true);

        // Assert
        await Assert.That(stale).IsFalse();
        await Assert.That(gh.Calls.Count).IsEqualTo(3);
    }

    [Test]
    public async Task AnotherScopeIsNotAnsweredFromTheCache()
    {
        // Arrange
        var gh = new FakeGh(Ok(Answer));
        var inbox = new GitHubInbox(gh.Run, () => 0, () => true);
        inbox.Load(Scope("acme/app"), force: false);

        // Act
        var cached = inbox.Cached(Scope("acme/lib"));
        inbox.Load(Scope("acme/lib"), force: false);

        // Assert
        await Assert.That(cached).IsNull();
        await Assert.That(gh.Calls.Count).IsEqualTo(2);
    }

    [Test]
    public async Task AFailureIsReportedButNotKept()
    {
        // Arrange
        var gh = new FakeGh(new ToolResult(1, "", "HTTP 502: Bad Gateway\nmore", false, null));
        var inbox = new GitHubInbox(gh.Run, () => 0, () => true);
        var scope = Scope("acme/app");

        // Act
        var report = inbox.Load(scope, force: false);

        // Assert
        await Assert.That(report.Error).IsEqualTo("gh: HTTP 502: Bad Gateway");
        await Assert.That(report.Repos).IsEquivalentTo(["acme/app"]);
        await Assert.That(inbox.Cached(scope)).IsNull();
    }

    [Test]
    public async Task WithoutRepositoriesGhIsNotAsked()
    {
        // Arrange
        var gh = new FakeGh(Ok(Answer));
        var inbox = new GitHubInbox(gh.Run, () => 0, () => true);

        // Act
        var report = inbox.Load(InboxScope.Empty, force: false);

        // Assert
        await Assert.That(gh.Calls).IsEmpty();
        await Assert.That(report.Error).IsNull();
        await Assert.That(report.Items).IsEmpty();
    }

    [Test]
    public async Task WithoutGhTheReportSaysSo()
    {
        // Arrange
        var gh = new FakeGh(Ok(Answer));
        var inbox = new GitHubInbox(gh.Run, () => 0, () => false);

        // Act
        var report = inbox.Load(Scope("acme/app"), force: false);

        // Assert
        await Assert.That(gh.Calls).IsEmpty();
        await Assert.That(report.Error).IsEqualTo("gh isn't installed");
    }

    [Test]
    public async Task AnUnreadableAnswerIsAFailure()
    {
        // Arrange
        var inbox = new GitHubInbox(new FakeGh(Ok("<html>")).Run, () => 0, () => true);

        // Act
        var report = inbox.Load(Scope("acme/app"), force: false);

        // Assert
        await Assert.That(report.Error).IsEqualTo("gh's answer couldn't be read");
    }

    [Test]
    [Arguments(4, "To get started with GitHub CLI, please run:  gh auth login", false, "gh isn't signed in (gh auth login)")]
    [Arguments(-1, "", true, "GitHub didn't answer in time")]
    [Arguments(1, "GraphQL: API rate limit exceeded for user", false, "GitHub's rate limit was reached: try again in a few minutes")]
    [Arguments(1, "", false, "gh failed")]
    public async Task FailuresAreOneQuietLine(int exit, string stderr, bool timedOut, string expected)
    {
        // Act
        string text = GitHubInbox.Failure(new ToolResult(exit, "", stderr, timedOut, null));

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task GhThatCantStartIsMissing()
    {
        // Act
        string text = GitHubInbox.Failure(new ToolResult(-1, "", "", false, "gh isn't on PATH"));

        // Assert
        await Assert.That(text).IsEqualTo("gh isn't installed");
    }

    // ---- Text ---------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("2026-12-06T11:59:30Z", "now")]
    [Arguments("2026-12-06T11:15:00Z", "45m")]
    [Arguments("2026-12-06T02:00:00Z", "10h")]
    [Arguments("2026-12-01T12:00:00Z", "5d")]
    [Arguments("2026-10-01T12:00:00Z", "9w")]
    [Arguments("yesterday", "")]
    [Arguments(null, "")]
    public async Task AgesAreShort(string? updatedAt, string expected)
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        // Act
        string age = InboxText.Age(updatedAt, now);

        // Assert
        await Assert.That(age).IsEqualTo(expected);
    }

    [Test]
    public async Task ChecksAndDetailsReadAsWords()
    {
        // Arrange
        var items = GitHubInbox.Parse(Answer)!;

        // Act
        string[] checks = [InboxText.ChecksText("pass"), InboxText.ChecksText("fail"), InboxText.ChecksText("pending"), InboxText.ChecksText(null)];
        string review = InboxText.Detail(items.Single(i => i.Number == 7));
        string mine = InboxText.Detail(items.Single(i => i.Number == 46));
        string approved = InboxText.Detail(items.Single(i => i.Number == 47));

        // Assert
        await Assert.That(checks).IsEquivalentTo(["checks passed", "checks failed", "checks running", ""], CollectionOrdering.Matching);
        await Assert.That(review).IsEqualTo("alice");
        await Assert.That(mine).IsEqualTo("changes requested");
        await Assert.That(approved).IsEqualTo("approved");
    }

    [Test]
    public async Task TheCliTextIsATable()
    {
        // Arrange
        var report = new InboxReport { Repos = ["acme/app"], Items = GitHubInbox.Parse(Answer)! };

        // Act
        string text = InboxProviders.FormatText(report);
        string[] lines = text.TrimEnd('\n').Split('\n');

        // Assert
        await Assert.That(lines[0]).StartsWith("SECTION");
        await Assert.That(lines.Length).IsEqualTo(6);
        await Assert.That(lines[1]).StartsWith("review   acme/lib#9");
        await Assert.That(lines[1]).EndsWith("[draft] Newer one");
        await Assert.That(text).Contains("assigned acme/app#12");
        await Assert.That(text).Contains(" fail ");
    }

    [Test]
    public async Task TheCliTextSaysWhenThereIsNothing()
    {
        // Act
        string none = InboxProviders.FormatText(new InboxReport());
        string empty = InboxProviders.FormatText(new InboxReport { Repos = ["a/b", "c/d"] });

        // Assert
        await Assert.That(none).IsEqualTo("no repositories open (add some with inbox_repos or [[inbox_azure_devops]])\n");
        await Assert.That(empty).IsEqualTo("nothing waiting in 2 repositories\n");
    }

    [Test]
    public async Task TheJsonUsesSnakeCaseNames()
    {
        // Arrange
        var report = new InboxReport { Repos = ["acme/app"], Items = GitHubInbox.Parse(Answer)!, FetchedAt = 5 };

        // Act
        string json = JsonSerializer.Serialize(report, IpcJson.Pretty.InboxReport);
        var back = JsonSerializer.Deserialize(json, IpcJson.Default.InboxReport)!;

        // Assert
        await Assert.That(json).Contains("\"head_branch\": \"fix/parser\"");
        await Assert.That(json).Contains("\"section\": \"assigned_issue\"");
        await Assert.That(json).DoesNotContain("fetched_at");
        await Assert.That(json).DoesNotContain("is_pull_request");
        await Assert.That(back.Items.Count).IsEqualTo(5);
    }

    // ---- The CLI ------------------------------------------------------------------------------------------------

    [Test]
    [Arguments(new string[] { "inbox" }, "table")]
    [Arguments(new string[] { "inbox", "--format", "text" }, "table")]
    [Arguments(new string[] { "inbox", "--format=table" }, "table")]
    [Arguments(new string[] { "inbox", "--format", "json" }, "json")]
    public async Task InboxTakesTextOrJson(string[] args, string format)
    {
        // Act
        var inv = CliParser.Parse(args);

        // Assert
        await Assert.That(inv.Request.Command).IsEqualTo("inbox");
        await Assert.That(inv.Format).IsEqualTo(format);
    }

    [Test]
    public async Task InboxRefusesOtherFormats()
    {
        // Act
        var ex = Assert.Throws<CliUsageException>(() => CliParser.Parse(["inbox", "--format", "yaml"]));

        // Assert
        await Assert.That(ex.Message).IsEqualTo("--format: expected text or json, got 'yaml'");
    }

    [Test]
    public async Task TheIpcReplyCarriesTheReportOrGhsError()
    {
        // Arrange
        var good = new InboxProviders(new GitHubInbox(new FakeGh(Ok(Answer)).Run, () => 0, () => true));
        var bad = new InboxProviders(new GitHubInbox(new FakeGh(Ok(Answer)).Run, () => 0, () => false));

        // Act
        var ok = IpcRequests.InboxResponse(good, Scope("acme/app"));
        var failed = IpcRequests.InboxResponse(bad, Scope("acme/app"));

        // Assert
        await Assert.That(ok.Ok).IsTrue();
        await Assert.That(ok.Inbox!.Items.Count).IsEqualTo(5);
        await Assert.That(failed.Ok).IsFalse();
        await Assert.That(failed.Error).IsEqualTo("gh isn't installed");
    }

    // ---- inbox_repos --------------------------------------------------------------------------------------------

    [Test]
    public async Task InboxReposKeepsRepositoriesAndReportsTheRest()
    {
        // Act
        var result = SettingsLoader.Parse("inbox_repos = [\"acme/app\", \" other/tool \", \"no-slash\", \"a/b/c\", \"/x\", \"x/\", \"a b/c\"]");

        // Assert
        await Assert.That(result.Settings.InboxRepos).IsEquivalentTo(["acme/app", "other/tool"], CollectionOrdering.Matching);
        await Assert.That(result.Diagnostics.Count(d => d.Contains("inbox_repos"))).IsEqualTo(5);
    }

    [Test]
    public async Task InboxReposIsEmptyByDefaultAndTakesOneString()
    {
        // Act
        var none = SettingsLoader.Parse("").Settings;
        var one = SettingsLoader.Parse("inbox_repos = \"acme/app\"").Settings;

        // Assert
        await Assert.That(none.InboxRepos).IsEmpty();
        await Assert.That(one.InboxRepos).IsEquivalentTo(["acme/app"]);
    }
}

/// <summary><c>erikterm cli inbox</c> over a real socket: the table, the JSON and gh's failure.</summary>
[NotInParallel(Isolation.Processes)]
[ExcludeOn(OS.Windows)]
public class InboxCliTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "et-inbox-" + Guid.NewGuid().ToString("N")[..8]);
    private string Socket => Path.Combine(_dir, "erikterm-1.sock");

    [After(Test)]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* already gone */ }
    }

    private (int Code, string Out, string Err) Cli(IpcResponse reply, params string[] args)
    {
        using var server = new IpcServer(Socket, r => Task.FromResult(r.Command == "inbox" ? reply : IpcResponse.Failure("unexpected")));
        server.Start();
        var env = new Dictionary<string, string> { ["ERIKTERM_SOCKET"] = Socket };
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        int code = CliMain.Run(args, new StringReader(""), o, e, k => env.GetValueOrDefault(k));
        return (code, o.ToString(), e.ToString());
    }

    private static IpcResponse Report() =>
        new() { Ok = true, Inbox = new InboxReport { Repos = ["acme/app"], Items = GitHubInbox.Parse(GitHubInboxTests.Answer)! } };

    [Test]
    public async Task TheTextIsTheTable()
    {
        // Act
        var (code, output, error) = Cli(Report(), "inbox");

        // Assert
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(output).StartsWith("SECTION");
        await Assert.That(output).Contains("acme/app#46");
        await Assert.That(error).IsEqualTo("");
    }

    [Test]
    public async Task TheJsonCanBeReadBack()
    {
        // Act
        var (code, output, _) = Cli(Report(), "inbox", "--format", "json");
        var back = JsonSerializer.Deserialize(output, IpcJson.Default.InboxReport)!;

        // Assert
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(back.Repos).IsEquivalentTo(["acme/app"]);
        await Assert.That(back.Items.Select(i => i.Number)).IsEquivalentTo([9, 7, 46, 47, 12], CollectionOrdering.Matching);
    }

    [Test]
    public async Task GhsFailureIsTheError()
    {
        // Act
        var (code, output, error) = Cli(IpcResponse.Failure("gh isn't signed in (gh auth login)"), "inbox");

        // Assert
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output).IsEqualTo("");
        await Assert.That(error).Contains("gh isn't signed in (gh auth login)");
    }
}
