using ErikTerm.App.Integrations;
using ErikTerm.Ui;

namespace ErikTerm.App.Automations;

/// <summary>
/// The git a run's cleanup needs (off the main thread): whether it changed anything, removing its worktree and branch,
/// and on_change. All of it runs unattended in a tree an agent just edited, so nothing that tree or its repository
/// names runs: none of the repository's hooks, in its hooks folder or named in its configuration (unless the automation
/// sets on_change_hooks; the hooks folder of the user's own git configuration does run for the commit and push), and no
/// git status, add or commit where the repository's own configuration is neither plain nor trusted
/// (<see cref="GitTrust"/>: nobody is there to answer the question). on_change also makes sure the worktree still is
/// the one git made for the run (<see cref="WorktreeProblem"/>).
/// </summary>
internal static class AutomationGit
{
    private const int TimeoutMs = 20_000;

    /// <summary>
    /// True when the worktree has no changed, staged or new file and <paramref name="branch"/> has no commit that no other
    /// local or remote branch has, so removing both loses nothing; null when git couldn't tell.
    /// </summary>
    public static bool? IsQuiet(string worktree, string branch)
    {
        if (!Directory.Exists(worktree) || WorktreeLauncher.BranchProblem(branch) is not null) return null;
        var read = GitTrust.WorkTree(worktree);
        if (!read.Ok) return null; // git can't be asked here: the run is kept
        var status = ToolRunner.Run(["git", "-C", worktree, "status", "--porcelain", "--untracked-files=normal"], null, TimeoutMs, git: read.Allow);
        if (!status.Ok) return null;
        if (status.Stdout.Trim().Length > 0) return false;
        var head = ToolRunner.Run(["git", "-C", worktree, "symbolic-ref", "--quiet", "--short", "HEAD"], null, TimeoutMs);
        if (!head.Ok || head.Stdout.Trim() != branch) return null; // not the run's branch (any more): left alone
        var ahead = ToolRunner.Run(["git", "-C", worktree, "rev-list", "--count", "HEAD", "--not", "--exclude=" + branch, "--branches", "--remotes"], null, TimeoutMs);
        if (!ahead.Ok || !int.TryParse(ahead.Stdout.Trim(), out int commits)) return null;
        return commits == 0;
    }

    /// <summary>git worktree remove (never forced), then the branch; why it couldn't, or null.</summary>
    public static string? Remove(string repo, string worktree, string branch)
    {
        var removed = ToolRunner.Run(WorktreeCommands.RemoveWorktree(repo, worktree), null, TimeoutMs);
        if (!removed.Ok) return Why(removed, "git worktree remove failed");
        var deleted = ToolRunner.Run(WorktreeCommands.DeleteBranch(repo, branch, landedCheckPassed: true), null, TimeoutMs);
        return deleted.Ok ? null : Why(deleted, $"the worktree is gone, but deleting {branch} failed");
    }

    private const string SigningHint =
        "git couldn't sign the commit without asking for your key's passphrase (commit.gpgsign): load the key into ssh-agent or gpg-agent so it can sign unattended";

    /// <summary>A commit that failed because signing needed a passphrase prompt, which nothing can answer here.</summary>
    internal static bool SigningFailed(ToolResult result) =>
        result.Stderr.Contains("ssh_askpass", StringComparison.Ordinal) || result.Stderr.Contains("failed to sign", StringComparison.OrdinalIgnoreCase)
        || result.Stderr.Contains("gpg failed", StringComparison.OrdinalIgnoreCase);

    private static string Why(ToolResult result, string fallback)
    {
        if (result.TimedOut) return $"{fallback} (timed out)";
        if (result.StartError is { } start) return $"{fallback}: {start}";
        string detail = result.Stderr.Trim();
        return detail.Length > 0 ? detail.Split('\n')[0] : fallback;
    }

    /// <summary>
    /// on_change: commits what the run left uncommitted, pushes the branch to origin, and with <paramref name="draftPr"/>
    /// opens a draft pull request with gh in origin's repository. The pull request's URL, "pushed", or why it couldn't.
    /// <paramref name="hooks"/> (on_change_hooks): the repository's commit and push hooks run. Off by default: the agent
    /// just edited this tree, and a hook script, or a file one reads, may be among what it changed; running it would
    /// turn "may edit files" into "may run programs". The hooks of the user's own git configuration (a global
    /// core.hooksPath outside the worktree, <see cref="UserHooksPath"/>) run either way: an agent's edits don't reach
    /// them, and a push guard there is meant to hold for every push.
    /// <paramref name="repo"/>: the automation's repository, in which the run's worktree was made.
    /// </summary>
    public static AutomationPublish Publish(string repo, string worktree, string branch, string title, string body, bool draftPr, bool hooks = false)
    {
        if (WorktreeProblem(repo, worktree) is { } problem) return new AutomationPublish(null, $"not committed: {problem}");
        return Publish(worktree, branch, title, body, draftPr, hooks, hooks ? null : UserHooksPath(worktree));
    }

