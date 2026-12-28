using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The untracked files of a big work tree, counted by a git of their own. <c>git status</c> first looks whether the
/// tracked files changed and then walks all folders for untracked ones; both take long with many files, and neither
/// needs the other. So where somebody waits, <c>git status --untracked-files=no</c> runs beside <c>git ls-files
/// --others</c>, whose options make it walk the folders exactly as status does: git's own ignore rules, an untracked
/// folder as one entry, empty folders left out.
/// <para>
/// Only when that gives the same answer sooner (<see cref="MayCountApart"/>): not when the configuration says which
/// untracked files status shows, nor when the index keeps a cache of them, which only status uses.
/// </para>
/// </summary>
internal static class GitUntracked
{
    /// <summary>
    /// An index of this size (some 5,000 files) or more makes a repository big: below it git status is done within
    /// milliseconds, and another process costs more than it saves.
    /// </summary>
    internal const long BigIndexBytes = 512 * 1024;

    /// <summary>The biggest index looked through for git's cache of untracked files; past it status counts them itself.</summary>
    private const int MaxIndexBytes = 32 << 20;

    /// <summary>The settings that say which untracked files status shows, or that it keeps a cache of them.</summary>
    private const string Settings = @"^(status\.showuntrackedfiles|core\.untrackedcache|feature\.manyfiles)$";

    /// <summary>Whether git has many files to look at here, by the size of its index.</summary>
    internal static bool IsBig(GitHead head, long bigIndex = BigIndexBytes)
    {
        try
        {
            var index = new FileInfo(IndexOf(head));
            return index.Exists && index.Length >= bigIndex;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string IndexOf(GitHead head) => Path.Combine(head.GitDir, "index");

    /// <summary>
    /// Whether counting the untracked files apart gives what status would say, and sooner. Reads git's configuration
    /// (<c>git config</c>) and the index, nothing of the work tree, so it needs no trust in the repository.
    /// </summary>
    internal static bool MayCountApart(GitHead head, int timeoutMs) => NothingConfigured(head, timeoutMs) && !KeepsCache(head);

    /// <summary>None of <see cref="Settings"/> is set, in any of git's configuration files: git says so with exit status 1.</summary>
    private static bool NothingConfigured(GitHead head, int timeoutMs)
    {
        var r = ToolRunner.Run(["git", "-C", head.Root, "config", "--get-regexp", Settings], null, timeoutMs);
        return r is { ExitCode: 1, TimedOut: false, StartError: null } && r.Stdout.Length == 0;
    }

    /// <summary>The index has git's cache of untracked files (its <c>UNTR</c> part), or can't be read to see.</summary>
    private static bool KeepsCache(GitHead head) =>
        SmallFile.ReadBytes(IndexOf(head), MaxIndexBytes) is not { } index || index.AsSpan().IndexOf("UNTR"u8) >= 0;

    /// <summary>How many untracked entries <c>git status</c> would list; null when git failed or ran out of time.</summary>
    internal static int? Count(GitHead head, int timeoutMs, GitPermissions allow)
    {
        var r = ToolRunner.Run(["git", "-C", head.Root, "ls-files", "-z", "--others", "--exclude-standard", "--directory", "--no-empty-directory"],
            null, timeoutMs, optionalLocks: true, git: allow);
        return r.Ok ? r.Stdout.AsSpan().Count('\0') : null;
    }
}
