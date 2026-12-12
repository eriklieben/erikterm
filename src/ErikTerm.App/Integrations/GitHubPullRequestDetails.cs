using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.Ui;

namespace ErikTerm.App.Integrations;

// The JSON of `gh pr view N -R owner/name --json …` (the fields the details pane reads; every key optional) and of the
// one `gh api graphql` call for the review threads, the conversation's comments and who you are.

internal sealed class GhPrDetails
{
    public string? Title { get; set; }
    public string? Body { get; set; }
    public GhLogin? Author { get; set; }
    public string? BaseRefName { get; set; }
    public string? HeadRefName { get; set; }
    public string? HeadRefOid { get; set; }
    public bool IsDraft { get; set; }
    public string? Mergeable { get; set; }
    public string? MergeStateStatus { get; set; }
    public GhAutoMerge? AutoMergeRequest { get; set; }
    public List<GhLatestReview>? LatestReviews { get; set; }
    public List<GhRequestedReviewer>? ReviewRequests { get; set; }
    public List<GhCheck>? StatusCheckRollup { get; set; }
    public List<GhClosingIssue>? ClosingIssuesReferences { get; set; }
    public string? ReviewDecision { get; set; }
    public string? CreatedAt { get; set; }
    public string? UpdatedAt { get; set; }
}

/// <summary><c>autoMergeRequest</c>: how it merges (MERGE, SQUASH, REBASE) and who turned it on; null while it is off.</summary>
internal sealed class GhAutoMerge
{
    public string? MergeMethod { get; set; }
    public GhLogin? EnabledBy { get; set; }
}

/// <summary>One of <c>latestReviews</c>: each reviewer's latest review.</summary>
internal sealed class GhLatestReview
{
    public GhLogin? Author { get; set; }
    public string? State { get; set; }
}

/// <summary>One of <c>reviewRequests</c>: a user (<c>login</c>) or a team (<c>name</c>, <c>slug</c>).</summary>
internal sealed class GhRequestedReviewer
{
    [JsonPropertyName("__typename")] public string? TypeName { get; set; }
    public string? Login { get; set; }
    public string? Name { get; set; }
    public string? Slug { get; set; }
}

/// <summary>One of <c>closingIssuesReferences</c>: an issue the pull request closes when it merges.</summary>
internal sealed class GhClosingIssue
{
    public int Number { get; set; }
    public string? Title { get; set; }
    public GhIssueRepository? Repository { get; set; }
}

internal sealed class GhIssueRepository
{
    public string? Name { get; set; }
    public GhLogin? Owner { get; set; }
}

internal sealed class GhConversationPage
{
    public GhConversationData? Data { get; set; }
}

internal sealed class GhConversationData
{
    public GhLogin? Viewer { get; set; }
    public GhConversationRepository? Repository { get; set; }
}

internal sealed class GhConversationRepository
{
    public GhConversationPr? PullRequest { get; set; }
}

internal sealed class GhConversationPr
{
    public GhCount? Comments { get; set; }
    public GhResolvedThreads? ReviewThreads { get; set; }
}

internal sealed class GhCount
{
    public int TotalCount { get; set; }
}

internal sealed class GhResolvedThreads
{
    public int TotalCount { get; set; }
    public List<GhResolved>? Nodes { get; set; }
}

internal sealed class GhResolved
{
    public bool IsResolved { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GhPrDetails))]
[JsonSerializable(typeof(GhConversationPage))]
internal sealed partial class GhDetailsJsonContext : JsonSerializerContext;

/// <summary>
/// A GitHub pull request's details for Issues &amp; PRs' details pane: two gh calls side by side, <c>gh pr view N -R
/// owner/name --json …</c> (title, description, author, branches, draft, mergeability, auto-merge, the latest reviews,
/// the requested reviewers, the checks and the issues it closes) and one <c>gh api graphql</c> (the review threads,
/// resolved or not, the conversation's comment count, and your login, to mark "you"). Only gh runs; its token is never read.
/// </summary>
internal static class GitHubPullRequestDetails
{
    /// <summary>The fields <c>gh pr view</c> is asked for (all in <c>gh pr view --help</c>'s JSON FIELDS).</summary>
    public const string Fields = "title,body,author,baseRefName,headRefName,headRefOid,isDraft,mergeable,mergeStateStatus,autoMergeRequest," +
        "latestReviews,reviewRequests,statusCheckRollup,closingIssuesReferences,reviewDecision,createdAt,updatedAt";

