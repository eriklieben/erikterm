using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ErikTerm.Ui.Compare;

namespace ErikTerm.App.Integrations;

/// <summary><c>gh pr view BRANCH --json number,state,reviews</c>.</summary>
internal sealed class GhPrReviews
{
    public int Number { get; set; }
    public string? State { get; set; }
    public List<GhPrReview>? Reviews { get; set; }
}

internal sealed class GhPrReview
{
    public GhLogin? Author { get; set; }
    public string? State { get; set; }
}

internal sealed class GhLogin
{
    public string? Login { get; set; }
}

/// <summary>One comment of <c>gh api repos/{owner}/{repo}/pulls/N/comments</c>.</summary>
internal sealed class GhReviewComment
{
    public long Id { get; set; }
    [JsonPropertyName("in_reply_to_id")] public long? InReplyToId { get; set; }
    public string? Path { get; set; }
    public int? Line { get; set; }
    [JsonPropertyName("original_line")] public int? OriginalLine { get; set; }
    [JsonPropertyName("start_line")] public int? StartLine { get; set; }
    [JsonPropertyName("original_start_line")] public int? OriginalStartLine { get; set; }
    public string? Side { get; set; }
    [JsonPropertyName("diff_hunk")] public string? DiffHunk { get; set; }
    public GhLogin? User { get; set; }
    public string? Body { get; set; }
    [JsonPropertyName("subject_type")] public string? SubjectType { get; set; }
}

/// <summary>A page of the GraphQL <c>reviewThreads { isResolved }</c> query.</summary>
internal sealed class GhThreadsPage
{
    public GhThreadsData? Data { get; set; }
}

internal sealed class GhThreadsData
{
    public GhThreadsRepository? Repository { get; set; }
}

internal sealed class GhThreadsRepository
{
    public GhThreadsPullRequest? PullRequest { get; set; }
}

internal sealed class GhThreadsPullRequest
{
    public GhNodes<GhThreadNode>? ReviewThreads { get; set; }
}

internal sealed class GhNodes<T>
{
    public List<T>? Nodes { get; set; }
}

internal sealed class GhThreadNode
{
    public bool IsResolved { get; set; }
    public GhNodes<GhThreadComment>? Comments { get; set; }
}

internal sealed class GhThreadComment
{
    public long? DatabaseId { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GhPrReviews))]
[JsonSerializable(typeof(List<GhReviewComment>))]
[JsonSerializable(typeof(GhThreadsPage))]
internal sealed partial class GhReviewJsonContext : JsonSerializerContext;

/// <summary>
/// The review threads of a branch's open pull request, for the review's comments. Only gh runs (its token is never
/// read), in the worktree so gh picks the repository from its remotes, each call with a timeout. It fails quietly: no gh,
/// no PR or a closed one gives nothing, and a failure only says why.
/// </summary>
internal static class GitHubReviewComments
{
    private const int GhTimeoutMs = 20_000, MaxOutputChars = 16 << 20, MaxBodyChars = CommentEditor.MaxChars;

    /// <summary>The thread ids and whether each is resolved; <c>--paginate</c> follows <c>$endCursor</c>.</summary>
    internal const string ThreadsQuery = """
        query($owner: String!, $name: String!, $number: Int!, $endCursor: String) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              reviewThreads(first: 100, after: $endCursor) {
                pageInfo { hasNextPage endCursor }
                nodes { isResolved comments(first: 1) { nodes { databaseId } } }
              }
            }
          }
        }
        """;

    public static GitHubReviewLoad Load(string root, string branch) =>
        ToolRunner.Has("gh") ? Load(argv => ToolRunner.Run(argv, root, GhTimeoutMs, MaxOutputChars), branch) : GitHubReviewLoad.None;

