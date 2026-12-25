using System.Globalization;
using ErikTerm.App.Compare;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.Ui.Compare;

namespace ErikTerm.App.Integrations;

/// <summary>
/// Where Enter on a pull request looks for a checkout of its repository, in this order: the repository of the pane the
/// list was opened from (<see cref="Here"/>), the other open panes' repositories, the folders erikterm saw panes in
/// (the recent directories of remember_commands), and the repositories one level under <c>repos_root</c>.
/// </summary>
internal sealed record PullRequestPlaces(string? Here, IReadOnlyList<string> Panes, IReadOnlyList<string> Visited, string? ReposRoot)
{
    public static readonly PullRequestPlaces None = new(null, [], [], null);
}

/// <summary>A checkout of a pull request's repository, and the remote in it that points there.</summary>
internal sealed record PullRequestCheckoutAt(string Root, string Remote);

/// <summary>The fetch's outcome: why it failed, or the ref the review compares the pull request with ("origin/main").</summary>
internal sealed record PullRequestFetch(string? Error, string Base);

/// <summary>One git command: in <see cref="Cwd"/>; <see cref="Network"/>: it talks to a remote, so ssh must not prompt.</summary>
internal readonly record struct GitCall(string Cwd, string[] Args, int TimeoutMs, bool Network = false);

