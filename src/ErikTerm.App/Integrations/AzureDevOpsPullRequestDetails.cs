using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Integrations.Ci;

namespace ErikTerm.App.Integrations;

// The JSON of `az repos pr show` (a GitPullRequest: the fields the details pane reads, every key optional) and of the
// pull request's threads through `az devops invoke` (GitPullRequestCommentThread in a { count, value } list).

internal sealed class AdoPrDetails
{
    public int PullRequestId { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public bool? IsDraft { get; set; }
    public string? SourceRefName { get; set; }
    public string? TargetRefName { get; set; }
    public string? CreationDate { get; set; }
    public AdoInboxIdentity? CreatedBy { get; set; }
    /// <summary>Set while auto-complete is on: who turned it on.</summary>
    public AdoInboxIdentity? AutoCompleteSetBy { get; set; }
    public AdoCommitRef? LastMergeSourceCommit { get; set; }
    public List<AdoDetailsReviewer>? Reviewers { get; set; }
}

/// <summary>A reviewer as <c>az repos pr show</c> has it: its vote, whether it is required, and whether it is a team or group.</summary>
internal sealed class AdoDetailsReviewer
{
    public string? Id { get; set; }
    public string? DisplayName { get; set; }
    public string? UniqueName { get; set; }
    public int? Vote { get; set; }
    public bool? IsRequired { get; set; }
    public bool? IsContainer { get; set; }
    public bool? HasDeclined { get; set; }
}

internal sealed class AdoThreadList
{
    public List<AdoThread>? Value { get; set; }
}

/// <summary>A thread: active, pending, fixed, wontFix, closed, byDesign (or none: the system's own notes).</summary>
internal sealed class AdoThread
{
    public string? Status { get; set; }
    public bool? IsDeleted { get; set; }
    public List<AdoThreadComment>? Comments { get; set; }
}

internal sealed class AdoThreadComment
{
    /// <summary>text (a person's), system, codeChange.</summary>
    public string? CommentType { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(AdoPrDetails))]
[JsonSerializable(typeof(AdoThreadList))]
internal sealed partial class AdoDetailsJsonContext : JsonSerializerContext;

/// <summary>The four answers the details pane reads, in the order they are asked.</summary>
internal readonly record struct AdoDetailsAnswers(ToolResult Show, ToolResult Policies, ToolResult WorkItems, ToolResult Threads);

/// <summary>
/// An Azure DevOps pull request's details for Issues &amp; PRs' details pane: <c>az repos pr show</c> (title, description,
/// author, target, draft, merge status, auto-complete, the reviewers with their votes), <c>az repos pr policy list</c>
/// (the policies, as the CI box shows them), <c>az repos pr work-item list</c> and the threads through <c>az devops
/// invoke</c>, side by side through the inbox's az gate, every call with <c>--org</c> and <c>--detect false</c> (and the
/// project where az takes one). "You" is the identity of the inbox's connection data, asked for along when not known yet.
/// </summary>
internal static class AzureDevOpsPullRequestDetails
{
    private static readonly string[] OpenThreads = ["active", "pending"];
    private static readonly string[] ResolvedThreads = ["fixed", "wontfix", "closed", "bydesign"];

    public static string[] ShowArgv(CiRemote remote, int pr) => AzureDevOpsCi.PrArgv(new CiQuery("", "", remote, pr));

    public static string[] WorkItemsArgv(CiRemote remote, int pr) =>
        ["az", "repos", "pr", "work-item", "list", "--id", pr.ToString(CultureInfo.InvariantCulture), .. AzureDevOpsCi.Common(remote)];

    public static string[] ThreadsArgv(CiRemote remote, int pr) =>
        ["az", "devops", "invoke", "--area", "git", "--resource", "pullRequestThreads",
            "--route-parameters", "project=" + remote.Project, "repositoryId=" + remote.Repo, "pullRequestId=" + pr.ToString(CultureInfo.InvariantCulture),
            "--http-method", "GET", "--api-version", "7.1", .. AzureDevOpsCi.Common(remote)];

