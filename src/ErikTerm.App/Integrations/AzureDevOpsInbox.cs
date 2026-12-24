using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Integrations.Ci;

namespace ErikTerm.App.Integrations;

// The JSON of `az repos pr list` (GitPullRequest, the fields the inbox reads; every key optional) and `az boards area
// team list` (TeamFieldValues), `az devops team show` (WebApiTeam), `az boards iteration team list`
// (TeamSettingsIteration). Work items and the connection data are read with JsonDocument: their field names have dots.

internal sealed class AdoInboxPr
{
    public int PullRequestId { get; set; }
    public string? Title { get; set; }
    public bool? IsDraft { get; set; }
    public string? SourceRefName { get; set; }
    public string? TargetRefName { get; set; }
    public string? CreationDate { get; set; }
    public AdoInboxRepository? Repository { get; set; }
    public AdoInboxIdentity? CreatedBy { get; set; }
    public List<AdoInboxReviewer>? Reviewers { get; set; }
    /// <summary>Set on a pull request from a fork: its branch isn't on this repository.</summary>
    public AdoInboxForkRef? ForkSource { get; set; }
    /// <summary>The source branch's commit the pull request was last merged from: its head.</summary>
    public AdoCommitRef? LastMergeSourceCommit { get; set; }
}

internal sealed class AdoInboxRepository
{
    public string? Name { get; set; }
    public AdoInboxProjectRef? Project { get; set; }
}

internal sealed class AdoInboxProjectRef
{
    public string? Name { get; set; }
}

internal sealed class AdoInboxIdentity
{
    public string? Id { get; set; }
    public string? DisplayName { get; set; }
}

/// <summary>A reviewer: vote 10 approved, 5 approved with suggestions, 0 none, -5 waiting for the author, -10 rejected.</summary>
internal sealed class AdoInboxReviewer
{
    public string? Id { get; set; }
    public string? DisplayName { get; set; }
    public int? Vote { get; set; }
}

internal sealed class AdoInboxForkRef
{
    public string? Name { get; set; }
}

internal sealed class AdoTeam
{
    public string? Id { get; set; }
    public string? Name { get; set; }
}

internal sealed class AdoTeamFieldValues
{
    public AdoTeamField? Field { get; set; }
    public List<AdoTeamFieldValue>? Values { get; set; }
}

internal sealed class AdoTeamField
{
    public string? ReferenceName { get; set; }
}

internal sealed class AdoTeamFieldValue
{
    public string? Value { get; set; }
    public bool IncludeChildren { get; set; }
}

internal sealed class AdoIteration
{
    public string? Path { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(List<AdoInboxPr>))]
[JsonSerializable(typeof(AdoTeam))]
[JsonSerializable(typeof(AdoTeamFieldValues))]
[JsonSerializable(typeof(List<AdoIteration>))]
internal sealed partial class AdoInboxJsonContext : JsonSerializerContext;

/// <summary>
/// The Azure DevOps part of Issues &amp; PRs, through az and its azure-devops extension, per project of the scope:
/// active pull requests you review (<c>az repos pr list --reviewer</c>) and that you created (<c>--creator</c>, with the
/// build policies of <c>az repos pr policy list</c> as their checks), and open work items assigned to you (WIQL with
/// <c>@Me</c> through <c>az boards query</c>). A configured team adds the pull requests it reviews and its open work items
/// in its area paths and current iteration, marked "team". "You" is the identity az signs in as: its id comes from the
/// connection data (<c>az devops invoke --area Location --resource connectionData</c>), which any signed-in user may
/// read; when that call isn't possible, az's own "me" stands in. Every call names <c>--org</c> and <c>--project</c>, so
/// <c>az devops configure</c> defaults don't matter, and no token is read. The calls run side by side.
/// </summary>
internal sealed class AzureDevOpsInbox(Func<string[], ToolResult>? az = null, Func<long>? clock = null, Func<bool>? hasAz = null) : InboxSource(clock)
{
    /// <summary>The reviewers' votes as a review decision, besides GitHub's APPROVED.</summary>
    public const string Rejected = InboxVote.Rejected, WaitingForAuthor = InboxVote.WaitingForAuthor, Approved = InboxVote.Approved;
    /// <summary>At most this many of your pull requests get their policies looked up (one az call each).</summary>
    public const int MaxPolicyLookups = 10;
    /// <summary>A team's work items are cut here, newest first.</summary>
    public const int MaxTeamWorkItems = 50;
    private const int MaxPullRequests = 100;
    /// <summary>At most this many az processes run at once (each is a Python process of its own).</summary>
    private const int Parallelism = 6;
    private const string Az = "az", Me = "me", Unreadable = "az's answer couldn't be read";
    private const string Boards = "boards", TeamOption = "--team", Reviewer = "--reviewer";
    private const string Fields = "[System.Id], [System.Title], [System.WorkItemType], [System.State], [System.ChangedDate], [System.AssignedTo]";
    private const string OpenStates = "[System.State] NOT IN ('Closed', 'Done', 'Removed')";

