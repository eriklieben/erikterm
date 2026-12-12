using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Integrations;

/// <summary>The inbox's sections, as <c>erikterm cli inbox --format json</c> names them.</summary>
internal static class InboxSection
{
    public const string ReviewRequested = "review_requested";
    public const string MyPullRequest = "my_pull_request";
    public const string AssignedIssue = "assigned_issue";

    /// <summary>In the order the overlay and the CLI show them.</summary>
    public static readonly string[] All = [ReviewRequested, MyPullRequest, AssignedIssue];

    /// <summary>The heading; <paramref name="workItems"/>: the assigned section holds Azure DevOps work items too.</summary>
    public static string Title(string section, bool workItems = false) => section switch
    {
        ReviewRequested => "Review requested",
        MyPullRequest => "My pull requests",
        _ => workItems ? "Assigned issues & work items" : "Assigned issues",
    };
}

/// <summary>Where an inbox item comes from, as <c>erikterm cli inbox --format json</c> names it.</summary>
internal static class InboxProvider
{
    public const string GitHub = "github";
    public const string AzureDevOps = "azure_devops";

    /// <summary>In the order they are fetched and their quiet lines show.</summary>
    public static readonly string[] All = [GitHub, AzureDevOps];

    public static string Name(string provider) => provider == AzureDevOps ? "Azure DevOps" : "GitHub";
}

/// <summary>One pull request, issue or work item of the inbox.</summary>
internal sealed class InboxItem
{
    /// <summary>One of <see cref="InboxProvider"/>.</summary>
    public string Provider { get; set; } = InboxProvider.GitHub;
    /// <summary>One of <see cref="InboxSection"/>.</summary>
    public string Section { get; set; } = "";
    /// <summary>GitHub: "owner/name". Azure DevOps: the repository's name for a pull request, "" for a work item.</summary>
    public string Repo { get; set; } = "";
    /// <summary>Azure DevOps: the organization ("contoso" of dev.azure.com/contoso).</summary>
    public string? Organization { get; set; }
    /// <summary>Azure DevOps: the project.</summary>
    public string? Project { get; set; }
    /// <summary>The issue's or pull request's number; an Azure DevOps work item's id.</summary>
    public int Number { get; set; }
    public string Title { get; set; } = "";
    /// <summary>A github.com or dev.azure.com https URL, or "" when the tool gave something else.</summary>
    public string Url { get; set; } = "";
    public string? Author { get; set; }
    /// <summary>ISO 8601, as GitHub gives it.</summary>
    public string? UpdatedAt { get; set; }
    public bool IsDraft { get; set; }
    /// <summary>A pull request's checks on its last commit: "pass", "fail" or "pending"; null without checks (and for an issue).</summary>
    public string? Checks { get; set; }
    /// <summary>APPROVED, CHANGES_REQUESTED or REVIEW_REQUIRED; null when there is none.</summary>
    public string? ReviewDecision { get; set; }
    /// <summary>A pull request's head branch.</summary>
    public string? HeadBranch { get; set; }
    /// <summary>A pull request's target branch (without refs/heads/): the base its review compares with.</summary>
    public string? BaseBranch { get; set; }
    /// <summary>A pull request from a fork: its branch isn't on this repository's remote.</summary>
    public bool CrossRepository { get; set; }
    /// <summary>A pull request's head commit, when the host said: its details are cached by it (not in the CLI's JSON).</summary>
    [JsonIgnore] public string? HeadCommit { get; set; }
    /// <summary>An Azure DevOps work item's type: Bug, Task, User Story, ….</summary>
    public string? WorkItemType { get; set; }
    /// <summary>An Azure DevOps work item's state: Active, New, ….</summary>
    public string? State { get; set; }
    /// <summary>Whom an Azure DevOps work item of the team is assigned to (null: unassigned, or yours).</summary>
    public string? AssignedTo { get; set; }
    /// <summary>Listed through the configured team, not for you yourself: the team is a reviewer, or it is the team's work item.</summary>
    public bool Team { get; set; }
    /// <summary>
    /// Your own vote or review on a pull request: APPROVED, WAITING_FOR_AUTHOR or REJECTED (Azure DevOps), APPROVED or
    /// CHANGES_REQUESTED (GitHub); null when you haven't voted. <see cref="ReviewDecision"/> is everyone's.
    /// </summary>
    public string? MyVote { get; set; }
    /// <summary>The overlay's group (<see cref="InboxGroup"/>); set on the copies <see cref="InboxGrouping.Assign"/> makes.</summary>
    public string? Group { get; set; }
    /// <summary>Its source branch matches inbox_bot_branches; set on the copies <see cref="InboxGrouping.Assign"/> makes.</summary>
    public bool Bot { get; set; }