    /// <summary>Off the main thread: the calls side by side through <paramref name="az"/>'s gate, then <see cref="From"/>.</summary>
    public static PullRequestDetails Load(AzureDevOpsInbox az, InboxItem item)
    {
        if (item is not { Organization: { Length: > 0 } org, Project: { Length: > 0 } project, Repo.Length: > 0, Number: > 0 })
            return PullRequestDetailsText.Failed(item, "it isn't an Azure DevOps pull request");
        if (!az.HasAz) return PullRequestDetailsText.Failed(item, "az isn't installed");
        var remote = new CiRemote(CiHost.AzureDevOps, null, org, project, item.Repo);
        string? me = az.KnownMe(org);
        List<string[]> calls = [ShowArgv(remote, item.Number), AzureDevOpsCi.PolicyArgv(remote, item.Number), WorkItemsArgv(remote, item.Number), ThreadsArgv(remote, item.Number)];
        if (me is null) calls.Add(AzureDevOpsInbox.ConnectionDataArgv(org));
        var r = az.RunAll(calls);
        if (me is null)
        {
            az.RememberMe(org, r[4]);
            me = az.KnownMe(org);
        }
        return From(item, new AdoDetailsAnswers(r[0], r[1], r[2], r[3]), me);
    }

    /// <summary>The details from the answers; each failed one is a line in the pane, the others' parts still show.</summary>
    public static PullRequestDetails From(InboxItem item, AdoDetailsAnswers a, string? me)
    {
        var details = a.Show.Ok ? Parse(a.Show.Stdout, AdoDetailsJsonContext.Default.AdoPrDetails) : null;
        var ciPr = a.Show.Ok ? Parse(a.Show.Stdout, AdoJsonContext.Default.AdoPr) : null;
        var policies = a.Policies.Ok ? Parse(a.Policies.Stdout, AdoJsonContext.Default.ListAdoPolicy) : null;
        var shown = details is null || ciPr is null
            ? PullRequestDetailsText.Failed(item, Reason(a.Show))
            : Of(details, ciPr, policies ?? [], item, me);
        var (linked, linkedError) = WorkItems(a.WorkItems, item);
        var (threads, threadsError) = Threads(a.Threads);
        return shown with
        {
            Policies = true,
            Checks = policies is null ? [] : [.. policies.Where(p => p.Configuration?.IsEnabled != false).Select(p => AzureDevOpsCi.Policy(p, ciPr ?? new AdoPr()))],
            ChecksError = policies is null ? PullRequestDetailsText.Couldnt(PullRequestDetailsText.Policies, Reason(a.Policies)) : null,
            Linked = linked,
            LinkedError = linkedError,
            Threads = threads,
            ThreadsError = threadsError,
        };
    }

    private const string Unreadable = "az's answer couldn't be read";

    /// <summary>Why an answer didn't give what it should: az's failure, or that it couldn't be read.</summary>
    private static string Reason(ToolResult r) => r.Ok ? Unreadable : AzureDevOpsInbox.Failure(r);

    /// <summary>"auto-complete on, set by Dana"; null while it is off.</summary>
    internal static string? AutoComplete(AdoInboxIdentity? setBy)
    {
        if (setBy is null) return null;
        return setBy.DisplayName is { Length: > 0 } name ? "auto-complete on, set by " + name : "auto-complete on";
    }

    internal static PullRequestDetails Of(AdoPrDetails pr, AdoPr ciPr, List<AdoPolicy> policies, InboxItem item, string? me) => new()
    {
        HeadCommit = CiText.IsCommit(pr.LastMergeSourceCommit?.CommitId) ? pr.LastMergeSourceCommit!.CommitId : null,
        Title = GitHubInbox.Flatten(pr.Title ?? item.Title),
        Author = pr.CreatedBy?.DisplayName,
        HeadBranch = pr.SourceRefName is null ? item.HeadBranch : CiText.ShortRef(pr.SourceRefName),
        BaseBranch = pr.TargetRefName is null ? item.BaseBranch : CiText.ShortRef(pr.TargetRefName),
        CreatedAt = AzureDevOpsInbox.Utc(pr.CreationDate),
        Draft = pr.IsDraft == true,
        Mergeable = AzureDevOpsCi.Mergeable(ciPr, policies, out string? blockedBy),
        BlockedBy = blockedBy,
        AutoMerge = AutoComplete(pr.AutoCompleteSetBy),
        Reviewers = Reviewers(pr.Reviewers, me),
        Description = pr.Description ?? "",
    };