    /// <summary>The load with <paramref name="gh"/> running each gh argv (tests feed recorded answers).</summary>
    internal static GitHubReviewLoad Load(Func<string[], ToolResult> gh, string branch)
    {
        if (!IsBranchName(branch)) return GitHubReviewLoad.None;
        var view = gh(["gh", "pr", "view", branch, "--json", "number,state,reviews"]);
        if (!view.Ok) return GitHubParser.IsNoPr(view.Stderr) ? GitHubReviewLoad.None : GitHubReviewLoad.Failed(Reason(view));
        if (Parse(view.Stdout, GhReviewJsonContext.Default.GhPrReviews) is not { Number: > 0 } pr) return GitHubReviewLoad.Failed("gh's answer couldn't be read");
        if (!string.Equals(pr.State, "OPEN", StringComparison.OrdinalIgnoreCase)) return GitHubReviewLoad.None;

        string number = pr.Number.ToString(CultureInfo.InvariantCulture);
        var listed = gh(["gh", "api", "--paginate", $"repos/{{owner}}/{{repo}}/pulls/{number}/comments?per_page=100"]);
        if (!listed.Ok) return GitHubReviewLoad.Failed(Reason(listed));
        if (Pages(listed.Stdout, GhReviewJsonContext.Default.ListGhReviewComment) is not { } pages) return GitHubReviewLoad.Failed("gh's answer couldn't be read");

        var threads = gh(["gh", "api", "graphql", "--paginate", "-F", "owner={owner}", "-F", "name={repo}", "-F", $"number={number}", "-f", $"query={ThreadsQuery}"]);
        var resolved = threads.Ok ? ResolvedThreads(threads.Stdout) : null;
        return new GitHubReviewLoad(pr.Number, Threads([.. pages.SelectMany(p => p)], resolved), resolved is not null, null, Verdicts(pr.Reviews));
    }

    /// <summary>A branch gh can take as an argument: a name git could have made, never an option.</summary>
    internal static bool IsBranchName(string branch) =>
        branch.Length is > 0 and < 256 && !branch.StartsWith('-') && !branch.AsSpan().ContainsAny(" \t\n\r\0~^:?*[\\");

    private static string Reason(ToolResult result)
    {
        if (result.TimedOut) return "gh timed out";
        if (result.StartError is { } start) return $"gh couldn't start: {start}";
        if (result.Stderr.Contains("gh auth login", StringComparison.Ordinal)) return "gh isn't logged in (gh auth login)";
        if (GitHubParser.IsRateLimited(result.Stderr)) return "GitHub's rate limit was hit; try again later";
        string first = result.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        first = ReviewCommentRules.CleanBody(first);
        if (first.Length == 0) return $"gh failed (exit {result.ExitCode})";
        return first.Length <= 120 ? first : first[..119] + "…";
    }