    [JsonIgnore] public bool IsPullRequest => Section != InboxSection.AssignedIssue;
    [JsonIgnore] public bool IsAzureDevOps => Provider == InboxProvider.AzureDevOps;

    /// <summary>A copy to set <see cref="Group"/> and <see cref="Bot"/> on: the reports' items are shared by every window and the CLI.</summary>
    public InboxItem Copy() => (InboxItem)MemberwiseClone();

    /// <summary>The same item in a later report has the same key.</summary>
    [JsonIgnore] public string Key => $"{Provider} {Section} {Organization}/{Project}/{Repo}#{Number}";
}

/// <summary>A provider's failure in the CLI's JSON: one quiet line.</summary>
internal sealed class InboxProblem
{
    /// <summary>One of <see cref="InboxProvider"/>.</summary>
    public string Provider { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>
/// What one look at a provider gave: the items in <see cref="Repos"/> (GitHub) or <see cref="Projects"/> (Azure DevOps),
/// or why there are none. The CLI gets both providers' merged (<see cref="InboxProviders.Merge"/>).
/// </summary>
internal sealed class InboxReport
{
    /// <summary>The provider that made it (<see cref="InboxProvider"/>); not sent, a merged report has both.</summary>
    [JsonIgnore] public string Provider { get; set; } = InboxProvider.GitHub;
    /// <summary>The GitHub repositories looked in ("owner/name").</summary>
    public List<string> Repos { get; set; } = [];
    /// <summary>The Azure DevOps projects looked in ("organization/project").</summary>
    public List<string> Projects { get; set; } = [];
    public List<InboxItem> Items { get; set; } = [];
    /// <summary>One quiet line: the tool missing, signed out, or its own words. Null when the fetch worked.</summary>
    public string? Error { get; set; }
    /// <summary>A merged report's failures, one per provider that failed; null when none did.</summary>
    public List<InboxProblem>? Errors { get; set; }

    /// <summary>Nothing to look in: no repositories and no projects.</summary>
    [JsonIgnore] public bool IsEmptyScope => Repos.Count == 0 && Projects.Count == 0;
    /// <summary>When it was fetched (Environment.TickCount64), for the cache.</summary>
    [JsonIgnore] public long FetchedAt { get; set; }
}

/// <summary>An Azure DevOps project the inbox looks in, and the teams of it whose items are listed too.</summary>
internal sealed record InboxAzureProject(string Organization, string Project, IReadOnlyList<string> Teams)
{
    /// <summary>"organization/project".</summary>
    public string Name => Organization + "/" + Project;
}

/// <summary>
/// What the inbox looks in: the GitHub repositories of the open panes plus <c>inbox_repos</c>, the Azure DevOps projects
/// of the open panes plus <c>[[inbox_azure_devops]]</c>, and for each a local checkout (a pane's work tree root) where New
/// Agent Worktree and the review can start. Keys are compared ignoring case.
/// </summary>
internal sealed partial class InboxScope
{
    private readonly Dictionary<string, string> _checkouts;

    public IReadOnlyList<string> Repos { get; }
    /// <summary>The Azure DevOps projects, by organization and project.</summary>
    public IReadOnlyList<InboxAzureProject> Projects { get; private init; } = [];

    private InboxScope(List<string> repos, Dictionary<string, string> checkouts)
    {
        Repos = repos;
        _checkouts = checkouts;
    }

    public static readonly InboxScope Empty = Build([], []);

    /// <summary>At most this many repositories are searched (a few searches each); the rest are left out.</summary>
    public const int MaxRepos = 30;
    /// <summary>At most this many Azure DevOps projects are looked in (several az calls each); the rest are left out.</summary>
    public const int MaxProjects = 10;

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();

    /// <summary>Whether <paramref name="slug"/> is an "owner/name" GitHub could have (nothing else reaches the search).</summary>
    public static bool IsSlug(string slug) => SlugRegex().IsMatch(slug) && slug[(slug.IndexOf('/') + 1)..] is not ("." or "..");

    /// <summary>
    /// The scope for <paramref name="settings"/>: the panes' GitHub repositories plus inbox_repos while
    /// inbox_show_github is on, and their Azure DevOps projects (while azure_devops_status is on) plus
    /// [[inbox_azure_devops]] while inbox_show_azure_devops is on. A provider left out is not asked at all.
    /// </summary>
    public static InboxScope For(Settings settings, IEnumerable<(string Slug, string Root)> gitHub,
        IEnumerable<(string Org, string Project, string Repo, string Root)> azureDevOps)
    {
        var scope = settings.InboxShowGithub ? Build(gitHub, settings.InboxRepos) : Build([], []);
        if (!settings.InboxShowAzureDevops) return scope;
        return scope.WithAzureDevOps(settings.AzureDevopsStatus ? azureDevOps : [], settings.InboxAzureDevOps);
    }

    /// <param name="panes">Each pane's repository and work tree root.</param>
    /// <param name="configured"><c>inbox_repos</c>.</param>
    public static InboxScope Build(IEnumerable<(string Slug, string Root)> panes, IEnumerable<string> configured)
    {
        var checkouts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var repos = new List<string>();
        foreach (var (slug, root) in panes)
        {
            if (!IsSlug(slug)) continue;
            checkouts.TryAdd(slug, root);
            if (seen.Add(slug)) repos.Add(slug);
        }
        foreach (var raw in configured)
        {
            string slug = raw.Trim();
            if (IsSlug(slug) && seen.Add(slug)) repos.Add(slug);
        }
        repos.Sort(StringComparer.OrdinalIgnoreCase);
        if (repos.Count > MaxRepos) repos.RemoveRange(MaxRepos, repos.Count - MaxRepos);
        return new InboxScope(repos, checkouts);
    }

    /// <summary>
    /// The scope with Azure DevOps projects: those of <paramref name="panes"/> (each pane's organization, project,
    /// repository and work tree root) and <paramref name="configured"/>, the teams of one project gathered.
    /// </summary>
    public InboxScope WithAzureDevOps(IEnumerable<(string Org, string Project, string Repo, string Root)> panes, IEnumerable<InboxAzureDevOpsSettings> configured)
    {
        var checkouts = new Dictionary<string, string>(_checkouts, StringComparer.OrdinalIgnoreCase);
        var teams = new Dictionary<string, (string Org, string Project, List<string> Teams)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in configured.Where(e => InboxAzureDevOpsConfig.IsName(e.Organization) && InboxAzureDevOpsConfig.IsName(e.Project)))
        {
            var project = AddProject(teams, entry.Organization, entry.Project);
            if (entry.Team is { } team && !project.Teams.Contains(team, StringComparer.OrdinalIgnoreCase)) project.Teams.Add(team);
        }
        foreach (var (org, name, repo, root) in panes.Where(p => InboxAzureDevOpsConfig.IsName(p.Org) && InboxAzureDevOpsConfig.IsName(p.Project)))
        {
            AddProject(teams, org, name);
            checkouts.TryAdd(AzureKey(org, name, repo), root);
            checkouts.TryAdd(AzureKey(org, name, null), root);
        }
        var projects = teams.Values.Select(p => new InboxAzureProject(p.Org, p.Project, p.Teams))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(MaxProjects).ToList();
        return new InboxScope([.. Repos], checkouts) { Projects = projects };
    }

    private static (string Org, string Project, List<string> Teams) AddProject(
        Dictionary<string, (string Org, string Project, List<string> Teams)> into, string org, string project)
    {
        string key = AzureKey(org, project, null);
        if (!into.TryGetValue(key, out var entry)) into[key] = entry = (org, project, []);
        return entry;
    }

    /// <summary>The checkouts' key of an Azure DevOps repository, or with <paramref name="repo"/> null of any repository of the project.</summary>
    private static string AzureKey(string org, string project, string? repo) => $"ado:{org}/{project}/{repo}";

    /// <summary>A local checkout of <paramref name="slug"/> that a pane is in, or null.</summary>
    public string? CheckoutOf(string slug) => _checkouts.GetValueOrDefault(slug);

    /// <summary>
    /// A local checkout for <paramref name="item"/>: of its repository (a GitHub item, an Azure DevOps pull request), or
    /// of any repository of its project (an Azure DevOps work item); null when no pane is in one.
    /// </summary>
    public string? CheckoutOf(InboxItem item)
    {
        if (!item.IsAzureDevOps) return CheckoutOf(item.Repo);
        string? repo = item.IsPullRequest ? item.Repo : null;
        return _checkouts.GetValueOrDefault(AzureKey(item.Organization ?? "", item.Project ?? "", repo));
    }

    /// <summary>The GitHub cache key: the same repositories, in any order and case, are the same scope.</summary>
    public string Key => string.Join(' ', Repos).ToLowerInvariant();

    /// <summary>The Azure DevOps cache key: the same projects and teams, in any case, are the same scope.</summary>
    public string AzureDevOpsKey => string.Join(' ', Projects.Select(p => p.Name + "[" + string.Join(',', p.Teams) + "]")).ToLowerInvariant();
}

/// <summary>
/// The GitHub part of Issues &amp; PRs: open pull requests waiting for your review, your own open pull requests with
/// their CI state, and open issues assigned to you, in the scope's repositories. One <c>gh api graphql</c> call does it
/// all (three searches per batch of repositories; only gh runs, its token is never read). The cache is
/// <see cref="InboxSource"/>'s.
/// </summary>
internal sealed class GitHubInbox(Func<string[], ToolResult>? gh = null, Func<long>? clock = null, Func<bool>? hasGh = null) : InboxSource(clock)
{
    private const int GhTimeoutMs = 20_000;
    /// <summary>GitHub's limit on a search query's length.</summary>
    internal const int MaxQueryChars = 256;
    private const int PerSearch = 50;