    /// <summary>The review threads (the first 100), the conversation's comment count, and who you are.</summary>
    public const string ConversationQuery =
        "query($owner:String!,$name:String!,$number:Int!){viewer{login} repository(owner:$owner,name:$name){pullRequest(number:$number){" +
        "comments{totalCount} reviewThreads(first:100){totalCount nodes{isResolved}}}}}";

    public static string[] ViewArgv(InboxItem item) =>
        ["gh", "pr", "view", item.Number.ToString(CultureInfo.InvariantCulture), "-R", item.Repo, "--json", Fields];

    public static string[] ConversationArgv(InboxItem item)
    {
        int slash = item.Repo.IndexOf('/');
        return ["gh", "api", "graphql", "-f", "query=" + ConversationQuery, "-f", "owner=" + item.Repo[..slash], "-f", "name=" + item.Repo[(slash + 1)..],
            "-F", "number=" + item.Number.ToString(CultureInfo.InvariantCulture)];
    }

    /// <summary>Off the main thread: both calls side by side, then <see cref="From"/>.</summary>
    public static PullRequestDetails Load(GitHubInbox gh, InboxItem item)
    {
        if (!InboxScope.IsSlug(item.Repo) || item.Number <= 0) return PullRequestDetailsText.Failed(item, "it isn't a GitHub pull request");
        if (!gh.HasGh) return PullRequestDetailsText.Failed(item, IssueLink.Reason(LookupFailure.GhMissing, 0));
        ToolResult view = default, conversation = default;
        Parallel.Invoke(() => view = gh.Run(ViewArgv(item)), () => conversation = gh.Run(ConversationArgv(item)));
        return From(item, view, conversation);
    }

    /// <summary>The details from both answers; a failed one is a line in the pane, the other's parts still show.</summary>
    public static PullRequestDetails From(InboxItem item, ToolResult view, ToolResult conversation)
    {
        var (viewer, threads, threadsError) = Conversation(conversation);
        PullRequestDetails details;
        if (!view.Ok) details = PullRequestDetailsText.Failed(item, GitHubInbox.Failure(view));
        else if (Parse(view.Stdout, GhDetailsJsonContext.Default.GhPrDetails) is not { } pr) details = PullRequestDetailsText.Failed(item, IssueLink.Reason(LookupFailure.Unreadable, 0));
        else details = Of(pr, item, viewer);
        return details with { Threads = threads, ThreadsError = threadsError };
    }

    internal static PullRequestDetails Of(GhPrDetails pr, InboxItem item, string? viewer) => new()
    {
        HeadCommit = CiText.IsCommit(pr.HeadRefOid) ? pr.HeadRefOid : null,
        Title = GitHubInbox.Flatten(pr.Title ?? item.Title),
        Author = pr.Author?.Login,
        HeadBranch = pr.HeadRefName,
        BaseBranch = pr.BaseRefName,
        CreatedAt = pr.CreatedAt,
        UpdatedAt = pr.UpdatedAt,
        Draft = pr.IsDraft,
        Mergeable = GitHubCi.Mergeable(pr.Mergeable, pr.MergeStateStatus, pr.IsDraft),
        BlockedBy = GitHubCi.BlockedBy(pr.MergeStateStatus, pr.ReviewDecision, pr.IsDraft),
        AutoMerge = AutoMerge(pr.AutoMergeRequest),
        Reviewers = Reviewers(pr.LatestReviews, pr.ReviewRequests, viewer),
        Checks = [.. (pr.StatusCheckRollup ?? []).Select(GitHubCi.Check)],
        Linked = Closing(pr.ClosingIssuesReferences, item.Repo),
        Description = pr.Body ?? "",
    };