    /// <summary>
    /// What comes after the worktree was found to be the run's own, with the user's own hooks folder given (null:
    /// none), for tests.
    /// </summary>
    internal static AutomationPublish Publish(string worktree, string branch, string title, string body, bool draftPr, bool hooks, string? ownHooks)
    {
        if (WorktreeLauncher.BranchProblem(branch) is not null) return new AutomationPublish(null, $"{branch} isn't a branch name");
        // The commit runs what the repository's configuration names for one (a signing program, an ssh command for the
        // push), not only what a status would: the same rule decides, and nobody is asked.
        var read = GitTrust.WorkTree(worktree);
        if (read.Blocked is { } blocked) return new AutomationPublish(null, $"not committed: {GitTrust.Explain(blocked)}");
        // The user's own hooks are to run and the repository's are not: git has no way to run the one without the other
        // when the repository's configuration names a hook itself, so then nothing is committed.
        if (!hooks && ownHooks is not null && GitTrust.HookProblem(worktree) is { } hook) return new AutomationPublish(null, $"not committed: {OwnHooksProblem(hook)}");
        if (CommitChanges(worktree, title, hooks, ownHooks, read.Allow) is { } problem) return new AutomationPublish(null, problem);
        // A push from a partial clone may have to fetch an object it left out.
        var push = ToolRunner.Run(PushCommand(worktree, branch, hooks, ownHooks), null, 180_000, git: Allow(hooks, ownHooks) | GitPermissions.LazyFetch);
        if (!push.Ok) return new AutomationPublish(null, Why(push, "git push failed"));
        return draftPr ? OpenPullRequest(worktree, branch, title, body) : new AutomationPublish("pushed", null);
    }