    private readonly Func<string[], ToolResult> _gh = gh ?? (argv => ToolRunner.Run(argv, null, GhTimeoutMs));
    private readonly Func<bool> _hasGh = hasGh ?? (() => ToolRunner.Has("gh"));

    public override string Provider => InboxProvider.GitHub;
    public override bool HasScope(InboxScope scope) => scope.Repos.Count > 0;

    /// <summary>Whether gh is installed (the details pane asks before it runs gh).</summary>
    internal bool HasGh => _hasGh();

    /// <summary>Runs one gh call with the inbox's runner (the details pane's calls; tests hand in a fake).</summary>
    internal ToolResult Run(string[] argv) => _gh(argv);
    protected override string ScopeKey(InboxScope scope) => scope.Key;
    protected override InboxReport Fetch(InboxScope scope) => Fetch(scope.Repos);

    private InboxReport Fetch(IReadOnlyList<string> repos)
    {
        var report = new InboxReport { Repos = [.. repos] };
        if (repos.Count == 0) return report; // nothing to look in: not an error, the overlay says what to do
        if (!_hasGh())
        {
            report.Error = IssueLink.Reason(LookupFailure.GhMissing, 0);
            return report;
        }
        var result = _gh(Arguments(repos));
        if (!result.Ok)
        {
            report.Error = Failure(result);
            return report;
        }
        if (Parse(result.Stdout) is not { } items)
        {
            report.Error = IssueLink.Reason(LookupFailure.Unreadable, 0);
            return report;
        }
        report.Items = items;
        return report;
    }