/// <summary>
/// A pull request reviewed in a checkout you already have, without touching its working tree or branches: the checkout
/// is found by its remotes (<see cref="Locate"/>), the pull request's head fetched into <c>refs/erikterm/pr/N</c> and its
/// target branch into the remote's tracking branch (<see cref="Fetch"/>), and <c>erikterm review --pr</c> compares the
/// two (<see cref="ReviewArgs"/>). Only on Enter: erikterm never fetches on its own. Refs of pull requests no longer
/// listed are deleted on the next fetch in that checkout. Without a checkout, <c>repos_root</c> can take a clone
/// (<see cref="CloneArgv"/>).
/// </summary>
internal sealed class PullRequestCheckouts(Func<GitCall, ToolResult>? git = null, Func<string, IEnumerable<string>>? directories = null,
    Func<string[], int, ToolResult>? tool = null)
{
    /// <summary>At most this many folders are asked for their remotes (one git call each).</summary>
    public const int MaxCandidates = 200;
    /// <summary>At most this many stale refs are deleted per fetch.</summary>
    public const int MaxDeletes = 50;
    private const int QuickMs = 5000, FetchMs = 120_000, CloneMs = 600_000;
    private const string RemoteUrls = @"^remote\..*\.url$";

    private readonly Func<GitCall, ToolResult> _git = git ?? RunGit;
    private readonly Func<string, IEnumerable<string>> _directories = directories ?? ChildDirectories;
    private readonly Func<string[], int, ToolResult> _tool = tool ?? ((argv, timeoutMs) => ToolRunner.Run(argv, null, timeoutMs));

    // ---- Finding a checkout -------------------------------------------------------------------------------------

    /// <summary>
    /// The folders to ask, in <see cref="PullRequestPlaces"/>' order, each once (compared as full paths, ignoring case
    /// on Windows and macOS): <c>repos_root</c>'s repositories with the pull request's repository name first.
    /// </summary>
    public List<string> Candidates(PullRequestPlaces places, InboxItem item)
    {
        var seen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        IEnumerable<string> all = [.. places.Here is { } here ? [here] : Array.Empty<string>(), .. places.Panes, .. places.Visited, .. ReposUnder(places.ReposRoot, item)];
        foreach (string dir in all.Where(d => d.Length > 0))
        {
            if (list.Count >= MaxCandidates) break;
            if (seen.Add(Normalize(dir))) list.Add(dir);
        }
        return list;
    }

    private static string Normalize(string dir) => dir.Replace('\\', '/').TrimEnd('/');

    /// <summary>The repositories one level under <paramref name="root"/> (<c>~</c> expanded), the one named like the pull request's repository first.</summary>
    internal IEnumerable<string> ReposUnder(string? root, InboxItem item)
    {
        if (ExpandHome(root) is not { } dir) return [];
        string name = RepoName(item);
        return _directories(dir).OrderBy(d => string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(d => d, StringComparer.Ordinal);
    }

    /// <summary><paramref name="path"/> with a leading <c>~</c> as the home folder; null when empty.</summary>
    internal static string? ExpandHome(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            return Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\'));
        return path;
    }

    /// <summary>The folders under <paramref name="dir"/> that are git repositories (a <c>.git</c> folder or file); none when it can't be read.</summary>
    private static IEnumerable<string> ChildDirectories(string dir)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(dir).Where(d => Directory.Exists(Path.Join(d, ".git")) || File.Exists(Path.Join(d, ".git")))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>The first of <paramref name="candidates"/> with a remote pointing at the pull request's repository, at its top level; null when none has one.</summary>
    public PullRequestCheckoutAt? Locate(InboxItem item, IEnumerable<string> candidates) =>
        candidates.Select(dir => CheckoutAt(dir, item)).FirstOrDefault(at => at is not null);

    private PullRequestCheckoutAt? CheckoutAt(string dir, InboxItem item)
    {
        var remotes = _git(new GitCall(dir, ["config", "--get-regexp", RemoteUrls], QuickMs));
        if (!remotes.Ok || RemoteFor(remotes.Stdout, item) is not { } remote) return null;
        var top = _git(new GitCall(dir, ["rev-parse", "--show-toplevel"], QuickMs));
        return top.Ok && top.Stdout.Trim() is { Length: > 0 } root ? new PullRequestCheckoutAt(root, remote) : null;
    }

    /// <summary>
    /// The remote in <c>git config --get-regexp ^remote\..*\.url$</c> output that points at the item's repository (any
    /// URL form <see cref="CiRemote.Parse"/> knows, compared ignoring case): origin first, then upstream, then the first other.
    /// </summary>
    internal static string? RemoteFor(string configOutput, InboxItem item)
    {
        var names = RemoteUrlsOf(configOutput).Where(r => CiRemote.Parse(r.Url) is { } remote && Matches(remote, item)).Select(r => r.Name).ToList();
        if (names.Contains("origin")) return "origin";
        return names.Contains("upstream") ? "upstream" : names.FirstOrDefault();
    }

    /// <summary>Each remote's name and URL in <c>git config --get-regexp</c> output ("remote.NAME.url URL" lines).</summary>
    private static IEnumerable<(string Name, string Url)> RemoteUrlsOf(string configOutput) =>
        configOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => (Line: line, Space: line.IndexOf(' ')))
            .Where(l => l.Space > "remote..url".Length && l.Line.StartsWith("remote.", StringComparison.Ordinal) && l.Line.AsSpan(0, l.Space).EndsWith(".url", StringComparison.Ordinal))
            .Select(l => (l.Line["remote.".Length..(l.Space - ".url".Length)], l.Line[(l.Space + 1)..].Trim()));

    /// <summary>Whether <paramref name="remote"/> is the item's repository: the same GitHub owner/name, or Azure DevOps organization, project and repository.</summary>
    internal static bool Matches(CiRemote remote, InboxItem item) => item.IsAzureDevOps
        ? remote.Host == CiHost.AzureDevOps && Same(remote.Org, item.Organization) && Same(remote.Project, item.Project) && Same(remote.Repo, item.Repo)
        : remote.Host == CiHost.GitHub && Same(remote.Slug, item.Repo);

    private static bool Same(string? a, string? b) => a is { Length: > 0 } && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- Fetching -----------------------------------------------------------------------------------------------

    /// <summary>refs/erikterm/pr/N: where the pull request's head is kept.</summary>
    public static string RefOf(int number) => ReviewPullRequest.RefPrefix + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The fetch of a pull request's head into refs/erikterm/pr/N and of its target branch into the remote's tracking
    /// branch, without tags or submodules. GitHub's head is <c>refs/pull/N/head</c> (also a fork's); Azure DevOps has no
    /// such ref, so its head is the source branch, which compared from the merge base shows what GitHub's would (its
    /// <c>refs/pull/N/merge</c> is a test merge into the target: no commits of its own, and gone while it conflicts).
    /// Null when a name can't be fetched safely.
    /// </summary>
    internal static string[]? FetchArgs(bool azureDevOps, int number, string? headBranch, string remote, string? baseBranch)
    {
        if (number <= 0 || !IsRefName(remote)) return null;
        string head;
        if (!azureDevOps) head = $"+refs/pull/{number.ToString(CultureInfo.InvariantCulture)}/head:{RefOf(number)}";
        else if (IsRefName(headBranch)) head = $"+refs/heads/{headBranch}:{RefOf(number)}";
        else return null;
        string[] args = ["fetch", "--no-tags", "--recurse-submodules=no", "--", remote, head];
        return IsRefName(baseBranch) ? [.. args, $"+refs/heads/{baseBranch}:refs/remotes/{remote}/{baseBranch}"] : args;
    }

    /// <summary>A branch or remote name that is safe in a refspec: no spaces, colons, globs or option-like start.</summary>
    internal static bool IsRefName(string? name) =>
        name is { Length: > 0 and < 256 } && name[0] is not ('-' or '/') && !name.EndsWith('/') && !name.Contains("..", StringComparison.Ordinal)
        && !name.EndsWith(".lock", StringComparison.Ordinal) && !name.AsSpan().ContainsAny(" \t\n\r\0~^:?*[\\@{") && !name.Any(char.IsControl);

    /// <summary>
    /// In the checkout: deletes the refs of pull requests no longer listed (all but <paramref name="keep"/>), fetches this
    /// one's head and target, and says what the review compares it with.
    /// </summary>
    public PullRequestFetch Fetch(PullRequestCheckoutAt at, InboxItem item, IReadOnlyCollection<int> keep)
    {
        if (FetchArgs(item.IsAzureDevOps, item.Number, item.HeadBranch, at.Remote, item.BaseBranch) is not { } args)
            return new PullRequestFetch($"The branch of {InboxText.Reference(item)} can't be fetched", "");
        RemoveStale(at.Root, [.. keep, item.Number]);
        var r = _git(new GitCall(at.Root, args, FetchMs, Network: true));
        if (!r.Ok) return new PullRequestFetch(FetchFailure(r, at.Remote), "");
        return new PullRequestFetch(null, BaseOf(at, item.BaseBranch));
    }

    /// <summary>The remote's tracking branch of the target; without one, the remote's default branch (its HEAD), else its main.</summary>
    private string BaseOf(PullRequestCheckoutAt at, string? baseBranch)
    {
        if (IsRefName(baseBranch)) return $"{at.Remote}/{baseBranch}";
        var head = _git(new GitCall(at.Root, ["symbolic-ref", "--quiet", "--short", $"refs/remotes/{at.Remote}/HEAD"], QuickMs));
        return head.Ok && head.Stdout.Trim() is { Length: > 0 } name ? name : $"{at.Remote}/main";
    }

    private static string FetchFailure(ToolResult r, string remote)
    {
        if (r.TimedOut) return $"git fetch {remote} timed out";
        if (r.StartError is { } start) return start;
        string first = r.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return first.Length > 0 ? first : $"git fetch {remote} failed";
    }

    /// <summary>Deletes refs/erikterm/pr/N for every N not in <paramref name="keep"/> (at most <see cref="MaxDeletes"/>).</summary>
    private void RemoveStale(string root, HashSet<int> keep)
    {
        var listed = _git(new GitCall(root, ["for-each-ref", "--format=%(refname)", ReviewPullRequest.RefPrefix], QuickMs));
        if (!listed.Ok) return;
        foreach (string stale in StaleRefs(listed.Stdout, keep).Take(MaxDeletes))
            _git(new GitCall(root, ["update-ref", "-d", stale], QuickMs));
    }

    /// <summary>The refs of <c>git for-each-ref refs/erikterm/pr/</c> whose pull request isn't in <paramref name="keep"/>.</summary>
    internal static List<string> StaleRefs(string forEachRef, IReadOnlySet<int> keep) =>
        [.. forEachRef.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => r.StartsWith(ReviewPullRequest.RefPrefix, StringComparison.Ordinal)
                && int.TryParse(r.AsSpan(ReviewPullRequest.RefPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && !keep.Contains(n))];

    // ---- The review ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The repository as <c>erikterm review --pr-repo</c> takes it: "owner/name", or "organization/project/repository";
    /// null when a part can't be one.
    /// </summary>
    internal static string? RepoSpec(InboxItem item)
    {
        if (!item.IsAzureDevOps) return InboxScope.IsSlug(item.Repo) ? item.Repo : null;
        string[] parts = [item.Organization ?? "", item.Project ?? "", item.Repo];
        return parts.All(p => p.Length > 0 && !p.Contains('/') && !p.Any(char.IsControl)) ? string.Join('/', parts) : null;
    }

    /// <summary>
    /// <c>erikterm review</c>'s arguments for the fetched pull request: <c>--pr N --pr-repo REPO --pr-title TITLE
    /// --pr-head BRANCH --pr-remote REMOTE --base REMOTE/TARGET</c>, and <c>--pr-fork</c> for a fork's.
    /// </summary>
    internal static string[] ReviewArgs(InboxItem item, string repoSpec, PullRequestCheckoutAt at, string @base)
    {
        string number = item.Number.ToString(CultureInfo.InvariantCulture);
        string head = IsRefName(item.HeadBranch) ? item.HeadBranch! : "pr-" + number;
        string[] args = ["review", "--pr", number, "--pr-repo", repoSpec, "--pr-title", item.Title, "--pr-head", head, "--pr-remote", at.Remote, "--base", @base];
        return item.CrossRepository ? [.. args, "--pr-fork"] : args;
    }

    // ---- Cloning ------------------------------------------------------------------------------------------------

    /// <summary>The folder a clone goes to: <c>repos_root/name</c>; null when the name can't be a folder.</summary>
    internal static string? CloneDirectory(string reposRoot, InboxItem item)
    {
        string name = RepoName(item);
        if (name.Length == 0 || name is "." or ".." || name.AsSpan().ContainsAny("/\\:") || name.Any(char.IsControl) || ExpandHome(reposRoot) is not { } root) return null;
        return Path.Join(root, name);
    }

    private static string RepoName(InboxItem item) => item.IsAzureDevOps ? item.Repo : item.Repo[(item.Repo.IndexOf('/') + 1)..];

    /// <summary>
    /// The clone: <c>gh repo clone owner/name DIR</c> on GitHub (gh's protocol and sign-in), <c>git clone -- URL DIR</c>
    /// on Azure DevOps (its https address); null when the repository isn't known well enough.
    /// </summary>
    internal static string[]? CloneArgv(InboxItem item, string directory)
    {
        if (RepoSpec(item) is null) return null;
        if (!item.IsAzureDevOps) return ["gh", "repo", "clone", item.Repo, directory];
        var remote = new CiRemote(CiHost.AzureDevOps, null, item.Organization!, item.Project!, item.Repo);
        return ["git", "clone", "--", $"{remote.ProjectUrl}/_git/{Uri.EscapeDataString(item.Repo)}", directory];
    }

    /// <summary>
    /// Clones the item's repository into <c>repos_root/name</c>: the checkout (origin is the repository), or why it
    /// failed. A folder that is there already is left alone.
    /// </summary>
    public (PullRequestCheckoutAt? At, string? Error) Clone(InboxItem item, string reposRoot)
    {
        if (CloneDirectory(reposRoot, item) is not { } directory || CloneArgv(item, directory) is not { } argv)
            return (null, $"{item.Repo} can't be cloned into {reposRoot}");
        if (Directory.Exists(directory) || File.Exists(directory)) return (null, $"{directory} is there already, but isn't a checkout of {item.Repo}");
        try { Directory.CreateDirectory(Path.GetDirectoryName(directory)!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ex.Message); }
        var r = argv[0] == "git"
            ? _git(new GitCall(Path.GetDirectoryName(directory)!, argv[1..], CloneMs, Network: true))
            : _tool(argv, CloneMs);
        if (r.Ok) return (new PullRequestCheckoutAt(directory, "origin"), null);
        if (r.TimedOut) return (null, "The clone timed out");
        string last = r.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        return (null, r.StartError ?? (last.Length > 0 ? last : "The clone failed"));
    }

    // ---- git ----------------------------------------------------------------------------------------------------

    /// <summary>git through <see cref="GitTool"/> (never prompts); a fetch also keeps ssh from asking, unless ssh is configured otherwise.</summary>
    private static ToolResult RunGit(GitCall call)
    {
        Dictionary<string, string>? environment = null;
        if (call.Network && Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") is null && !GitTool.Run(call.Cwd, "config", "core.sshCommand").Ok)
            environment = new Dictionary<string, string> { ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes" };
        // A fetch or a clone is what Enter on the pull request asked for, so it runs as typed (hooks, a partial clone's fetches); the lookups run nothing.
        var r = GitTool.Run(call.Cwd, call.Args, environment, call.TimeoutMs, call.Network ? GitPermissions.UserAsked : GitPermissions.None);
        return new ToolResult(r.ExitCode, System.Text.Encoding.UTF8.GetString(r.Stdout), r.Stderr, r.ExitCode == GitTool.TimedOut, r.ExitCode == -1 ? r.Stderr : null);
    }
}