    private static T? Parse<T>(string json, JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(json, type); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Every page <c>gh api --paginate</c> printed: one JSON value after another, not one array (<c>--slurp</c> needs a
    /// newer gh). Null when any of it isn't JSON of that shape.
    /// </summary>
    internal static List<T>? Pages<T>(string text, JsonTypeInfo<T> type) where T : class
    {
        var pages = new List<T>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { AllowMultipleValues = true });
        try
        {
            while (reader.Read())
                if (JsonSerializer.Deserialize(ref reader, type) is { } page) pages.Add(page);
        }
        catch (JsonException) { return null; }
        return pages;
    }

    /// <summary>Each thread's first comment id and whether the thread is resolved; null when the answer can't be read.</summary>
    internal static Dictionary<long, bool>? ResolvedThreads(string text)
    {
        if (Pages(text, GhReviewJsonContext.Default.GhThreadsPage) is not { Count: > 0 } pages) return null;
        var resolved = new Dictionary<long, bool>();
        foreach (var page in pages)
        {
            if (page.Data?.Repository?.PullRequest?.ReviewThreads?.Nodes is not { } nodes) return null;
            foreach (var node in nodes)
                if (node.Comments?.Nodes is [{ DatabaseId: { } id }, ..]) resolved[id] = node.IsResolved;
        }
        return resolved;
    }

    /// <summary>
    /// The comments as threads: a reply joins the comment it answers (GitHub points every reply at the first one), in the
    /// order they were written. A comment on a line GitHub no longer has (<c>line</c> null) is outdated.
    /// </summary>
    internal static List<GitHubReviewThread> Threads(IReadOnlyList<GhReviewComment> comments, IReadOnlyDictionary<long, bool>? resolved)
    {
        var ids = comments.Select(c => c.Id).ToHashSet();
        var replies = comments.Where(c => c.InReplyToId is { } to && ids.Contains(to)).ToLookup(c => c.InReplyToId!.Value);
        var threads = new List<GitHubReviewThread>();
        foreach (var root in comments.Where(c => c.InReplyToId is not { } to || !ids.Contains(to)).OrderBy(c => c.Id))
        {
            if (root.Path is not { Length: > 0 } path) continue;
            var answers = replies[root.Id].OrderBy(c => c.Id).ToList();
            var side = string.Equals(root.Side, "LEFT", StringComparison.OrdinalIgnoreCase) ? ReviewCommentSide.Old : ReviewCommentSide.New;
            var (start, end) = Lines(root);
            string[] quoted = end > 0 ? QuoteFromHunk(root.DiffHunk, side, end - start + 1) : [];
            bool outdated = root.Line is null && !string.Equals(root.SubjectType, "file", StringComparison.OrdinalIgnoreCase);
            long last = answers.Count > 0 ? answers[^1].Id : root.Id;
            threads.Add(new GitHubReviewThread(root.Id, last, Login(root), path, side, start, end, quoted, Body(root, answers), outdated,
                resolved?.GetValueOrDefault(root.Id) ?? false));
        }
        return threads;
    }

    /// <summary>The commented lines: where they are now, else where they were when the comment was written; (0, 0) for the whole file.</summary>
    private static (int Start, int End) Lines(GhReviewComment c)
    {
        int end = c.Line ?? c.OriginalLine ?? 0;
        if (end <= 0) return (0, 0);
        int start = (c.Line is not null ? c.StartLine : c.OriginalStartLine) ?? end;
        return start is >= 1 && start <= end ? (start, end) : (end, end);
    }

    private static string Login(GhReviewComment c) => c.User?.Login is { Length: > 0 } login ? ReviewCommentRules.CleanBody(login) : "ghost";

    /// <summary>The first comment, then each reply under the name of who wrote it.</summary>
    private static string Body(GhReviewComment root, List<GhReviewComment> answers)
    {
        var sb = new StringBuilder(ReviewCommentRules.CleanBody(root.Body ?? "").Trim());
        foreach (var reply in answers)
            sb.Append("\n\n").Append(Login(reply)).Append(" replied: ").Append(ReviewCommentRules.CleanBody(reply.Body ?? "").Trim());
        return sb.Length <= MaxBodyChars ? sb.ToString() : sb.ToString(0, MaxBodyChars - 1) + "…";
    }

    /// <summary>
    /// The last <paramref name="count"/> lines of one side of a diff hunk: GitHub's hunk ends on the commented line, so
    /// these are the lines the comment is on, for <see cref="ReviewCommentRules.Locate"/> to find in the file here.
    /// </summary>
    internal static string[] QuoteFromHunk(string? hunk, ReviewCommentSide side, int count)
    {
        if (string.IsNullOrEmpty(hunk) || count <= 0) return [];
        char other = side == ReviewCommentSide.New ? '-' : '+';
        var lines = new List<string>();
        foreach (string raw in hunk.Split('\n'))
        {
            if (raw.Length == 0 || raw.StartsWith("@@", StringComparison.Ordinal) || raw[0] == '\\' || raw[0] == other) continue;
            lines.Add(raw[1..].TrimEnd());
        }
        int take = Math.Min(Math.Min(count, ReviewCommentRules.MaxQuotedLines), lines.Count);
        return [.. lines.Skip(lines.Count - take)];
    }

    /// <summary>Each reviewer's last verdict ("alice approved, bob requested changes"); comments alone aren't one.</summary>
    internal static string? Verdicts(List<GhPrReview>? reviews)
    {
        if (reviews is null) return null;
        var last = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var review in reviews)
        {
            if (review.Author?.Login is not { Length: > 0 } login) continue;
            string? verdict = review.State?.ToUpperInvariant() switch
            {
                "APPROVED" => "approved",
                "CHANGES_REQUESTED" => "requested changes",
                "DISMISSED" => null,
                _ => "",
            };
            if (verdict is null) { last.Remove(login); continue; }
            if (verdict.Length == 0) continue;
            if (!last.ContainsKey(login)) order.Add(login);
            last[login] = verdict;
        }
        var words = order.Where(last.ContainsKey).Select(login => $"{ReviewCommentRules.CleanBody(login)} {last[login]}").ToList();
        return words.Count == 0 ? null : string.Join(", ", words);
    }
}
