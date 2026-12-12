using System.Text.RegularExpressions;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Integrations;

/// <summary>A vote or review on a pull request, as <c>erikterm cli inbox --format json</c> names it (review_decision, my_vote).</summary>
internal static class InboxVote
{
    public const string Approved = "APPROVED", ChangesRequested = "CHANGES_REQUESTED", Rejected = "REJECTED", WaitingForAuthor = "WAITING_FOR_AUTHOR";
}

/// <summary>Issues &amp; PRs' groups, as <c>erikterm cli inbox --format json</c> names them; an item is in exactly one.</summary>
internal static class InboxGroup
{
    public const string ThisRepository = "this_repository", NeedsMyVote = "needs_my_vote", BotUpdates = "bot_updates",
        ApprovedByMe = "approved_by_me", WaitingForAuthor = "waiting_for_author", Drafts = "drafts", MyPullRequests = "my_pull_requests",
        WorkItems = "work_items";

    /// <summary>In the order the overlay and the CLI show them.</summary>
    public static readonly string[] All = [ThisRepository, NeedsMyVote, BotUpdates, ApprovedByMe, WaitingForAuthor, Drafts, MyPullRequests, WorkItems];

    /// <summary>The heading; <paramref name="workItems"/>: the last group holds Azure DevOps work items, not only issues.</summary>
    public static string Title(string group, bool workItems = false) => group switch
    {
        ThisRepository => "This repository",
        NeedsMyVote => "Needs my vote",
        BotUpdates => "Bot updates",
        ApprovedByMe => "Approved by me, not merged",
        WaitingForAuthor => "Waiting for author",
        Drafts => "Drafts",
        MyPullRequests => "My pull requests",
        _ => workItems ? "Work items & issues" : "Issues",
    };
}

/// <summary>
/// The repository of the pane Issues &amp; PRs was opened from (or <c>erikterm cli inbox</c> runs in): its pull requests
/// go first, under "This repository". GitHub: <see cref="Repo"/> is "owner/name"; Azure DevOps: the organization,
/// project and repository. Compared ignoring case.
/// </summary>
internal sealed record InboxHere(string Provider, string Repo, string? Organization = null, string? Project = null)
{
    public static InboxHere GitHub(string slug) => new(InboxProvider.GitHub, slug);

    public static InboxHere AzureDevOps(string organization, string project, string repo) => new(InboxProvider.AzureDevOps, repo, organization, project);

