using ErikTerm.Ui;

namespace ErikTerm.App.Integrations;

/// <summary>What git says about the focused pane's repository when the worktree overlay opens.</summary>
internal sealed record WorktreeRepo(string MainRoot, string Name, string DefaultBase, IReadOnlyList<string> Branches);

/// <summary>
/// The git half of "New Agent Worktree": reading the repository and creating the worktree. Everything is an argv
/// (<see cref="ToolRunner"/>), branch and base are validated before they reach git, and nothing is ever forced. Reading
/// runs nothing the repository names (<see cref="GitHardening"/>); creating the worktree is what the user asked for, in
/// their own repository, and runs as if they had typed it.
/// </summary>
internal static class WorktreeGit
{
    private const int ProbeTimeoutMs = 3000;
    private const int CreateTimeoutMs = 300_000; // a large checkout, or a post-checkout hook
    private const string Heads = "refs/heads/", Quiet = "--quiet";

    /// <summary>The repository at <paramref name="cwd"/> (a subdirectory or linked worktree is fine); null with <paramref name="error"/> when there is none.</summary>
    public static WorktreeRepo? Probe(string cwd, out string? error)
    {
        error = null;
        if (ToolRunner.Search("git", Environment.GetEnvironmentVariable("PATH")) is null) { error = "git isn't on PATH"; return null; }
        var common = Git(cwd, ProbeTimeoutMs, "rev-parse", "--git-common-dir");
        if (!common.Ok || common.Stdout.Trim().Length == 0) { error = $"Not in a git repository: {cwd}"; return null; }
        var top = Git(cwd, ProbeTimeoutMs, "rev-parse", "--show-toplevel"); // fails in a bare repository: that's fine
        string root = WorktreeLauncher.MainRoot(Path.GetFullPath(common.Stdout.Trim(), cwd), top.Ok ? top.Stdout.Trim() : null);

        var refs = Git(cwd, ProbeTimeoutMs, "for-each-ref", "--format=%(refname)", "refs/heads");
        var branches = refs.Ok
            ? refs.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(r => r.StartsWith(Heads, StringComparison.Ordinal)).Select(r => r[Heads.Length..]).ToList()
            : [];
        var head = Git(cwd, ProbeTimeoutMs, "symbolic-ref", Quiet, "refs/remotes/origin/HEAD");
        string @base = WorktreeLauncher.ChooseBase(head.Ok ? head.Stdout : null, branches.Contains("main"), branches.Contains("master"));
        return new WorktreeRepo(root, WorktreeLauncher.RepoName(root), @base, branches);
    }

    /// <summary>
    /// Creates the branch and its worktree; null on success, else what went wrong (git's own words when it was git).
    /// The checks come first so a mistake leaves nothing behind.
    /// </summary>
    public static string? Create(WorktreeRequest request)
    {
        if (request.PullRequest is { } pr) return CreateFromPullRequest(request, pr);
        string cwd = request.Cwd;
        if (WorktreeLauncher.BranchProblem(request.Branch) is { } problem) return problem;
        if (WorktreeLauncher.BaseProblem(request.Base) is { } baseProblem) return baseProblem;

        var format = Git(cwd, ProbeTimeoutMs, "check-ref-format", "--branch", request.Branch);
        if (!format.Ok || format.Stdout.Trim() != request.Branch) return Failure(format, $"\"{request.Branch}\" isn't a valid branch name");
        if (!Git(cwd, ProbeTimeoutMs, "rev-parse", "--verify", Quiet, request.Base + "^{commit}").Ok) return $"Unknown base: {request.Base}";
        if (BranchExists(cwd, request.Branch)) return $"Branch {request.Branch} already exists";
        if (Directory.Exists(request.Directory) || File.Exists(request.Directory)) return $"{request.Directory} already exists";
        if (CreateParent(request.Directory) is { } parentProblem) return parentProblem;

        // --no-track: a base like origin/main must not become the new branch's upstream (a plain push would go there).
        var add = Asked(cwd, "worktree", "add", "--no-track", "-b", request.Branch, "--", request.Directory, request.Base);
        return add.Ok ? null : Failure(add, "git worktree add failed");
    }