    /// <summary>gh's failure in a few words: not installed, signed out, too slow, rate limited, or its first line.</summary>
    public static string Failure(ToolResult result)
    {
        if (GitHubParser.IsRateLimited(result.Stderr)) return "GitHub's rate limit was reached: try again in a few minutes";
        var failure = IssueLink.Classify(result.ExitCode, result.Stderr, result.TimedOut, result.StartError is not null);
        return failure is LookupFailure.GhMissing or LookupFailure.SignedOut or LookupFailure.TimedOut
            ? IssueLink.Reason(failure, 0)
            : IssueLink.Reason(LookupFailure.Other, 0, result.Stderr);
    }

    // ---- The query --------------------------------------------------------------------------------------------

    private const string PullRequestFields =
        "fragment P on PullRequest{number title url isDraft updatedAt headRefName headRefOid baseRefName isCrossRepository reviewDecision viewerLatestReview{state} author{login} " +
        "repository{nameWithOwner} commits(last:1){nodes{commit{statusCheckRollup{state}}}}}";
    private const string IssueFields = "fragment I on Issue{number title url updatedAt author{login} repository{nameWithOwner}}";

    /// <summary>The search qualifiers of each section, before the repositories.</summary>
    internal static string Qualifiers(string section) => section switch
    {
        InboxSection.ReviewRequested => "is:pr is:open archived:false review-requested:@me sort:updated-desc",
        InboxSection.MyPullRequest => "is:pr is:open archived:false author:@me sort:updated-desc",
        _ => "is:issue is:open archived:false assignee:@me sort:updated-desc",
    };

