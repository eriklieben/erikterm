using System.Net.Sockets;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.Ui.Compare;

namespace ErikTerm.App.Compare;

/// <summary>
/// A pull request's review asking the erikterm it runs in (its control socket): <c>pr-vote</c>, which erikterm asks
/// about in its info bar before running gh or az (WindowFeatures/WindowInbox.cs), and <c>new-worktree</c> for the
/// pull request's branch in this checkout, opened in a tab (Worktrees/WindowWorktrees.cs). The review itself runs
/// neither gh nor az.
/// </summary>
internal sealed class ReviewPullRequestHost(Func<string, IpcRequest, IpcResponse>? send = null, string? socket = null) : IReviewPullRequestHost
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5), WorktreeWait = TimeSpan.FromMinutes(5);

    private readonly Func<string, IpcRequest, IpcResponse>? _send = send;

    public string? Vote(ReviewPullRequest pr, ReviewVote vote, string? message) =>
        Ask(VoteRequest(pr, vote, message), Wait, "erikterm couldn't ask about the vote");

    public string? Worktree(ReviewPullRequest pr, string root) =>
        Ask(WorktreeRequest(pr, root), WorktreeWait, "erikterm couldn't create the worktree");

    /// <summary>The vote for erikterm to ask about: the repository, number, title and vote, and a request for changes' message.</summary>
    internal static IpcRequest VoteRequest(ReviewPullRequest pr, ReviewVote vote, string? message) => new()
    {
        Command = "pr-vote", PaneId = CallerPane, Repository = pr.Repo, PullRequest = pr.Number, Title = pr.Title,
        Vote = PullRequestVotes.Name(vote), Text = message,
    };

    /// <summary>
    /// The worktree, in a tab: the pull request's branch from its remote, tracking it (nothing is looked up); a fork's
    /// fetched head as a new branch pr-N, since its branch isn't on any remote here.
    /// </summary>
    internal static IpcRequest WorktreeRequest(ReviewPullRequest pr, string root) => pr.Fork
        ? new IpcRequest { Command = "new-worktree", PaneId = CallerPane, Cwd = root, Placement = "tab", Branch = $"pr-{pr.Number}", Base = pr.Ref }
        : new IpcRequest { Command = "new-worktree", PaneId = CallerPane, Cwd = root, Placement = "tab", PullRequest = pr.Number, Branch = pr.HeadBranch, Remote = pr.Remote, Title = pr.Title };

    private static int? CallerPane => int.TryParse(Environment.GetEnvironmentVariable(IpcPaths.PaneVariable), out int id) ? id : null;

    private string? Ask(IpcRequest request, TimeSpan wait, string fallback)
    {
        string? path = socket ?? Environment.GetEnvironmentVariable(IpcPaths.SocketVariable);
        if (string.IsNullOrEmpty(path) || (_send is null && !File.Exists(path))) return "This needs the review to run in an erikterm pane";
        try
        {
            var response = _send is { } fake ? fake(path, request) : IpcClient.Send(path, request, wait);
            return response.Ok ? null : response.Error ?? fallback;
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            return $"Couldn't reach erikterm: {ex.Message}";
        }
    }
}