    /// <summary>
    /// A pull request's worktree: its head branch, fetched from the remote that holds the PR's repository, checked out
    /// as it is when a local branch has that name already, else as a new branch tracking the remote one (so a push
    /// updates the PR). Pull requests from forks are refused before they get here.
    /// </summary>
    private static string? CreateFromPullRequest(WorktreeRequest request, PullRequestCheckout pr)
    {
        string cwd = request.Cwd, branch = pr.HeadBranch;
        if (WorktreeLauncher.BranchProblem(branch) is { } problem) return problem;
        var format = Git(cwd, ProbeTimeoutMs, "check-ref-format", "--branch", branch);
        if (!format.Ok || format.Stdout.Trim() != branch) return Failure(format, $"\"{branch}\" isn't a valid branch name");
        if (Directory.Exists(request.Directory) || File.Exists(request.Directory)) return $"{request.Directory} already exists";

        var remotes = Git(cwd, ProbeTimeoutMs, "config", "--get-regexp", @"^remote\..*\.url$"); // as configured, before any insteadOf
        if (RemoteOf(remotes.Ok ? remotes.Stdout : "", pr) is not { } remote)
            return $"No remote of this repository points at {IssueLink.RepoOf(pr.Url) ?? "the pull request's repository"}";
        string tracking = $"refs/remotes/{remote}/{branch}";
        var fetch = Asked(cwd, "fetch", "--no-tags", "--", remote, $"+refs/heads/{branch}:{tracking}");
        if (!fetch.Ok) return Failure(fetch, $"git fetch {remote} {branch} failed");
        if (CreateParent(request.Directory) is { } parentProblem) return parentProblem;
        return AddPullRequestWorktree(cwd, request.Directory, branch, remote, tracking);
    }

    /// <summary>
    /// The pull request's worktree once its branch is fetched to <paramref name="tracking"/>: the local branch as it is
    /// when there is one, else a new one that tracks <paramref name="remote"/>'s.
    /// </summary>
    private static string? AddPullRequestWorktree(string cwd, string directory, string branch, string remote, string tracking)
    {
        if (BranchExists(cwd, branch))
        {
            var existing = Asked(cwd, "worktree", "add", "--", directory, branch);
            return existing.Ok ? null : Failure(existing, "git worktree add failed");
        }
        var add = Asked(cwd, "worktree", "add", "--no-track", "-b", branch, "--", directory, tracking);
        if (!add.Ok) return Failure(add, "git worktree add failed");
        // The upstream by hand: --track refuses a ref outside the remote's fetch refspec (a --single-branch clone).
        bool tracked = Git(cwd, ProbeTimeoutMs, "config", $"branch.{branch}.remote", remote).Ok
            && Git(cwd, ProbeTimeoutMs, "config", $"branch.{branch}.merge", Heads + branch).Ok;
        return tracked ? null : $"The worktree is at {directory}, but {branch} doesn't track {remote}/{branch}";
    }

    /// <summary>The pull request's remote: the one it names when that is configured here, else the one its URL points at.</summary>
    internal static string? RemoteOf(string remoteUrls, PullRequestCheckout pr)
    {
        if (pr.Remote is not { } named) return IssueLink.RemoteFor(remoteUrls, pr.Url);
        string key = $"remote.{named}.url ";
        return remoteUrls.Split('\n').Any(line => line.TrimStart().StartsWith(key, StringComparison.Ordinal)) ? named : null;
    }

    private static bool BranchExists(string cwd, string branch) => Git(cwd, ProbeTimeoutMs, "show-ref", "--verify", Quiet, Heads + branch).Ok;

    private static string? CreateParent(string directory)
    {
        try
        {
            if (Path.GetDirectoryName(directory) is { Length: > 0 } parent) Directory.CreateDirectory(parent);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Couldn't create the directory: {ex.Message}";
        }
    }

    private static string Failure(ToolResult result, string fallback)
    {
        if (result.TimedOut) return $"{fallback} (timed out)";
        if (result.StartError is { } start) return $"{fallback}: {start}";
        string detail = result.Stderr.Trim();
        return detail.Length > 0 ? detail : fallback;
    }

    /// <summary>
    /// git to read the repository at <paramref name="cwd"/>. A bare repository that isn't inside a checkout (one kept for
    /// its worktrees) is named to git, which otherwise refuses it (<see cref="GitHardening.GitDir"/>).
    /// </summary>
    private static ToolResult Git(string cwd, int timeoutMs, params string[] arguments) =>
        ToolRunner.Run(["git", "-C", cwd, .. GitHardening.GitDir(cwd), .. arguments], null, timeoutMs);

    /// <summary>
    /// The fetch and the <c>git worktree add</c> the user asked for in the form: with their hooks (post-checkout; git-lfs
    /// and husky install theirs) and able to fetch what a partial clone leaves out, as when they type the command.
    /// </summary>
    private static ToolResult Asked(string cwd, params string[] arguments) =>
        ToolRunner.Run(["git", "-C", cwd, .. GitHardening.GitDir(cwd), .. arguments], null, CreateTimeoutMs, git: GitPermissions.UserAsked);
}
