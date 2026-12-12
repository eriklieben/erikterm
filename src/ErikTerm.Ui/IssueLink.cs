using System.Text;
using System.Text.RegularExpressions;

namespace ErikTerm.Ui;

public enum GitHubItemKind { Issue, PullRequest }

/// <summary>An issue or pull request as gh reported it. <see cref="HeadBranch"/> and <see cref="CrossRepository"/> are a PR's.</summary>
public sealed record GitHubItem(GitHubItemKind Kind, int Number, string Title, string Body, string Url, string State, string? HeadBranch = null, bool CrossRepository = false)
{
    public bool IsPullRequest => Kind == GitHubItemKind.PullRequest;
}

/// <summary>
/// A launch that checks out a pull request's head branch instead of creating a new branch. <see cref="Remote"/>: the
/// remote its branch is on when that is known already (a pull request's review); else the one <see cref="Url"/> points at.
/// </summary>
public sealed record PullRequestCheckout(int Number, string HeadBranch, string Url, string? Remote = null);

/// <summary>A <c>#123</c> at the start of the prompt, and what the user typed after it.</summary>
public readonly record struct IssueReference(int Number, string Rest);

/// <summary>Why a <c>#123</c> couldn't be looked up.</summary>
public enum LookupFailure { GhMissing, SignedOut, NotGitHub, NotFound, TimedOut, Unreadable, Other }

/// <summary>
/// The pure part of "start a worktree from an issue or PR": spotting <c>#123</c> in the prompt, the prompt and branch
/// an issue gives, which remote a PR's branch is on, and the one-line messages. gh itself runs in ErikTerm.App
/// (Integrations/GitHubIssues.cs).
/// </summary>
public static partial class IssueLink
{
    /// <summary>The issue body is cut here (at a word): enough for the agent to start, short enough to read in the preview.</summary>
    public const int MaxBodyChars = 1500;

    [GeneratedRegex(@"^\s*#(\d{1,9})(?=$|[\s:.,;!?)])", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.CultureInvariant | RegexOptions.Singleline, matchTimeoutMilliseconds: 200)]
    private static partial Regex HtmlCommentRegex();

    /// <summary><c>#123</c> at the start of the prompt (a mention later on is just text), or null.</summary>
    public static IssueReference? Parse(string prompt)
    {
        var m = ReferenceRegex().Match(prompt);
        if (!m.Success || !int.TryParse(m.Groups[1].ValueSpan, out int number) || number <= 0) return null;
        string rest = prompt[m.Length..].TrimStart().TrimStart(':', ',', '.', ';').Trim();
        return new IssueReference(number, rest);
    }

    /// <summary>
    /// The agent's prompt: "Fix #123: title. The issue says: body… rest". The form's prompt is one line, so the body's line
    /// breaks become spaces; issue-template comments go, and the body is cut at <see cref="MaxBodyChars"/>.
    /// </summary>
    public static string Prompt(GitHubItem item, string rest)
    {
        var sb = new StringBuilder();
        string title = OneLine(item.Title);
        if (item.IsPullRequest) sb.Append("Work on pull request #").Append(item.Number).Append(" (branch ").Append(item.HeadBranch).Append("): ");
        else sb.Append("Fix #").Append(item.Number).Append(": ");
        sb.Append(title);
        EndSentence(sb);
        string body = Truncate(OneLine(HtmlCommentRegex().Replace(item.Body, " ")), MaxBodyChars);
        if (body.Length > 0)
        {
            sb.Append(item.IsPullRequest ? " The pull request says: " : " The issue says: ").Append(body);
            EndSentence(sb);
        }
        if (OneLine(rest) is { Length: > 0 } extra) sb.Append(' ').Append(extra);
        return sb.ToString();
    }

    /// <summary>An issue's branch: <c>123-slug-of-the-title</c> (the same slugging as a prompt), or <c>issue-123</c>. A PR's: its head branch.</summary>
    public static string BranchFor(GitHubItem item)
    {
        if (item.IsPullRequest) return item.HeadBranch ?? "";
        string slug = WorktreeLauncher.Slug(item.Title);
        return slug.Length > 0 ? $"{item.Number}-{slug}" : $"issue-{item.Number}";
    }

    /// <summary>The line under the prompt once it resolved: "✓ #123 Title", or for a PR "✓ PR #45 Title · branch x".</summary>
    public static string Confirmation(GitHubItem item)
    {
        string title = OneLine(item.Title);
        string state = item.State.ToUpperInvariant() switch
        {
            "CLOSED" => " (closed)",
            "MERGED" => " (merged)",
            _ => "",
        };
        return item.IsPullRequest
            ? $"✓ PR #{item.Number} {title}{state} · branch {item.HeadBranch}"
            : $"✓ #{item.Number} {title}{state}";
    }