    /// <summary>
    /// Null when <paramref name="worktree"/> still is the worktree git made for the run in <paramref name="repo"/>:
    /// the repository's own <c>git worktree list</c> names the folder, the folder's <c>.git</c> leads to a git
    /// directory under that repository's <c>worktrees</c>, and that one points back at the folder. Else why not. The
    /// <c>.git</c> of a worktree is a file inside it, among the files the agent may edit; everything else asked here
    /// lies in the repository, outside the worktree.
    /// </summary>
    internal static string? WorktreeProblem(string repo, string worktree, Func<string[], ToolResult>? git = null)
    {
        git ??= argv => ToolRunner.Run(argv, null, TimeoutMs);
        string where = FileRefResolver.HomeRelative(worktree);
        string changed = $"{where} is no longer the worktree git made for this run (its .git was changed)";
        try
        {
            string[] inRepo = ["git", "-C", repo, .. GitHardening.GitDir(repo)];
            var shared = git([.. inRepo, "rev-parse", "--git-common-dir"]);
            var listed = git([.. inRepo, "worktree", "list", "--porcelain", "-z"]);
            if (!shared.Ok || !listed.Ok || shared.Stdout.TrimEnd('\r', '\n') is not { Length: > 0 } common) return $"git couldn't list the worktrees of {FileRefResolver.HomeRelative(repo)}";
            common = Real(Path.GetFullPath(common, Path.GetFullPath(repo)));
            string folder = Real(worktree);
            if (!WorktreeList.Parse(listed.Stdout).Exists(entry => SameFolder(Real(entry.Path), folder))) return $"{where} isn't a worktree of {FileRefResolver.HomeRelative(repo)}";
            if (Prompt.GitHead.Find(worktree) is not { } head || !SameFolder(Real(head.Root), folder) || !SameFolder(Real(head.CommonDir), common)) return changed;
            string gitDir = Real(head.GitDir);
            if (SameFolder(gitDir, common)) return null; // the repository's main worktree: its .git is the repository
            if (!SameFolder(Path.GetDirectoryName(gitDir) ?? "", Path.Combine(common, "worktrees"))) return changed;
            // The way back: the git directory names the .git file of the worktree it belongs to.
            if (SmallFile.ReadText(Path.Combine(gitDir, "gitdir")) is not { } back) return changed;
            string dotGit = Path.GetFullPath(back.TrimEnd('\r', '\n'), gitDir);
            return Path.GetFileName(dotGit) == ".git" && SameFolder(Real(Path.GetDirectoryName(dotGit) ?? ""), folder) ? null : changed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return changed;
        }

        static string Real(string path) => Path.TrimEndingDirectorySeparator(Prompt.PromptPaths.RealPath(Path.GetFullPath(path)));
        static bool SameFolder(string a, string b) => string.Equals(a, b, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Commits what the run left uncommitted, when there is something; why it couldn't, or null.</summary>
    private static string? CommitChanges(string worktree, string title, bool hooks, string? ownHooks, GitPermissions read)
    {
        var status = ToolRunner.Run(["git", "-C", worktree, "status", "--porcelain"], null, TimeoutMs, git: read);
        if (!status.Ok) return Why(status, "git status failed");
        if (status.Stdout.Trim().Length == 0) return null;
        var add = ToolRunner.Run(["git", "-C", worktree, "add", "-A"], null, TimeoutMs, git: read);
        if (!add.Ok) return Why(add, "git add failed");
        var commit = ToolRunner.Run(CommitCommand(worktree, title, hooks, ownHooks), null, 120_000, git: Allow(hooks, ownHooks));
        if (commit.Ok) return null;
        return SigningFailed(commit) ? SigningHint : Why(commit, "git commit failed");
    }

    /// <summary>The draft pull request for the pushed <paramref name="branch"/>, in origin's repository: its URL, or why there is none.</summary>
    private static AutomationPublish OpenPullRequest(string worktree, string branch, string title, string body)
    {
        var origin = ToolRunner.Run(["git", "-C", worktree, "config", "--get", "remote.origin.url"], null, TimeoutMs);
        if (!origin.Ok || GhRepository(origin.Stdout) is not { } repository)
            return new AutomationPublish(null, $"pushed {branch}, but origin isn't a repository gh can open a pull request in");
        var pr = ToolRunner.Run(PullRequestCommand(repository, branch, title, body), worktree, 120_000);
        if (!pr.Ok) return new AutomationPublish(null, Why(pr, $"pushed {branch}, but gh pr create failed"));
        string? url = pr.Stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("https://", StringComparison.Ordinal));
        return new AutomationPublish(url ?? "pushed", null);
    }

    /// <summary>
    /// Which hooks on_change's commit and push may run: the repository's with <paramref name="hooks"/>; else the
    /// user's own when they have a hooks folder (<paramref name="ownHooks"/>); else none, of any kind.
    /// </summary>
    internal static GitPermissions Allow(bool hooks, string? ownHooks)
    {
        if (hooks) return GitPermissions.Hooks;
        return ownHooks is null ? GitPermissions.None : GitPermissions.OwnHooks;
    }

    /// <summary>Why on_change can't run the user's own hooks alone (<paramref name="why"/> from <see cref="GitTrust.HookProblem"/>), with what to do about it.</summary>
    internal static string OwnHooksProblem(string why) =>
        why == GitTrust.HookReason
            ? "the repository's configuration names a git hook of its own, which would run beside the hooks of your git configuration; set on_change_hooks = true if the repository's hooks may run"
            : why;

    /// <summary>
    /// The options that decide which hooks on_change's commit and push run. With <paramref name="hooks"/>: none, git
    /// uses the repository's as configured. Without: the user's own hooks folder when there is one
    /// (<paramref name="ownHooks"/>), named explicitly so the repository can't put another in its place (it comes after
    /// the null device <see cref="GitHardening"/> sets, and the later option counts); else no hooks at all.
    /// </summary>
    private static string[] HookOptions(bool hooks, string? ownHooks)
    {
        if (hooks) return [];
        return ownHooks is null ? [] : ["-c", "core.hooksPath=" + ownHooks];
    }

    /// <summary>The commit of on_change. <c>--no-verify</c> only when no hooks run at all: with the user's own hooks it would skip those too.</summary>
    internal static string[] CommitCommand(string worktree, string title, bool hooks, string? ownHooks = null) =>
        hooks || ownHooks is not null
            ? ["git", "-C", worktree, .. HookOptions(hooks, ownHooks), "commit", "-m", title]
            : ["git", "-C", worktree, "commit", "--no-verify", "-m", title];

    /// <summary>The push of on_change: the run's branch to origin, under its own name.</summary>
    internal static string[] PushCommand(string worktree, string branch, bool hooks, string? ownHooks = null) =>
        hooks || ownHooks is not null
            ? ["git", "-C", worktree, .. HookOptions(hooks, ownHooks), "push", "-u", "origin", branch]
            : ["git", "-C", worktree, "push", "--no-verify", "-u", "origin", branch];

    /// <summary>
    /// The hooks folder of the user's own git configuration: <c>core.hooksPath</c> from the global file, else the system
    /// one (asking git, which runs nothing; the repository's own config is not looked at). Only a folder that exists and
    /// lies outside <paramref name="worktree"/> and outside the repository's git directory counts, because that is
    /// where the agent's edits can't have reached; a relative path would be looked up in the worktree, so it doesn't.
    /// </summary>
    internal static string? UserHooksPath(string worktree, Func<string[], ToolResult>? git = null)
    {
        git ??= argv => ToolRunner.Run(argv, null, TimeoutMs);
        foreach (string scope in (ReadOnlySpan<string>)["--global", "--system"])
        {
            var r = git(["git", "-C", worktree, "config", scope, "--includes", "--type=path", "--get", "core.hooksPath"]);
            if (!r.Ok) continue; // not set in this file (exit 1), or unreadable
            return OutsideWorktree(r.Stdout.Trim('\r', '\n'), worktree);
        }
        return null;
    }

    /// <summary><paramref name="hooksPath"/> as a full path when it is an existing folder outside the worktree and its git directories; else null.</summary>
    internal static string? OutsideWorktree(string hooksPath, string worktree)
    {
        try
        {
            if (hooksPath.Length == 0 || !Path.IsPathFullyQualified(hooksPath) || !Directory.Exists(hooksPath)) return null;
            string full = Path.GetFullPath(hooksPath);
            string real = Directory.ResolveLinkTarget(full, returnFinalTarget: true)?.FullName ?? full; // a link must not lead back inside
            var head = Prompt.GitHead.Find(worktree);
            string[] inside = head is null ? [worktree] : [worktree, head.Root, head.GitDir, head.CommonDir];
            bool windows = OperatingSystem.IsWindows();
            string[] folders = [.. inside.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))];
            bool within = ErikTerm.Config.TrustedFolders.Contains(folders, full, windows) || ErikTerm.Config.TrustedFolders.Contains(folders, real, windows);
            return within ? null : full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The draft pull request, in <paramref name="repository"/> by name: left to itself gh picks the base repository
    /// from the remotes, and in a fork's clone that is the project it was forked from.
    /// </summary>
    internal static string[] PullRequestCommand(string repository, string branch, string title, string body) =>
        ["gh", "pr", "create", "--repo", repository, "--draft", "--head", branch, "--title", title, "--body", body];

    /// <summary>
    /// origin's repository as gh's <c>--repo</c> takes it: <c>owner/name</c> on github.com, <c>host/owner/name</c> on a
    /// GitHub Enterprise host; null for a URL that isn't one of the forms a GitHub remote has.
    /// </summary>
    internal static string? GhRepository(string originUrl)
    {
        string url = originUrl.Trim();
        if (GitStatusParser.GitHubSlug(url) is { } slug) return slug;
        string rest;
        #pragma warning disable S5332 // no connection is made: these are the forms a configured remote can take
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        #pragma warning restore S5332
        {
            rest = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
            int at = rest.IndexOf('@'), slash = rest.IndexOf('/');
            if (at >= 0 && at < slash) rest = rest[(at + 1)..]; // user@host/…
        }
        else if (url.IndexOf('@') is var user and > 0 && url.IndexOf(':', user) is var colon and > 0) rest = url[(user + 1)..colon] + "/" + url[(colon + 1)..]; // git@host:owner/name
        else return null;
        rest = rest.TrimEnd('/');
        if (rest.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) rest = rest[..^4];
        string[] parts = rest.Split('/');
        return parts.Length == 3 && parts.All(IsNamePart) && parts[0].Contains('.') ? string.Join('/', parts) : null;

        // Letters, digits, '.', '_' and '-', not starting with '-': nothing gh could take for an option.
        static bool IsNamePart(string s) =>
            s.Length is > 0 and <= 100 && s[0] != '-' && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && s != "." && s != "..";
    }
}