    private readonly Func<string[], ToolResult> _az = az ?? (argv => ToolRunner.Run(argv, null, AzureDevOpsCi.TimeoutMs));
    private readonly Func<bool> _hasAz = hasAz ?? (() => ToolRunner.Has(Az));
    private readonly SemaphoreSlim _azGate = new(Parallelism, Parallelism);
    /// <summary>Your identity's id per organization, from the last fetch's connection data (the details pane marks "you" with it).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _me = new(StringComparer.OrdinalIgnoreCase);

    public override string Provider => InboxProvider.AzureDevOps;
    public override bool HasScope(InboxScope scope) => scope.Projects.Count > 0;
    protected override string ScopeKey(InboxScope scope) => scope.AzureDevOpsKey;

    protected override InboxReport Fetch(InboxScope scope)
    {
        var report = new InboxReport { Projects = [.. scope.Projects.Select(p => p.Name)] };
        if (scope.Projects.Count == 0) return report;
        if (!_hasAz())
        {
            report.Error = "az isn't installed";
            return report;
        }
        var orgs = scope.Projects.Select(p => p.Organization).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var who = RunAll([.. orgs.Select(ConnectionDataArgv)]);
        for (int i = 0; i < orgs.Count; i++) RememberMe(orgs[i], who[i]);
        var parts = new (List<InboxItem> Items, string? Error)[scope.Projects.Count];
        Parallel.For(0, parts.Length, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, i =>
        {
            var project = scope.Projects[i];
            var me = MeFrom(who[orgs.FindIndex(o => o.Equals(project.Organization, StringComparison.OrdinalIgnoreCase))]);
            parts[i] = me.Error is { } error ? ([], error) : ProjectItems(project, me.Id!);
        });
        report.Items = InboxProviders.Ordered(parts.SelectMany(p => p.Items));
        report.Error = parts.Select(p => p.Error).FirstOrDefault(e => e is not null);
        return report;
    }

    /// <summary>Whether az is installed (the details pane asks before it runs az).</summary>
    internal bool HasAz => _hasAz();

    /// <summary>Your identity's id in <paramref name="org"/>, when a connection data answer gave it; else null.</summary>
    internal string? KnownMe(string org) => _me.GetValueOrDefault(org);

    /// <summary>Keeps your identity's id in <paramref name="org"/> from a connection data answer that has one.</summary>
    internal void RememberMe(string org, ToolResult connectionData)
    {
        if (connectionData.Ok && AuthenticatedUser(connectionData.Stdout) is { } id) _me[org] = id;
    }

    /// <summary>
    /// Runs <paramref name="calls"/> side by side (at most <see cref="Parallelism"/> az at once, over all projects and
    /// the details pane's calls); the answers in order.
    /// </summary>
    internal ToolResult[] RunAll(IReadOnlyList<string[]> calls)
    {
        var results = new ToolResult[calls.Count];
        Parallel.For(0, calls.Count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, i =>
        {
            _azGate.Wait();
            try { results[i] = _az(calls[i]); }
            finally { _azGate.Release(); }
        });
        return results;
    }

    // ---- The calls ----------------------------------------------------------------------------------------------

    private static string OrgUrl(string org) => "https://dev.azure.com/" + Uri.EscapeDataString(org);

    private static string[] Common(string org) => ["--org", OrgUrl(org), "--detect", "false", "--only-show-errors", "--output", "json"];

    /// <summary>The project and organization, explicitly: <c>--project</c> and <see cref="Common"/>.</summary>
    private static string[] InProject(InboxAzureProject p) => ["--project=" + p.Project, .. Common(p.Organization)]; // as one argument: a project's name can come from a remote URL

