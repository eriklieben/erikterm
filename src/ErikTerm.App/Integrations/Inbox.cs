using System.Text;
using ErikTerm.Ui;

namespace ErikTerm.App.Integrations;

/// <summary>
/// One provider of Issues &amp; PRs (GitHub, Azure DevOps) and its cache: the last good report is kept for
/// <see cref="FreshMs"/>, shared by every window and <c>erikterm cli inbox</c>. <see cref="Load"/> is thread-safe and
/// fetches one at a time, so a second caller gets the first one's answer.
/// </summary>
internal abstract class InboxSource(Func<long>? clock)
{
    /// <summary>A report this young is shown without asking again.</summary>
    public const int FreshMs = 60_000;

    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private readonly Lock _cacheLock = new();
    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private InboxReport? _cached;
    private string _cachedKey = "";

    /// <summary>One of <see cref="InboxProvider"/>.</summary>
    public abstract string Provider { get; }

    /// <summary>Whether <paramref name="scope"/> has anything for this provider to look in.</summary>
    public abstract bool HasScope(InboxScope scope);

    protected abstract string ScopeKey(InboxScope scope);

    /// <summary>The report for <paramref name="scope"/> from the tool, off the main thread.</summary>
    protected abstract InboxReport Fetch(InboxScope scope);

    /// <summary>The last good report for this scope, however old; null when there is none.</summary>
    public InboxReport? Cached(InboxScope scope)
    {
        lock (_cacheLock) return _cached is { } c && _cachedKey == ScopeKey(scope) ? c : null;
    }

    public bool IsFresh(InboxReport report) => _clock() - report.FetchedAt < FreshMs;

    /// <summary>The last good report, whatever its scope; null before the first.</summary>
    public InboxReport? Kept
    {
        get { lock (_cacheLock) return _cached; }
    }

    /// <summary>
    /// Your vote, cast from a pull request's review, on the kept report's items for that pull request (it can be in two
    /// sections), so the list shows it before the next fetch; the kept report, or null when it has none.
    /// </summary>
    public InboxReport? RecordVote(Func<InboxItem, bool> isIt, string vote)
    {
        lock (_cacheLock)
        {
            if (_cached is not { } report) return null;
            foreach (var item in report.Items.Where(isIt)) item.MyVote = vote;
            return report;
        }
    }

    /// <summary>
    /// Off the main thread: the report for <paramref name="scope"/>, from the cache while it is fresh (unless
    /// <paramref name="force"/>), else from the tool. A failed fetch is returned but not kept, so the next try asks again.
    /// </summary>
    public InboxReport Load(InboxScope scope, bool force)
    {
        _fetchGate.Wait();
        try
        {
            if (!force && Cached(scope) is { } cached && IsFresh(cached)) return cached;
            var report = Fetch(scope);
            report.Provider = Provider;
            report.FetchedAt = _clock();
            if (report.Error is null)
                lock (_cacheLock) { _cached = report; _cachedKey = ScopeKey(scope); }
            return report;
        }
        finally { _fetchGate.Release(); }
    }
}

/// <summary>
/// Issues &amp; PRs' providers, shared by the windows and <c>erikterm cli inbox</c>: GitHub through gh and Azure DevOps
/// through az, each with its own cache, fetched side by side.
/// </summary>
internal sealed class InboxProviders(GitHubInbox? gitHub = null, AzureDevOpsInbox? azureDevOps = null)
{
    public GitHubInbox GitHub { get; } = gitHub ?? new GitHubInbox();
    public AzureDevOpsInbox AzureDevOps { get; } = azureDevOps ?? new AzureDevOpsInbox();

    /// <summary>In the order of <see cref="InboxProvider.All"/>.</summary>
    public IReadOnlyList<InboxSource> All => [GitHub, AzureDevOps];

    /// <summary>The provider of <paramref name="provider"/> (<see cref="InboxProvider"/>).</summary>
    public InboxSource Of(string provider) => provider == InboxProvider.AzureDevOps ? AzureDevOps : GitHub;

    /// <summary>Off the main thread: every provider with something to look in, in parallel, merged into one report.</summary>
    public InboxReport LoadAll(InboxScope scope, bool force)
    {
        var tasks = All.Where(p => p.HasScope(scope)).Select(p => Task.Run(() => SafeLoad(p, scope, force))).ToArray();
        Task.WaitAll(tasks);
        return Merge(scope, tasks.Select(t => t.Result));
    }