    private static string Alias(string section) => section switch
    {
        InboxSection.ReviewRequested => "r",
        InboxSection.MyPullRequest => "m",
        _ => "a",
    };

    /// <summary>The repositories in batches whose search queries stay under GitHub's length limit.</summary>
    internal static List<List<string>> Batches(IReadOnlyList<string> repos)
    {
        int room = MaxQueryChars - Qualifiers(InboxSection.ReviewRequested).Length;
        foreach (string section in InboxSection.All) room = Math.Min(room, MaxQueryChars - Qualifiers(section).Length);
        var batches = new List<List<string>>();
        List<string>? batch = null;
        int used = 0;
        foreach (string repo in repos)
        {
            int cost = " repo:".Length + repo.Length;
            if (batch is null || used + cost > room)
            {
                batch = [];
                batches.Add(batch);
                used = 0;
            }
            batch.Add(repo);
            used += cost;
        }
        return batches;
    }

    /// <summary>The search query of one section over one batch of repositories.</summary>
    internal static string SearchQuery(string section, IEnumerable<string> batch)
    {
        var sb = new StringBuilder(Qualifiers(section));
        foreach (string repo in batch) sb.Append(" repo:").Append(repo);
        return sb.ToString();
    }

    /// <summary>
    /// <c>gh api graphql</c> with the query and one variable per search (r0, m0, a0, r1, …): the search strings go in
    /// as variables, never into the query text.
    /// </summary>
    internal static string[] Arguments(IReadOnlyList<string> repos)
    {
        var batches = Batches(repos);
        var variables = new StringBuilder();
        var fields = new StringBuilder();
        var argv = new List<string> { "gh", "api", "graphql" };
        for (int b = 0; b < batches.Count; b++)
        {
            foreach (string section in InboxSection.All)
            {
                string name = Alias(section) + b.ToString(CultureInfo.InvariantCulture);
                if (variables.Length > 0) variables.Append(',');
                variables.Append('$').Append(name).Append(":String!");
                string fragment = section == InboxSection.AssignedIssue ? "I" : "P";
                fields.Append(name).Append(":search(query:$").Append(name).Append(",type:ISSUE,first:").Append(PerSearch)
                    .Append("){nodes{...").Append(fragment).Append("}} ");
                argv.Add("-f");
                argv.Add($"{name}={SearchQuery(section, batches[b])}");
            }
        }
        string query = $"query({variables}){{{fields.ToString().TrimEnd()}}} {PullRequestFields} {IssueFields}";
        argv.InsertRange(3, ["-f", "query=" + query]);
        return [.. argv];
    }

    // ---- The answer -------------------------------------------------------------------------------------------