    /// <summary>The signed-in identity, from the location service's connection data.</summary>
    internal static string[] ConnectionDataArgv(string org) =>
        [Az, "devops", "invoke", "--area", "Location", "--resource", "connectionData", "--api-version", "7.1-preview", .. Common(org)];

    /// <summary>Active pull requests of the project where <paramref name="who"/> (an id, or "me") is <paramref name="role"/> (--reviewer, --creator).</summary>
    internal static string[] PullRequestsArgv(InboxAzureProject p, string role, string who) =>
        [Az, "repos", "pr", "list", "--status", "active", role, who, "--top", MaxPullRequests.ToString(CultureInfo.InvariantCulture), .. InProject(p)];

    internal static string[] QueryArgv(InboxAzureProject p, string wiql) => [Az, Boards, "query", "--wiql", wiql, .. InProject(p)];

    internal static string[] TeamArgv(InboxAzureProject p, string team) => [Az, "devops", "team", "show", TeamOption, team, .. InProject(p)];

    internal static string[] TeamAreasArgv(InboxAzureProject p, string team) => [Az, Boards, "area", "team", "list", TeamOption, team, .. InProject(p)];

    internal static string[] TeamIterationArgv(InboxAzureProject p, string team) =>
        [Az, Boards, "iteration", "team", "list", TeamOption, team, "--timeframe", "current", .. InProject(p)];

    internal static string[] PolicyArgv(InboxAzureProject p, int pr) => AzureDevOpsCi.PolicyArgv(new CiRemote(CiHost.AzureDevOps, null, p.Organization, p.Project), pr);

    /// <summary>A string in WIQL: in single quotes, a quote doubled.</summary>
    internal static string Quote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Your open work items in the project, recently changed first.</summary>
    internal static string MineQuery(string project) =>
        $"SELECT {Fields} FROM WorkItems WHERE [System.TeamProject] = {Quote(project)} AND [System.AssignedTo] = @Me AND {OpenStates} ORDER BY [System.ChangedDate] DESC";

    /// <summary>
    /// The team's open work items: in its area paths (with or without the paths under them, as the team has them) and,
    /// when there is one, its current iteration. Null when the team has no area path to look in.
    /// </summary>
    internal static string? TeamQuery(string project, AdoTeamFieldValues? areas, string? iteration)
    {
        string field = areas?.Field?.ReferenceName is { Length: > 0 } f && f.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_') ? f : "System.AreaPath";
        var paths = (areas?.Values ?? []).Where(v => v.Value is { Length: > 0 })
            .Select(v => $"[{field}] {(v.IncludeChildren ? "UNDER" : "=")} {Quote(v.Value!)}").ToList();
        if (paths.Count == 0) return null;
        var sb = new StringBuilder($"SELECT {Fields} FROM WorkItems WHERE [System.TeamProject] = {Quote(project)} AND {OpenStates}");
        sb.Append(" AND (").Append(string.Join(" OR ", paths)).Append(')');
        if (iteration is { Length: > 0 }) sb.Append(" AND [System.IterationPath] = ").Append(Quote(iteration));
        return sb.Append(" ORDER BY [System.ChangedDate] DESC").ToString();
    }

    // ---- Who you are --------------------------------------------------------------------------------------------

    /// <summary>
    /// Your identity's id from the connection data; "me" (az looks it up itself) when the call failed for another reason
    /// than signing in, the extension, the network or time; else the failure.
    /// </summary>
    internal static (string? Id, string? Error) MeFrom(ToolResult r)
    {
        if (r.Ok && AuthenticatedUser(r.Stdout) is { } id) return (id, null);
        if (r.Ok) return (Me, null);
        return CiText.Classify(in r) is CiOutcome.SignedOut or CiOutcome.NoExtension or CiOutcome.TimedOut or CiOutcome.Offline || r.StartError is not null
            ? (null, Failure(r))
            : (Me, null);
    }

