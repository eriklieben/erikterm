using ErikTerm.App.Integrations.Ci;

namespace ErikTerm.App.Integrations;

/// <summary>
/// A reviewer's vote in the details pane. Azure DevOps: 10 <see cref="Approved"/>, 5 <see cref="ApprovedWithSuggestions"/>,
/// -5 <see cref="WaitingForAuthor"/>, -10 <see cref="Rejected"/>; GitHub: a latest review's state.
/// </summary>
internal enum PrVote : byte { None, Approved, ApprovedWithSuggestions, WaitingForAuthor, Rejected, ChangesRequested, Commented, Dismissed, Declined }

/// <summary>
/// A reviewer: a person or a team (<see cref="Team"/>; an Azure DevOps group too), whether the pull request needs their
/// vote (<see cref="Required"/>, Azure DevOps), whether it is you, and whether their review is still asked for.
/// </summary>
internal sealed record PrReviewer(string Name, PrVote Vote, bool Required = false, bool Team = false, bool You = false, bool Requested = false);

/// <summary>A linked work item (Azure DevOps) or an issue the pull request closes (GitHub).</summary>
internal sealed record PrLinked(string Reference, string? Title = null, string? State = null);

/// <summary>The review threads, open and resolved, and (GitHub) the conversation's comments.</summary>
internal sealed record PrThreads(int Open, int Resolved, int Comments = 0);

/// <summary>
/// One pull request's details, for the details pane of Issues &amp; PRs. A part that couldn't be fetched has its reason
/// (<see cref="Error"/> for the pull request itself, <see cref="ChecksError"/>, <see cref="LinkedError"/>,
/// <see cref="ThreadsError"/>), and the other parts still show.
/// </summary>
internal sealed record PullRequestDetails
{
    /// <summary>The commit the details are of: a cached copy is used while the list shows the same head.</summary>
    public string? HeadCommit { get; init; }
    public string Title { get; init; } = "";
    public string? Author { get; init; }
    public string? HeadBranch { get; init; }
    public string? BaseBranch { get; init; }
    /// <summary>ISO 8601.</summary>
    public string? CreatedAt { get; init; }
    /// <summary>ISO 8601; Azure DevOps doesn't say.</summary>
    public string? UpdatedAt { get; init; }
    public bool Draft { get; init; }
    public CiMergeable Mergeable { get; init; }
    public string? BlockedBy { get; init; }
    /// <summary>"auto-merge on (squash) by alice", "auto-complete set by Dana"; null when it is off.</summary>
    public string? AutoMerge { get; init; }
    public IReadOnlyList<PrReviewer> Reviewers { get; init; } = [];
    /// <summary>GitHub's checks, or Azure DevOps' policies (<see cref="Policies"/>).</summary>
    public IReadOnlyList<CiRow> Checks { get; init; } = [];
    public bool Policies { get; init; }
    public IReadOnlyList<PrLinked> Linked { get; init; } = [];
    public PrThreads? Threads { get; init; }
    /// <summary>The description as the host has it (Markdown); the pane cleans it (<see cref="Ui.PullRequestDetailsView.Sanitize"/>).</summary>
    public string Description { get; init; } = "";
    public string? Error { get; init; }
    public string? ChecksError { get; init; }
    public string? LinkedError { get; init; }
    public string? ThreadsError { get; init; }
}

/// <summary>
/// The details of the pull requests the pane opened, fetched on demand (never while moving through the list) through the
/// inbox's own gh and az runners, and cached per pull request by its head commit: a cached copy is used while the list
/// shows the same head, dropped on <c>r</c> (<see cref="Drop"/>) or when the list has a new head. A copy whose pull
/// request couldn't be fetched isn't kept.
/// </summary>
internal sealed class PullRequestDetailsLoader(InboxProviders providers)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, PullRequestDetails> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The same pull request in either section, and in a later list, has the same key.</summary>
    public static string KeyOf(InboxItem item) => $"{item.Provider} {item.Organization}/{item.Project}/{item.Repo}#{item.Number}";

    /// <summary>The cached details of <paramref name="item"/> while its head is the same (or the list doesn't say); else null.</summary>
    public PullRequestDetails? Cached(InboxItem item)
    {
        lock (_lock)
            return _cache.TryGetValue(KeyOf(item), out var details) && IsCurrent(details, item) ? details : null;
    }

    /// <summary>Whether <paramref name="details"/> are of the head the list shows for <paramref name="item"/> (true when it shows none).</summary>
    public static bool IsCurrent(PullRequestDetails details, InboxItem item) =>
        item.HeadCommit is null || string.Equals(details.HeadCommit, item.HeadCommit, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>r</c>: forgets the details of <paramref name="item"/>.</summary>
    public void Drop(InboxItem item)
    {
        lock (_lock) _cache.Remove(KeyOf(item));
    }

    /// <summary>Off the main thread: the details from the host (its calls side by side), kept when the pull request itself came.</summary>
    public PullRequestDetails Load(InboxItem item)
    {
        var details = item.IsAzureDevOps ? AzureDevOpsPullRequestDetails.Load(providers.AzureDevOps, item) : GitHubPullRequestDetails.Load(providers.GitHub, item);
        if (details.Error is null)
            lock (_lock) _cache[KeyOf(item)] = details;
        return details;
    }
}

/// <summary>What the details pane says about a part that couldn't be fetched.</summary>
internal static class PullRequestDetailsText
{
    public const string PullRequest = "the pull request", Checks = "checks", Policies = "policies", WorkItems = "linked work items",
        Threads = "comment threads";

    /// <summary>"couldn't load checks: gh isn't signed in".</summary>
    public static string Couldnt(string what, string reason) => $"couldn't load {what}: {reason}";

    /// <summary>What the list knew, with why the pull request itself couldn't be fetched.</summary>
    internal static PullRequestDetails Failed(InboxItem item, string reason) => new()
    {
        Title = item.Title, Author = item.Author, HeadBranch = item.HeadBranch, BaseBranch = item.BaseBranch, Draft = item.IsDraft,
        UpdatedAt = item.IsAzureDevOps ? null : item.UpdatedAt, CreatedAt = item.IsAzureDevOps ? item.UpdatedAt : null,
        Error = Couldnt(PullRequest, reason),
    };
}
