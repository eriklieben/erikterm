using System.Globalization;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ipc;
using ErikTerm.Config;
using ErikTerm.Ui.Compare;

namespace ErikTerm.App.Integrations;

/// <summary>
/// A vote asked for from a pull request's review (<c>pr-vote</c>): the repository ("owner/name" on GitHub,
/// organization, project and repository on Azure DevOps), the number and title, the vote, and a request for changes'
/// message.
/// </summary>
internal sealed record PullRequestVote(string Provider, string Repo, string? Organization, string? Project, int Number, string Title, ReviewVote Vote, string? Message)
{
    public bool IsAzureDevOps => Provider == InboxProvider.AzureDevOps;

    /// <summary>"acme/app #42", "web/shop !42".</summary>
    public string Label => IsAzureDevOps ? $"{Project}/{Repo} !{Number}" : $"{Repo} #{Number}";

    /// <summary>Whether <paramref name="item"/> is this pull request in Issues &amp; PRs.</summary>
    public bool Is(InboxItem item) =>
        item.IsPullRequest && item.Provider == Provider && item.Number == Number && Same(item.Repo, Repo)
        && (!IsAzureDevOps || (Same(item.Organization, Organization) && Same(item.Project, Project)));

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Voting from a pull request's review: the exact command per host and vote, the question the info bar asks before
/// running it, and the vote Issues &amp; PRs shows afterwards. Only approve, request changes / wait for the author, and
/// (Azure DevOps) reject; never a merge, never an admin or policy bypass. Only gh and az run; no token is read.
/// </summary>
internal static class PullRequestVotes
{
    /// <summary>The message of a request for changes is cut here.</summary>
    public const int MaxMessageChars = CommentEditor.MaxChars;

    /// <summary>The <c>vote</c> of a <c>pr-vote</c> request.</summary>
    public static string Name(ReviewVote vote) => vote switch
    {
        ReviewVote.Approve => "approve",
        ReviewVote.Reject => "reject",
        _ => "wait-for-author",
    };

    /// <summary>A <c>pr-vote</c> request as a vote, or why it can't be one.</summary>
    public static PullRequestVote? From(IpcRequest r, out string? error)
    {
        string repository = r.Repository ?? "";
        var parts = repository.Split('/');
        string message = (r.Text ?? "").Trim();
        var vote = VoteOf(r.Vote);
        if (vote is null) error = $"unknown vote '{r.Vote}' (expected approve, wait-for-author or reject)";
        else if (r.PullRequest is not > 0) error = "pr-vote needs the pull request's number";
        else error = RepositoryProblem(repository, parts) ?? (parts.Length == 2 ? GitHubProblem(vote.Value, message) : null);
        if (error is not null) return null;
        string title = GitHubInbox.Flatten(r.Title ?? "");
        string? body = message.Length == 0 ? null : message[..Math.Min(message.Length, MaxMessageChars)];
        int number = r.PullRequest!.Value;
        return parts.Length == 2
            ? new PullRequestVote(InboxProvider.GitHub, repository, null, null, number, title, vote!.Value, body)
            : new PullRequestVote(InboxProvider.AzureDevOps, parts[2], parts[0], parts[1], number, title, vote!.Value, null);
    }

    private static ReviewVote? VoteOf(string? name) => name switch
    {
        "approve" => ReviewVote.Approve,
        "wait-for-author" => ReviewVote.WaitForAuthor,
        "reject" => ReviewVote.Reject,
        _ => null,
    };

    private static string? RepositoryProblem(string repository, string[] parts) => parts.Length switch
    {
        2 => InboxScope.IsSlug(repository) ? null : $"not a GitHub repository: {repository}",
        3 => parts.All(InboxAzureDevOpsConfig.IsName) ? null : $"not an Azure DevOps repository: {repository}",
        _ => "pr-vote needs the repository: owner/name or organization/project/repository",
    };

    private static string? GitHubProblem(ReviewVote vote, string message)
    {
        if (vote == ReviewVote.Reject) return "GitHub has no reject: request changes instead";
        return vote == ReviewVote.WaitForAuthor && message.Length == 0 ? "a request for changes needs a message on GitHub" : null;
    }

    /// <summary>
    /// The command: <c>gh pr review N -R owner/name --approve</c> or <c>--request-changes -b TEXT</c>; <c>az repos pr
    /// set-vote --id N --vote approve|wait-for-author|reject --org https://dev.azure.com/ORG</c>, with az's defaults
    /// switched off.
    /// </summary>
    public static string[] Argv(PullRequestVote v)
    {
        string number = v.Number.ToString(CultureInfo.InvariantCulture);
        if (v.IsAzureDevOps)
        {
            var remote = new CiRemote(CiHost.AzureDevOps, null, v.Organization!, v.Project!, v.Repo);
            return ["az", "repos", "pr", "set-vote", "--id", number, "--vote", Name(v.Vote), "--org", remote.OrgUrl, "--detect", "false", "--only-show-errors", "--output", "json"];
        }
        return v.Vote == ReviewVote.Approve
            ? ["gh", "pr", "review", number, "-R", v.Repo, "--approve"]
            : ["gh", "pr", "review", number, "-R", v.Repo, "--request-changes", "-b", v.Message ?? ""];
    }

    /// <summary>The command as the info bar shows it: each argument quoted where a shell would need it.</summary>
    public static string CommandText(IEnumerable<string> argv) => string.Join(' ', argv.Select(Quote));

    private static string Quote(string a) => a.Length > 0 && a.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '=' or '@')
        ? a : "'" + a.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>The question: "Approve acme/app #42?", "Request changes on …?", "Wait for the author on …?", "Reject …?".</summary>
    public static string Question(PullRequestVote v) => v.Vote switch
    {
        ReviewVote.Approve => $"Approve {v.Label}?",
        ReviewVote.Reject => $"Reject {v.Label}?",
        _ => v.IsAzureDevOps ? $"Wait for the author on {v.Label}?" : $"Request changes on {v.Label}?",
    };

    /// <summary>The button that runs it.</summary>
    public static string Button(PullRequestVote v) => v.Vote switch
    {
        ReviewVote.Approve => "Approve",
        ReviewVote.Reject => "Reject",
        _ => v.IsAzureDevOps ? "Wait for Author" : "Request Changes",
    };

    /// <summary>The toast once it worked: "Approved acme/app #42".</summary>
    public static string Done(PullRequestVote v) => v.Vote switch
    {
        ReviewVote.Approve => $"Approved {v.Label}",
        ReviewVote.Reject => $"Rejected {v.Label}",
        _ => v.IsAzureDevOps ? $"Waiting for the author on {v.Label}" : $"Requested changes on {v.Label}",
    };

    /// <summary>Your vote as Issues &amp; PRs keeps it (<see cref="InboxItem.MyVote"/>).</summary>
    public static string MyVote(PullRequestVote v) => v.Vote switch
    {
        ReviewVote.Approve => InboxVote.Approved,
        ReviewVote.Reject => InboxVote.Rejected,
        _ => v.IsAzureDevOps ? InboxVote.WaitingForAuthor : InboxVote.ChangesRequested,
    };

    /// <summary>Why it didn't work, in a line: gh's or az's own words, signed out, missing, too slow.</summary>
    public static string Failure(PullRequestVote v, ToolResult r) => v.IsAzureDevOps ? AzureDevOpsInbox.Failure(r) : GitHubInbox.Failure(r);
}