    /// <summary>
    /// The items of gh's answer, each section's newest first and every item once; null when it can't be read. Nodes
    /// that are neither a pull request nor an issue (an empty object) are skipped.
    /// </summary>
    public static List<InboxItem>? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            var bySection = new Dictionary<string, List<InboxItem>>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var search in data.EnumerateObject())
                if (SectionOfAlias(search.Name) is { } section) AddSearch(search.Value, section, bySection, seen);
            var items = new List<InboxItem>();
            foreach (string section in InboxSection.All)
            {
                if (!bySection.TryGetValue(section, out var list)) continue;
                list.Sort((a, b) => string.CompareOrdinal(b.UpdatedAt, a.UpdatedAt)); // ISO 8601 in UTC sorts as text
                items.AddRange(list);
            }
            return items;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>One search's nodes into their section's list, each item once.</summary>
    private static void AddSearch(JsonElement search, string section, Dictionary<string, List<InboxItem>> bySection, HashSet<string> seen)
    {
        if (!search.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array) return;
        foreach (var node in nodes.EnumerateArray())
        {
            if (ItemOf(node, section) is not { } item || !seen.Add(section + " " + item.Repo + "#" + item.Number)) continue;
            if (!bySection.TryGetValue(section, out var list))
            {
                list = [];
                bySection[section] = list;
            }
            list.Add(item);
        }
    }

    private static string? SectionOfAlias(string alias) => alias.Length < 2 || !char.IsAsciiDigit(alias[1]) ? null : alias[0] switch
    {
        'r' => InboxSection.ReviewRequested,
        'm' => InboxSection.MyPullRequest,
        'a' => InboxSection.AssignedIssue,
        _ => null,
    };

    private static InboxItem? ItemOf(JsonElement node, string section)
    {
        if (node.ValueKind != JsonValueKind.Object) return null;
        int number = Int(node, "number");
        if (number <= 0) return null;
        if (Str(Get(node, "repository", "nameWithOwner")) is not { } repo || !InboxScope.IsSlug(repo)) return null;
        string? url = Str(Get(node, "url"));
        return new InboxItem
        {
            Section = section,
            Repo = repo,
            Number = number,
            Title = Flatten(Str(Get(node, "title")) ?? ""),
            Url = GitHubParser.IsGitHubUrl(url) ? url! : "",
            Author = Str(Get(node, "author", "login")),
            UpdatedAt = Str(Get(node, "updatedAt")),
            IsDraft = Get(node, "isDraft") is { ValueKind: JsonValueKind.True },
            Checks = section == InboxSection.AssignedIssue ? null : ChecksOf(node),
            ReviewDecision = Str(Get(node, "reviewDecision")) is { Length: > 0 } decision ? decision : null,
            MyVote = MyReview(Str(Get(node, "viewerLatestReview", "state"))),
            HeadBranch = Str(Get(node, "headRefName")),
            BaseBranch = Str(Get(node, "baseRefName")),
            CrossRepository = Get(node, "isCrossRepository") is { ValueKind: JsonValueKind.True },
            HeadCommit = Str(Get(node, "headRefOid")) is { } head && Ci.CiText.IsCommit(head) ? head : null,
        };
    }

    /// <summary>
    /// Your latest review as your vote: APPROVED or CHANGES_REQUESTED. A comment, a pending (unsent) or a dismissed review
    /// isn't a vote, so the pull request still needs yours.
    /// </summary>
    internal static string? MyReview(string? state) => state switch
    {
        "APPROVED" => InboxVote.Approved,
        "CHANGES_REQUESTED" => InboxVote.ChangesRequested,
        _ => null,
    };

    /// <summary>The last commit's statusCheckRollup state as "pass", "fail" or "pending"; null when it has no checks.</summary>
    private static string? ChecksOf(JsonElement node)
    {
        if (Get(node, "commits", "nodes") is not { ValueKind: JsonValueKind.Array } commits) return null;
        string? state = null;
        foreach (var commit in commits.EnumerateArray()) state = Str(Get(commit, "commit", "statusCheckRollup", "state"));
        return state?.ToUpperInvariant() switch
        {
            "SUCCESS" => "pass",
            "FAILURE" or "ERROR" => "fail",
            "PENDING" or "EXPECTED" => "pending",
            _ => null,
        };
    }

    private static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (string p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var next)) return null;
            e = next;
        }
        return e;
    }

    /// <summary>One line: line breaks, tabs and other control characters become single spaces.</summary>
    internal static string Flatten(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().TrimEnd();
    }

    private static string? Str(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
}