    /// <summary>The reviewers: their votes, required ones and teams (groups) marked, and you (<paramref name="me"/>, your identity's id).</summary>
    internal static List<PrReviewer> Reviewers(List<AdoDetailsReviewer>? reviewers, string? me) => [.. (reviewers ?? []).Select(r => new PrReviewer(
        Name(r), r.HasDeclined == true ? PrVote.Declined : Vote(r.Vote), Required: r.IsRequired == true, Team: r.IsContainer == true,
        You: Guid.TryParse(me, out var mine) && Guid.TryParse(r.Id, out var id) && id == mine))];

    /// <summary>A reviewer's name; a team's without its "[project]\" in front.</summary>
    private static string Name(AdoDetailsReviewer r)
    {
        string name = r.DisplayName ?? r.UniqueName ?? "reviewer";
        int cut = name.StartsWith('[') ? name.IndexOf("]\\", StringComparison.Ordinal) : -1;
        return cut > 0 && cut + 2 < name.Length ? name[(cut + 2)..] : name;
    }

    /// <summary>10 approved, 5 approved with suggestions, -5 waiting for the author, -10 rejected, 0 none.</summary>
    internal static PrVote Vote(int? vote) => vote switch
    {
        >= 10 => PrVote.Approved,
        >= 5 => PrVote.ApprovedWithSuggestions,
        <= -10 => PrVote.Rejected,
        < 0 => PrVote.WaitingForAuthor,
        _ => PrVote.None,
    };

    /// <summary>The linked work items ("Bug #4211", its title and state), or why they couldn't be read.</summary>
    internal static (List<PrLinked> Linked, string? Error) WorkItems(ToolResult r, InboxItem item)
    {
        if (!r.Ok) return ([], PullRequestDetailsText.Couldnt(PullRequestDetailsText.WorkItems, AzureDevOpsInbox.Failure(r)));
        if (AzureDevOpsInbox.WorkItems(r.Stdout) is not { } work) return ([], PullRequestDetailsText.Couldnt(PullRequestDetailsText.WorkItems, Unreadable));
        var project = new InboxAzureProject(item.Organization ?? "", item.Project ?? "", []);
        return ([.. work.Select(w => AzureDevOpsInbox.WorkItem(w, project)).Where(w => w.Number > 0).Select(w => new PrLinked(
            (w.WorkItemType is { Length: > 0 } type ? type + " " : "") + "#" + w.Number.ToString(CultureInfo.InvariantCulture),
            w.Title.Length > 0 ? w.Title : null, w.State))], null);
    }

    /// <summary>
    /// The threads people started (a text comment, not deleted): open (active, pending) and resolved (fixed, won't fix,
    /// closed, by design); or why they couldn't be read.
    /// </summary>
    internal static (PrThreads? Threads, string? Error) Threads(ToolResult r)
    {
        if (!r.Ok) return (null, PullRequestDetailsText.Couldnt(PullRequestDetailsText.Threads, AzureDevOpsInbox.Failure(r)));
        if (Parse(r.Stdout, AdoDetailsJsonContext.Default.AdoThreadList)?.Value is not { } threads)
            return (null, PullRequestDetailsText.Couldnt(PullRequestDetailsText.Threads, Unreadable));
        var people = threads.Where(t => t.IsDeleted != true && t.Comments?.Exists(c => string.Equals(c.CommentType, "text", StringComparison.OrdinalIgnoreCase)) == true)
            .Select(t => t.Status?.ToLowerInvariant()).ToList();
        return (new PrThreads(people.Count(s => OpenThreads.Contains(s)), people.Count(s => ResolvedThreads.Contains(s))), null);
    }

    private static T? Parse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(json, type); }
        catch (JsonException) { return null; }
    }
}