    /// <summary>Whether <paramref name="item"/> is a pull request of this repository.</summary>
    public bool Holds(InboxItem item) =>
        item.IsPullRequest && item.Provider == Provider && Same(item.Repo, Repo)
        && (Provider == InboxProvider.GitHub || (Same(item.Organization, Organization) && Same(item.Project, Project)));

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One group's items; in "Bot updates" an entry of more than one item is a fold of near-identical pull requests.</summary>
internal sealed record InboxGroupList(string Group, List<List<InboxItem>> Entries)
{
    public int Count => Entries.Sum(e => e.Count);
}

/// <summary>The header's counts: all review requests, those that still need your vote, and the bots' pull requests.</summary>
internal readonly record struct InboxSummary(int ToReview, int NeedYou, int Bots)
{
    /// <summary>Of items <see cref="InboxGrouping.Assign"/> made.</summary>
    public static InboxSummary Of(IReadOnlyCollection<InboxItem> items) => new(
        items.Count(i => i.Section == InboxSection.ReviewRequested),
        items.Count(NeedsYou),
        items.Count(i => i.Bot));

    /// <summary>A review request without your vote that is neither a draft nor a bot's: it waits for you.</summary>
    private static bool NeedsYou(InboxItem i) => i.Section == InboxSection.ReviewRequested && i.MyVote is null && !i.IsDraft && !i.Bot;

    /// <summary>"60 to review · 18 need you · 31 bots", the parts that aren't 0.</summary>
    public string Text()
    {
        var parts = new List<string>(3);
        if (ToReview > 0) parts.Add($"{ToReview} to review");
        if (NeedYou > 0) parts.Add(NeedYou == 1 ? "1 needs you" : $"{NeedYou} need you");
        if (Bots > 0) parts.Add(Counted.Of(Bots, "bot", "bots"));
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Puts each item in one group (<see cref="InboxGroup"/>): a pull request of the repository you are in goes under
/// "This repository"; else one whose source branch matches <c>inbox_bot_branches</c> under "Bot updates"; else by your
/// vote: "Approved by me, not merged", "Waiting for author" (you voted wait-for-author or rejected, or requested changes),
/// "Drafts", "Needs my vote" (a team's review request too); your own under "My pull requests", issues and work items last.
/// </summary>
internal sealed partial class InboxGrouping(InboxHere? here, IReadOnlyList<string> botBranches)
{
    /// <summary>No repository of its own, the default bot branches.</summary>
    public static readonly InboxGrouping Default = new(null, new Settings().InboxBotBranches);

    public InboxHere? Here => here;

    /// <summary>A pull request whose source branch matches a bot pattern.</summary>
    public bool IsBot(InboxItem item) => item.IsPullRequest && BranchGlob.MatchesAny(botBranches, item.HeadBranch);

    public string GroupOf(InboxItem item)
    {
        if (!item.IsPullRequest) return InboxGroup.WorkItems;
        if (here?.Holds(item) == true) return InboxGroup.ThisRepository;
        return IsBot(item) ? InboxGroup.BotUpdates : VoteGroup(item);
    }

    /// <summary>A pull request that is neither of this repository nor a bot's, by your vote (a review request) or as yours.</summary>
    internal static string VoteGroup(InboxItem item)
    {
        if (item.Section == InboxSection.MyPullRequest) return item.IsDraft ? InboxGroup.Drafts : InboxGroup.MyPullRequests;
        return item.MyVote switch
        {
            InboxVote.Approved => InboxGroup.ApprovedByMe,
            null => item.IsDraft ? InboxGroup.Drafts : InboxGroup.NeedsMyVote,
            _ => InboxGroup.WaitingForAuthor,
        };
    }

    /// <summary>
    /// Copies of <paramref name="items"/> with <see cref="InboxItem.Group"/> and <see cref="InboxItem.Bot"/> set (the
    /// reports' own items are shared), by group in <see cref="InboxGroup.All"/>'s order, each newest first.
    /// </summary>
    public List<InboxItem> Assign(IEnumerable<InboxItem> items)
    {
        var copies = items.Select(item =>
        {
            var copy = item.Copy();
            copy.Bot = IsBot(item);
            copy.Group = GroupOf(item);
            return copy;
        }).ToList();
        return [.. InboxGroup.All.SelectMany(g => copies.Where(c => c.Group == g).OrderByDescending(c => InboxText.When(c.UpdatedAt)))];
    }

    /// <summary>Assigned items (<see cref="Assign"/>, in its order) by group; the bots' near-identical ones folded together.</summary>
    public static List<InboxGroupList> Groups(IEnumerable<InboxItem> assigned)
    {
        var lists = new List<InboxGroupList>();
        foreach (var run in assigned.GroupBy(i => i.Group ?? ""))
        {
            var entries = run.Key == InboxGroup.BotUpdates ? Folds(run) : [.. run.Select(i => new List<InboxItem> { i })];
            lists.Add(new InboxGroupList(run.Key, entries));
        }
        return lists;
    }

    /// <summary>
    /// The items with the same <see cref="FoldKey"/> together, in the order their first (newest) one came; a fold's
    /// items keep their order too.
    /// </summary>
    public static List<List<InboxItem>> Folds(IEnumerable<InboxItem> items)
    {
        var byKey = new Dictionary<string, List<InboxItem>>(StringComparer.OrdinalIgnoreCase);
        var folds = new List<List<InboxItem>>();
        foreach (var item in items)
        {
            string key = FoldKey(item);
            if (!byKey.TryGetValue(key, out var fold))
            {
                byKey[key] = fold = [];
                folds.Add(fold);
            }
            fold.Add(item);
        }
        return folds;
    }

    /// <summary>
    /// What near-identical pull requests share: the author and the title without its version numbers ("Update react to
    /// v19.1.0" and "Update react to ^19.2.0" are the same update). Compared ignoring case.
    /// </summary>
    public static string FoldKey(InboxItem item) => (item.Author ?? "") + "\n" + Unversioned(item.Title);

    /// <summary>The title without version numbers (1.2.3, v3, ^7.2.0, 2.x, 1.0.0-beta.1), its spaces made single.</summary>
    internal static string Unversioned(string title) =>
        string.Join(' ', VersionRegex().Replace(title, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    // A number that stands alone (not inside a word like "utf8" or "s3"), with an optional v, ^, ~ or comparison before it,
    // more dotted parts (digits, x or *) and a pre-release or build suffix after it.
    [GeneratedRegex(@"(?<![\w.])[v^~=<>]*\d+(?:\.(?:\d+|x|\*))*(?:[-+][0-9A-Za-z][0-9A-Za-z.]*)?(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}
