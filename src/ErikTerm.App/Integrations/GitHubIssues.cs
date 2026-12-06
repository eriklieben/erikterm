using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.Ui;

namespace ErikTerm.App.Integrations;

/// <summary><c>gh api repos/{owner}/{repo}/issues/N</c>: an issue, or a PR (then <see cref="PullRequest"/> is set).</summary>
internal sealed class GhIssue
{
    public int Number { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? State { get; set; }
    [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
    [JsonPropertyName("pull_request")] public GhIssuePullRequest? PullRequest { get; set; }
}

internal sealed class GhIssuePullRequest
{
    public string? Url { get; set; }
}

/// <summary><c>gh pr view N --json number,title,headRefName,url,state,isCrossRepository</c>.</summary>
internal sealed class GhPullRequestHead
{
    public int Number { get; set; }
    public string? Title { get; set; }
    public string? HeadRefName { get; set; }
    public string? Url { get; set; }
    public string? State { get; set; }
    public bool IsCrossRepository { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GhIssue))]
[JsonSerializable(typeof(GhPullRequestHead))]
internal sealed partial class GhIssueJsonContext : JsonSerializerContext;

/// <summary>What looking up #N gave: the item, or why there is none (a few words, see <see cref="IssueLink.Reason"/>).</summary>
internal sealed record GitHubLookup(GitHubItem? Item, string? Error);

/// <summary>
/// Looks up a <c>#123</c> for New Agent Worktree and <c>new-worktree --issue/--pr</c>. Only gh runs (never its token is
/// read), in the repository's directory so gh picks the repository from its remotes, with a timeout. One call tells an
/// issue from a PR, since they share numbers; a PR takes a second for its head branch.
/// </summary>
internal static class GitHubIssues
{
    private const int GhTimeoutMs = 15_000;
    private const string PrFields = "number,title,headRefName,url,state,isCrossRepository";

    public static GitHubLookup Lookup(string cwd, int number, GitHubItemKind? want = null) =>
        ToolRunner.Has("gh") ? Lookup(argv => ToolRunner.Run(argv, cwd, GhTimeoutMs), number, want) : Failed(LookupFailure.GhMissing, number);

    /// <summary>The lookup with <paramref name="gh"/> running each gh argv (tests feed recorded answers).</summary>
    internal static GitHubLookup Lookup(Func<string[], ToolResult> gh, int number, GitHubItemKind? want = null)
    {
        var issue = gh(["gh", "api", "repos/{owner}/{repo}/issues/" + number]);
        if (!issue.Ok) return Failed(issue, number);
        string? prJson = null;
        if (IsPullRequest(issue.Stdout))
        {
            var pr = gh(["gh", "pr", "view", number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", PrFields]);
            if (!pr.Ok) return Failed(pr, number);
            prJson = pr.Stdout;
        }
        if (FromJson(issue.Stdout, prJson) is not { } item) return Failed(LookupFailure.Unreadable, number);
        return IssueLink.Refusal(item, want) is { } refusal ? new GitHubLookup(null, refusal) : new GitHubLookup(item, null);
    }

    private static GitHubLookup Failed(LookupFailure failure, int number) => new(null, IssueLink.Reason(failure, number));

    private static GitHubLookup Failed(ToolResult result, int number) =>
        new(null, IssueLink.Reason(IssueLink.Classify(result.ExitCode, result.Stderr, result.TimedOut, result.StartError is not null), number, result.Stderr));

    /// <summary>Whether the issues endpoint's answer is a pull request (it has a <c>pull_request</c> key).</summary>
    public static bool IsPullRequest(string issueJson) => ParseIssue(issueJson)?.PullRequest is not null;

    /// <summary>
    /// The item from the issues endpoint's JSON and, for a PR, <c>gh pr view</c>'s; null when either can't be read, or a
    /// PR comes without its head branch. Only github.com-style https URLs are kept.
    /// </summary>
    public static GitHubItem? FromJson(string issueJson, string? prJson)
    {
        if (ParseIssue(issueJson) is not { Number: > 0 } issue) return null;
        string title = issue.Title ?? "", body = issue.Body ?? "";
        if (issue.PullRequest is null)
            return new GitHubItem(GitHubItemKind.Issue, issue.Number, title, body, SafeUrl(issue.HtmlUrl), issue.State ?? "");
        if (prJson is null || ParsePr(prJson) is not { HeadRefName: { Length: > 0 } head } pr) return null;
        return new GitHubItem(GitHubItemKind.PullRequest, issue.Number, pr.Title ?? title, body, SafeUrl(pr.Url ?? issue.HtmlUrl), pr.State ?? issue.State ?? "",
            head, pr.IsCrossRepository);
    }

    private static string SafeUrl(string? url) =>
        url is { Length: < 2048 } && url.StartsWith("https://", StringComparison.Ordinal) && !url.AsSpan().ContainsAny(" \0\n\r\t\"'<>`") ? url : "";

    private static GhIssue? ParseIssue(string json)
    {
        try { return JsonSerializer.Deserialize(json, GhIssueJsonContext.Default.GhIssue); }
        catch (JsonException) { return null; }
    }

    private static GhPullRequestHead? ParsePr(string json)
    {
        try { return JsonSerializer.Deserialize(json, GhIssueJsonContext.Default.GhPullRequestHead); }
        catch (JsonException) { return null; }
    }
}