    /// <summary>
    /// Why this item can't be used, or null: a PR from a fork (its branch isn't on a remote of this repository), or the
    /// other kind than asked for (<paramref name="want"/>, from <c>--issue</c> / <c>--pr</c>).
    /// </summary>
    public static string? Refusal(GitHubItem item, GitHubItemKind? want = null)
    {
        int n = item.Number;
        if (want == GitHubItemKind.Issue && item.IsPullRequest) return $"#{n} is a pull request, not an issue: use --pr {n}";
        if (want == GitHubItemKind.PullRequest && !item.IsPullRequest) return $"#{n} is an issue, not a pull request: use --issue {n}";
        if (item.IsPullRequest && item.CrossRepository) return $"#{n} is a pull request from a fork, which can't be checked out here: use gh pr checkout {n}";
        if (item.IsPullRequest && WorktreeLauncher.BranchProblem(item.HeadBranch ?? "") is not null) return $"#{n}'s branch \"{item.HeadBranch}\" can't be checked out";
        return null;
    }

    /// <summary>What went wrong, from gh's exit code and stderr. Signed out is exit 4; a missing remote also says "gh auth login", so it's checked first.</summary>
    public static LookupFailure Classify(int exitCode, string stderr, bool timedOut, bool notStarted)
    {
        if (notStarted) return LookupFailure.GhMissing;
        if (timedOut) return LookupFailure.TimedOut;
        if (Mentions(stderr, "none of the git remotes", "no git remotes", "not a git repository", "could not determine", "unable to determine"))
            return LookupFailure.NotGitHub;
        if (Mentions(stderr, "HTTP 404", "Not Found", "Could not resolve to")) return LookupFailure.NotFound;
        if (exitCode == 4 || Mentions(stderr, "gh auth login", "not logged in", "authentication required", "HTTP 401"))
            return LookupFailure.SignedOut;
        return LookupFailure.Other;
    }

    /// <summary>The reason, in a few words (no trailing period); <paramref name="detail"/> is gh's own words for <see cref="LookupFailure.Other"/>.</summary>
    public static string Reason(LookupFailure failure, int number, string? detail = null) => failure switch
    {
        LookupFailure.GhMissing => "gh isn't installed",
        LookupFailure.SignedOut => "gh isn't signed in (gh auth login)",
        LookupFailure.NotGitHub => "this repository has no GitHub remote",
        LookupFailure.NotFound => $"there is no issue or pull request #{number} in this repository",
        LookupFailure.TimedOut => "GitHub didn't answer in time",
        LookupFailure.Unreadable => "gh's answer couldn't be read",
        _ => FirstLine(detail) is { Length: > 0 } line ? "gh: " + line : "gh failed",
    };

    /// <summary>The quiet line under the prompt when a lookup failed: the prompt itself is left as typed.</summary>
    public static string FormNote(int number, string reason) => $"#{number} not looked up: {reason}";

    /// <summary>
    /// The remote a PR's branch is fetched from: the one whose URL names the PR's repository (origin when several do),
    /// from <c>git config --get-regexp ^remote\..*\.url$</c> output ("remote.NAME.url URL" lines). Null when none does.
    /// </summary>
    public static string? RemoteFor(string remoteUrls, string prUrl)
    {
        if (RepoOf(prUrl) is not { } wanted) return null;
        string? found = null;
        foreach (var line in remoteUrls.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int space = line.IndexOf(' ');
            if (space < 0) continue;
            string key = line[..space];
            if (!key.StartsWith("remote.", StringComparison.Ordinal) || !key.EndsWith(".url", StringComparison.Ordinal) || key.Length <= 11) continue;
            if (!string.Equals(RepoOf(line[(space + 1)..]), wanted, StringComparison.OrdinalIgnoreCase)) continue;
            string name = key[7..^4];
            if (name == "origin") return name;
            found ??= name;
        }
        return found;
    }

    /// <summary>"owner/repo" of a GitHub web or remote URL (https, ssh or scp-like git@host:owner/repo.git), or null.</summary>
    public static string? RepoOf(string url)
    {
        string s = url.Trim();
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) s = s[(scheme + 3)..];
        else if (s.IndexOf(':') is var colon and > 0) s = s[..colon] + "/" + s[(colon + 1)..];
        var segments = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 3) return null; // host, owner, repo
        string repo = segments[2].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[2][..^4] : segments[2];
        return repo.Length > 0 ? $"{segments[1]}/{repo}" : null;
    }

    private static bool Mentions(string text, params string[] needles) =>
        needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));

    private static string? FirstLine(string? text)
    {
        if (text is null) return null;
        string line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 120 ? line[..120] + "…" : line;
    }

    /// <summary>Line breaks, tabs and runs of spaces become one space.</summary>
    private static string OneLine(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else if (!char.IsControl(c)) sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max) return text;
        int cut = text.LastIndexOf(' ', max);
        if (cut <= max / 2) cut = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..cut].TrimEnd() + "…";
    }

    private static void EndSentence(StringBuilder sb)
    {
        if (sb.Length > 0 && sb[^1] is not ('.' or '!' or '?' or '…')) sb.Append('.');
    }
}