    /// <summary>"auto-merge on (squash) by alice"; null while it is off.</summary>
    internal static string? AutoMerge(GhAutoMerge? auto)
    {
        if (auto is null) return null;
        string how = auto.MergeMethod is { Length: > 0 } method ? $" ({method.ToLowerInvariant()})" : "";
        string by = auto.EnabledBy?.Login is { Length: > 0 } login ? " by " + login : "";
        return "auto-merge on" + how + by;
    }

    /// <summary>
    /// Each reviewer once: those who reviewed, with their latest review (still marked requested when asked again), then
    /// the users and teams asked who haven't reviewed. <paramref name="viewer"/>: your login, marked "you".
    /// </summary>
    internal static List<PrReviewer> Reviewers(List<GhLatestReview>? latest, List<GhRequestedReviewer>? requested, string? viewer)
    {
        var asked = requested ?? [];
        var users = asked.Where(r => !IsTeam(r) && r.Login is { Length: > 0 }).Select(r => r.Login!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<PrReviewer>();
        var reviewed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var review in (latest ?? []).Where(r => r.Author?.Login is { Length: > 0 }))
        {
            string login = review.Author!.Login!;
            if (reviewed.Add(login)) list.Add(new PrReviewer(login, Vote(review.State), You: Same(login, viewer), Requested: users.Contains(login)));
        }
        foreach (var request in asked.Where(r => IsTeam(r) || (r.Login is { Length: > 0 } login && !reviewed.Contains(login))))
            list.Add(IsTeam(request)
                ? new PrReviewer(request.Name ?? request.Slug ?? "team", PrVote.None, Team: true, Requested: true)
                : new PrReviewer(request.Login!, PrVote.None, You: Same(request.Login, viewer), Requested: true));
        return list;
    }

    private static bool IsTeam(GhRequestedReviewer r) => string.Equals(r.TypeName, "Team", StringComparison.Ordinal) || (r.Login is null && (r.Slug ?? r.Name) is not null);

    private static bool Same(string? login, string? viewer) => viewer is { Length: > 0 } && string.Equals(login, viewer, StringComparison.OrdinalIgnoreCase);

    /// <summary>A latest review's state as a vote.</summary>
    internal static PrVote Vote(string? state) => state?.ToUpperInvariant() switch
    {
        "APPROVED" => PrVote.Approved,
        "CHANGES_REQUESTED" => PrVote.ChangesRequested,
        "COMMENTED" => PrVote.Commented,
        "DISMISSED" => PrVote.Dismissed,
        _ => PrVote.None,
    };

    /// <summary>The issues it closes: "#12" in its own repository, "owner/name#3" in another.</summary>
    internal static List<PrLinked> Closing(List<GhClosingIssue>? issues, string repo) => [.. (issues ?? []).Where(i => i.Number > 0).Select(i =>
    {
        string? where = i.Repository is { Name: { Length: > 0 } name, Owner.Login: { Length: > 0 } owner } ? owner + "/" + name : null;
        string reference = where is null || string.Equals(where, repo, StringComparison.OrdinalIgnoreCase) ? $"#{i.Number}" : $"{where}#{i.Number}";
        return new PrLinked(reference, i.Title is { Length: > 0 } title ? GitHubInbox.Flatten(title) : null);
    })];

    /// <summary>Your login, the threads and comments, or why they couldn't be read.</summary>
    internal static (string? Viewer, PrThreads? Threads, string? Error) Conversation(ToolResult r)
    {
        if (!r.Ok) return (null, null, PullRequestDetailsText.Couldnt(PullRequestDetailsText.Threads, GitHubInbox.Failure(r)));
        if (Parse(r.Stdout, GhDetailsJsonContext.Default.GhConversationPage)?.Data is not { } data || data.Repository?.PullRequest is not { } pr)
            return (null, null, PullRequestDetailsText.Couldnt(PullRequestDetailsText.Threads, IssueLink.Reason(LookupFailure.Unreadable, 0)));
        var nodes = pr.ReviewThreads?.Nodes ?? [];
        int resolved = nodes.Count(n => n.IsResolved);
        return (data.Viewer?.Login, new PrThreads(nodes.Count - resolved, resolved, pr.Comments?.TotalCount ?? 0), null);
    }

    private static T? Parse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(json, type); }
        catch (JsonException) { return null; }
    }
}
