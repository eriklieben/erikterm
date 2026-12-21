using ErikTerm.App.Integrations;
using ErikTerm.Ui;

namespace ErikTerm.App.Automations;

/// <summary>The git a run's cleanup needs (off the main thread): whether it changed anything, and removing its worktree and branch.</summary>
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
        var status = ToolRunner.Run(["git", "-C", worktree, "status", "--porcelain", "--untracked-files=normal"], null, TimeoutMs);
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
    /// on_change: commits what the run left uncommitted (your commit hooks run), pushes the branch to origin, and with
    /// <paramref name="draftPr"/> opens a draft pull request with gh. The pull request's URL, "pushed", or why it couldn't.
    /// </summary>
    public static AutomationPublish Publish(string worktree, string branch, string title, string body, bool draftPr)
    {
        if (WorktreeLauncher.BranchProblem(branch) is not null) return new AutomationPublish(null, $"{branch} isn't a branch name");
        var status = ToolRunner.Run(["git", "-C", worktree, "status", "--porcelain"], null, TimeoutMs);
        if (!status.Ok) return new AutomationPublish(null, Why(status, "git status failed"));
        if (status.Stdout.Trim().Length > 0)
        {
            var add = ToolRunner.Run(["git", "-C", worktree, "add", "-A"], null, TimeoutMs);
            if (!add.Ok) return new AutomationPublish(null, Why(add, "git add failed"));
            var commit = ToolRunner.Run(["git", "-C", worktree, "commit", "-m", title], null, 120_000);
            if (!commit.Ok) return new AutomationPublish(null, SigningFailed(commit) ? SigningHint : Why(commit, "git commit failed"));
        }
        var push = ToolRunner.Run(["git", "-C", worktree, "push", "-u", "origin", branch], null, 180_000);
        if (!push.Ok) return new AutomationPublish(null, Why(push, "git push failed"));
        if (!draftPr) return new AutomationPublish("pushed", null);
        var pr = ToolRunner.Run(["gh", "pr", "create", "--draft", "--head", branch, "--title", title, "--body", body], worktree, 120_000);
        if (!pr.Ok) return new AutomationPublish(null, Why(pr, $"pushed {branch}, but gh pr create failed"));
        string? url = pr.Stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("https://", StringComparison.Ordinal));
        return new AutomationPublish(url ?? "pushed", null);
    }
}