/// <summary>The words the overlay and the CLI show for an item.</summary>
internal static class InboxText
{
    /// <summary>How long ago <paramref name="updatedAt"/> was: "now", "5m", "3h", "2d", "6w"; "" when it can't be read.</summary>
    public static string Age(string? updatedAt, DateTimeOffset now)
    {
        if (!DateTimeOffset.TryParse(updatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return "";
        var span = now - at;
        if (span.TotalMinutes < 1) return "now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}m";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}h";
        return span.TotalDays < 14 ? $"{(int)span.TotalDays}d" : $"{(int)(span.TotalDays / 7)}w";
    }

    /// <summary>The checks in a word or two: "checks passed", "checks failed", "checks running"; "" without checks.</summary>
    public static string ChecksText(string? checks) => checks switch
    {
        "pass" => "checks passed",
        "fail" => "checks failed",
        "pending" => "checks running",
        _ => "",
    };

    /// <summary>
    /// What the second line of a row says after the repository, number and checks: the author (not on your own), the
    /// vote (<see cref="VoteText"/>), the branch of a bot's pull request, a work item's state, and whom a team's work item
    /// is assigned to.
    /// </summary>
    public static string Detail(InboxItem item)
    {
        var parts = new List<string>(4);
        if (item.Section != InboxSection.MyPullRequest && item.Author is { Length: > 0 } author) parts.Add(author);
        if (VoteText(item) is { } vote) parts.Add(vote);
        if (item.Bot && item.HeadBranch is { Length: > 0 } branch) parts.Add(branch);
        if (item.State is { Length: > 0 } state) parts.Add(state);
        if (item.Team && !item.IsPullRequest) parts.Add(item.AssignedTo is { Length: > 0 } who ? who : "unassigned");
        return string.Join("  ·  ", parts);
    }

    /// <summary>
    /// The vote a row shows. On a review request it is yours ("approved" means you approved); without yours, the
    /// others' decision says whose it is ("others: approved"). On your own pull request it is the reviewers'.
    /// </summary>
    public static string? VoteText(InboxItem item)
    {
        if (item.Section != InboxSection.ReviewRequested) return Decision(item.ReviewDecision);
        if (Decision(item.MyVote) is { } mine) return mine;
        return Decision(item.ReviewDecision) is { } others ? "others: " + others : null;
    }

    /// <summary>The review decision (GitHub) or the reviewers' votes (Azure DevOps) in a word or two; null when there is none.</summary>
    public static string? Decision(string? decision) => decision switch
    {
        InboxVote.Approved => "approved",
        InboxVote.ChangesRequested => "changes requested",
        InboxVote.Rejected => "rejected",
        InboxVote.WaitingForAuthor => "waiting for author",
        _ => null,
    };

    /// <summary>
    /// The age a row shows: how long ago it was updated, or for an Azure DevOps pull request, whose list has no update
    /// time, how long ago it was opened ("opened 2d").
    /// </summary>
    public static string AgeText(InboxItem item, DateTimeOffset now)
    {
        string age = Age(item.UpdatedAt, now);
        return age.Length > 0 && item.IsAzureDevOps && item.IsPullRequest ? "opened " + age : age;
    }

    /// <summary>
    /// Where the item is and its number: "acme/app #46" (GitHub), "web/api !128" (an Azure DevOps pull request),
    /// "web · Bug #4211" (a work item, with its type). <paramref name="compact"/>: the CLI's, "acme/app#46".
    /// </summary>
    public static string Reference(InboxItem item, bool compact = false)
    {
        string gap = compact ? "" : " ";
        if (!item.IsAzureDevOps) return $"{item.Repo}{gap}#{item.Number}";
        if (item.IsPullRequest) return $"{item.Project}/{item.Repo}{gap}!{item.Number}";
        string type = item.WorkItemType is { Length: > 0 } t ? t + " " : "";
        return $"{item.Project}{(compact ? " " : " · ")}{type}#{item.Number}";
    }

    /// <summary>An ISO 8601 time as a point in time to sort by; the earliest when it can't be read.</summary>
    public static DateTimeOffset When(string? at) =>
        DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;
}