    /// <summary>A provider's report; a fetch that threw is its quiet line, so the other provider's items still come.</summary>
    internal static InboxReport SafeLoad(InboxSource source, InboxScope scope, bool force)
    {
        try { return source.Load(scope, force); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or AggregateException)
        {
            return new InboxReport { Provider = source.Provider, Error = FailedText(source.Provider) };
        }
    }

    /// <summary>The quiet line of a fetch that went wrong without a reason: "gh failed", "az failed".</summary>
    public static string FailedText(string provider) => provider == InboxProvider.AzureDevOps ? "az failed" : "gh failed";

    /// <summary>
    /// One report of <paramref name="reports"/>: the scope's repositories and projects, every item (each section newest
    /// first), and each failure as an <see cref="InboxProblem"/>.
    /// </summary>
    public static InboxReport Merge(InboxScope scope, IEnumerable<InboxReport> reports)
    {
        var merged = new InboxReport { Repos = [.. scope.Repos], Projects = [.. scope.Projects.Select(p => p.Name)] };
        var problems = new List<InboxProblem>();
        foreach (var report in reports)
        {
            merged.Items.AddRange(report.Items);
            if (report.Error is { } error) problems.Add(new InboxProblem { Provider = report.Provider, Message = error });
        }
        merged.Items = Ordered(merged.Items);
        merged.Errors = problems.Count > 0 ? problems : null;
        return merged;
    }

    /// <summary>The items by section, each section newest first (stable: same-age items keep their order).</summary>
    public static List<InboxItem> Ordered(IEnumerable<InboxItem> items)
    {
        var list = items.ToList();
        return [.. InboxSection.All.SelectMany(section => list.Where(i => i.Section == section).OrderByDescending(i => InboxText.When(i.UpdatedAt)))];
    }

    /// <summary>Every provider that had something to look in failed: the CLI exits 1 with these reasons.</summary>
    public static bool AllFailed(InboxReport merged, InboxScope scope)
    {
        int looked = (scope.Repos.Count > 0 ? 1 : 0) + (scope.Projects.Count > 0 ? 1 : 0);
        return looked > 0 && merged.Errors is { } errors && errors.Count >= looked;
    }

    /// <summary><c>erikterm cli inbox</c>'s text: one table, a row per item, then a line per provider that failed.</summary>
    public static string FormatText(InboxReport report)
    {
        var sb = new StringBuilder();
        if (report.IsEmptyScope) sb.Append("no repositories open (add some with inbox_repos or [[inbox_azure_devops]])\n");
        else if (report.Items.Count == 0) sb.Append("nothing waiting in ").Append(ScopeText(report)).Append('\n');
        else Table(sb, report.Items);
        foreach (var problem in report.Errors ?? [])
            sb.Append(InboxProvider.Name(problem.Provider)).Append(": ").Append(problem.Message).Append('\n');
        return sb.ToString();
    }

    /// <summary>"2 repositories", "1 Azure DevOps project", or both joined with "and".</summary>
    public static string ScopeText(InboxReport report)
    {
        var parts = new List<string>(2);
        if (report.Repos.Count > 0) parts.Add(Counted.Of(report.Repos.Count, "repository", "repositories"));
        if (report.Projects.Count > 0) parts.Add(Counted.Of(report.Projects.Count, "Azure DevOps project", "Azure DevOps projects"));
        return string.Join(" and ", parts);
    }

    /// <summary>The table; a GROUP column when the items have their groups (<see cref="InboxGrouping.Assign"/>).</summary>
    private static void Table(StringBuilder sb, List<InboxItem> items)
    {
        bool grouped = items.Exists(i => i.Group is not null);
        var rows = new List<string[]> { grouped ? ["SECTION", "ITEM", "CI", "UPDATED", "GROUP", "TITLE"] : ["SECTION", "ITEM", "CI", "UPDATED", "TITLE"] };
        var now = DateTimeOffset.UtcNow;
        foreach (var item in items)
        {
            string section = item.Section switch
            {
                InboxSection.ReviewRequested => "review",
                InboxSection.MyPullRequest => "mine",
                _ => "assigned",
            };
            if (item.Team) section += " (team)";
            string title = item.IsDraft ? "[draft] " + item.Title : item.Title;
            string[] row = [section, InboxText.Reference(item, compact: true), item.Checks ?? "", InboxText.AgeText(item, now)];
            rows.Add(grouped ? [.. row, item.Group ?? "", title] : [.. row, title]);
        }
        Cli.CliTable.Append(sb, rows, rightAligned: 0);
    }
}
