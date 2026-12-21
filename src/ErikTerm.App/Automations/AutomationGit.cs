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

    private static string Why(ToolResult result, string fallback)
    {
        if (result.TimedOut) return $"{fallback} (timed out)";
        if (result.StartError is { } start) return $"{fallback}: {start}";
        string detail = result.Stderr.Trim();
        return detail.Length > 0 ? detail.Split('\n')[0] : fallback;
    }
}