    /// <summary>The <c>authenticatedUser.id</c> of a connectionData answer, when it is a GUID.</summary>
    internal static string? AuthenticatedUser(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("authenticatedUser", out var user)
                && user.ValueKind == JsonValueKind.Object && user.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                && Guid.TryParse(id.GetString(), out var guid) ? guid.ToString("D") : null;
        }
        catch (JsonException) { return null; }
    }

    // ---- One project --------------------------------------------------------------------------------------------

    /// <summary>The project's items, or why they couldn't be fetched (a team's failure keeps yours).</summary>
    private (List<InboxItem> Items, string? Error) ProjectItems(InboxAzureProject p, string me)
    {
        var first = RunAll([PullRequestsArgv(p, Reviewer, me), PullRequestsArgv(p, "--creator", me), QueryArgv(p, MineQuery(p.Project))]);
        if (FirstFailure(first) is { } failed) return ([], ProjectFailure(p, failed));
        if (Prs(first[0].Stdout) is not { } review || Prs(first[1].Stdout) is not { } mine || WorkItems(first[2].Stdout) is not { } assigned)
            return ([], $"{p.Name}: {Unreadable}");

        var items = new List<InboxItem>();
        items.AddRange(review.Select(pr => PrItem(pr, p, InboxSection.ReviewRequested, me)));
        items.AddRange(WithChecks(p, [.. mine.Select(pr => PrItem(pr, p, InboxSection.MyPullRequest))]));
        items.AddRange(assigned.Select(w => WorkItem(w, p)));
        string? error = null;
        foreach (string team in p.Teams)
        {
            var (teamItems, teamError) = TeamItems(p, team, items, me);
            items.AddRange(teamItems);
            error ??= teamError;
        }
        return (items, error);
    }

    /// <summary>Your pull requests with their build policies' state (the first <see cref="MaxPolicyLookups"/>; a failed lookup leaves it out).</summary>
    private List<InboxItem> WithChecks(InboxAzureProject p, List<InboxItem> mine)
    {
        var looked = mine.Take(MaxPolicyLookups).ToList();
        var answers = RunAll([.. looked.Select(i => PolicyArgv(p, i.Number))]);
        for (int i = 0; i < looked.Count; i++)
            if (answers[i].Ok) looked[i].Checks = Checks(Parse(answers[i].Stdout, AdoJsonContext.Default.ListAdoPolicy));
        return mine;
    }

    /// <summary>
    /// A team's pull requests to review and its work items, without those already listed (<paramref name="listed"/>),
    /// marked <see cref="InboxItem.Team"/>; or why the team couldn't be looked at.
    /// </summary>
    private (List<InboxItem> Items, string? Error) TeamItems(InboxAzureProject p, string team, List<InboxItem> listed, string me)
    {
        var first = RunAll([TeamArgv(p, team), TeamAreasArgv(p, team), TeamIterationArgv(p, team)]);
        if (!first[0].Ok) return ([], $"team {team} of {p.Name}: {Failure(first[0])}");
        if (Parse(first[0].Stdout, AdoInboxJsonContext.Default.AdoTeam)?.Id is not { Length: > 0 } teamId || !Guid.TryParse(teamId, out _))
            return ([], $"team {team} of {p.Name}: {Unreadable}");
        var areas = first[1].Ok ? Parse(first[1].Stdout, AdoInboxJsonContext.Default.AdoTeamFieldValues) : null;
        string? iteration = first[2].Ok ? Parse(first[2].Stdout, AdoInboxJsonContext.Default.ListAdoIteration)?.FirstOrDefault()?.Path : null;
        string? query = TeamQuery(p.Project, areas, iteration);

        var second = RunAll(query is null ? [PullRequestsArgv(p, Reviewer, teamId)] : [PullRequestsArgv(p, Reviewer, teamId), QueryArgv(p, query)]);
        var items = new List<InboxItem>();
        if (second[0].Ok && Prs(second[0].Stdout) is { } prs)
            items.AddRange(TeamPullRequests(prs, p, listed, me));
        if (second.Length > 1 && second[1].Ok && WorkItems(second[1].Stdout) is { } work)
            items.AddRange(TeamWorkItems(work, p, listed));
        string? error = FirstFailure(second) is { } failed ? $"team {team} of {p.Name}: {Failure(failed)}" : null;
        return (items, error);
    }

    /// <summary>The team's review requests that aren't yours already, nor pull requests you made.</summary>
    internal static IEnumerable<InboxItem> TeamPullRequests(List<AdoInboxPr> prs, InboxAzureProject p, List<InboxItem> listed, string? me = null)
    {
        var known = listed.Where(i => i.IsPullRequest).Select(i => i.Number).ToHashSet();
        foreach (var pr in prs.Where(pr => known.Add(pr.PullRequestId)))
        {
            var item = PrItem(pr, p, InboxSection.ReviewRequested, me);
            item.Team = true;
            yield return item;
        }
    }

    /// <summary>The team's work items that aren't yours already, at most <see cref="MaxTeamWorkItems"/>.</summary>
    internal static IEnumerable<InboxItem> TeamWorkItems(List<JsonElement> work, InboxAzureProject p, List<InboxItem> listed)
    {
        var known = listed.Where(i => !i.IsPullRequest).Select(i => i.Number).ToHashSet();
        return work.Select(w => WorkItem(w, p)).Where(i => i.Number > 0 && known.Add(i.Number)).Take(MaxTeamWorkItems)
            .Select(i => { i.Team = true; return i; });
    }

    // ---- Reading the answers ------------------------------------------------------------------------------------

    private static T? Parse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(json, type); }
        catch (JsonException) { return null; }
    }

    /// <summary>The pull requests of <c>az repos pr list</c>, or null when it can't be read.</summary>
    internal static List<AdoInboxPr>? Prs(string json) => Parse(json, AdoInboxJsonContext.Default.ListAdoInboxPr)?.Where(pr => pr.PullRequestId > 0).ToList();

    /// <summary>
    /// The work items of <c>az boards query</c> (copies, so the document can go), or null when it can't be read. az prints
    /// nothing when no work item matched.
    /// </summary>
    internal static List<JsonElement>? WorkItems(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array ? [.. doc.RootElement.EnumerateArray().Select(e => e.Clone())] : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// A pull request as an item of <paramref name="section"/>; its web page is built from the organization, project and
    /// repository. <paramref name="me"/>: your identity's id, whose vote is <see cref="InboxItem.MyVote"/>.
    /// </summary>
    internal static InboxItem PrItem(AdoInboxPr pr, InboxAzureProject p, string section, string? me = null)
    {
        string repo = pr.Repository?.Name ?? "";
        string project = pr.Repository?.Project?.Name is { Length: > 0 } name ? name : p.Project;
        return new InboxItem
        {
            Provider = InboxProvider.AzureDevOps,
            Section = section,
            Organization = p.Organization,
            Project = project,
            Repo = repo,
            Number = pr.PullRequestId,
            Title = GitHubInbox.Flatten(pr.Title ?? ""),
            Url = repo.Length > 0 ? $"{ProjectUrl(p.Organization, project)}/_git/{Uri.EscapeDataString(repo)}/pullrequest/{pr.PullRequestId}" : "",
            Author = pr.CreatedBy?.DisplayName,
            UpdatedAt = Utc(pr.CreationDate),
            IsDraft = pr.IsDraft == true,
            ReviewDecision = Vote(pr.Reviewers),
            MyVote = MyVote(pr.Reviewers, me),
            HeadBranch = pr.SourceRefName is { } source && source.StartsWith("refs/heads/", StringComparison.Ordinal) ? CiText.ShortRef(source) : null,
            BaseBranch = pr.TargetRefName is { } target && target.StartsWith("refs/heads/", StringComparison.Ordinal) ? CiText.ShortRef(target) : null,
            CrossRepository = pr.ForkSource is not null,
            HeadCommit = CiText.IsCommit(pr.LastMergeSourceCommit?.CommitId) ? pr.LastMergeSourceCommit!.CommitId : null,
        };
    }

    private static string ProjectUrl(string org, string project) => OrgUrl(org) + "/" + Uri.EscapeDataString(project);

    /// <summary>The reviewers' votes in a word: any rejection, else any "waiting for the author", else any approval; null without votes.</summary>
    internal static string? Vote(List<AdoInboxReviewer>? reviewers)
    {
        var votes = (reviewers ?? []).Select(r => r.Vote ?? 0).ToList();
        if (votes.Any(v => v <= -10)) return Rejected;
        if (votes.Any(v => v < 0)) return WaitingForAuthor;
        return votes.Any(v => v >= 5) ? Approved : null;
    }

    /// <summary>
    /// Your own vote among the reviewers (by identity id): 10 and 5 (with suggestions) approved, -5 waiting for the author,
    /// -10 rejected; null for 0, when you aren't among them, or when your id isn't known (az's "me" stood in).
    /// </summary>
    internal static string? MyVote(List<AdoInboxReviewer>? reviewers, string? me)
    {
        if (!Guid.TryParse(me, out var id)) return null;
        var mine = (reviewers ?? []).FirstOrDefault(r => Guid.TryParse(r.Id, out var reviewer) && reviewer == id);
        return (mine?.Vote ?? 0) switch
        {
            >= 5 => InboxVote.Approved,
            <= -10 => InboxVote.Rejected,
            < 0 => InboxVote.WaitingForAuthor,
            _ => null,
        };
    }

    /// <summary>The build policies' state as the inbox's checks: "fail", "pending" or "pass"; null without build policies.</summary>
    internal static string? Checks(List<AdoPolicy>? policies)
    {
        var marks = (policies ?? [])
            .Where(p => p.Configuration?.IsEnabled != false && string.Equals(p.Configuration?.Type?.DisplayName, "Build", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Context?.IsExpired == true ? CiMark.Waiting : AzureDevOpsCi.PolicyMark(p.Status)).ToList();
        if (marks.Count == 0 || marks.All(m => m == CiMark.Skipped)) return null;
        if (marks.Contains(CiMark.Fail)) return "fail";
        return marks.All(m => m is CiMark.Pass or CiMark.Skipped) ? "pass" : "pending";
    }

    /// <summary>A work item of <c>az boards query</c> as an assigned item; its page is the project's work item form.</summary>
    internal static InboxItem WorkItem(JsonElement w, InboxAzureProject p)
    {
        var fields = w.ValueKind == JsonValueKind.Object && w.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
        int id = w.ValueKind == JsonValueKind.Object && w.TryGetProperty("id", out var i) && i.TryGetInt32(out int n) ? n : 0;
        return new InboxItem
        {
            Provider = InboxProvider.AzureDevOps,
            Section = InboxSection.AssignedIssue,
            Organization = p.Organization,
            Project = p.Project,
            Number = id,
            Title = GitHubInbox.Flatten(Field(fields, "System.Title") ?? ""),
            Url = id > 0 ? $"{ProjectUrl(p.Organization, p.Project)}/_workitems/edit/{id.ToString(CultureInfo.InvariantCulture)}" : "",
            UpdatedAt = Utc(Field(fields, "System.ChangedDate")),
            WorkItemType = Field(fields, "System.WorkItemType"),
            State = Field(fields, "System.State"),
            AssignedTo = Field(fields, "System.AssignedTo"),
        };
    }

    /// <summary>A field's text: a string, or an identity's displayName ("System.AssignedTo"); null when it isn't there.</summary>
    private static string? Field(JsonElement fields, string name)
    {
        if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("displayName", out var display)) v = display;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>An az time ("2026-12-06T09:14:03.512345+00:00", "…Z") as "2026-12-06T09:14:03Z"; null when it can't be read.</summary>
    internal static string? Utc(string? at) =>
        CiText.Time(at)?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // ---- Failures -----------------------------------------------------------------------------------------------

    /// <summary>The first of <paramref name="results"/> that failed; null when none did.</summary>
    private static ToolResult? FirstFailure(ToolResult[] results)
    {
        int i = Array.FindIndex(results, r => !r.Ok);
        return i >= 0 ? results[i] : null;
    }

    /// <summary>A project's failure: a reason that is the same for every project as it is, else with the project's name.</summary>
    private static string ProjectFailure(InboxAzureProject p, ToolResult r) =>
        CiText.Classify(in r) == CiOutcome.Failed && r.StartError is null ? $"{p.Name}: {Failure(r)}" : Failure(r);

    /// <summary>az's failure in a few words: not installed, no extension, signed out, offline, too slow, or its first line.</summary>
    public static string Failure(ToolResult r)
    {
        if (r.StartError is not null) return "az isn't installed";
        return CiText.Classify(in r) switch
        {
            CiOutcome.NoExtension => "az's azure-devops extension isn't installed (az extension add --name azure-devops)",
            CiOutcome.SignedOut => "az isn't signed in to Azure DevOps (az login)",
            CiOutcome.TimedOut => "Azure DevOps didn't answer in time",
            CiOutcome.Offline => "Azure DevOps can't be reached",
            CiOutcome.RateLimited => "Azure DevOps' rate limit was reached: try again in a few minutes",
            _ => CiFailures.FirstLine(r.Stderr) is { } line ? "az: " + StripError(line) : "az failed",
        };
    }

    private static string StripError(string line) => line.StartsWith("ERROR: ", StringComparison.Ordinal) ? line["ERROR: ".Length..] : line;
}
