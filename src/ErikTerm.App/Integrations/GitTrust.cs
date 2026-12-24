using System.Collections.Concurrent;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.App.Integrations;

/// <summary>
/// Whether erikterm's own git may read a work tree (<see cref="Blocked"/> null), and with what (<see cref="Allow"/>);
/// else why not, in a few words for the place that shows the status.
/// </summary>
internal readonly record struct GitRead(string? Blocked, GitPermissions Allow)
{
    public bool Ok => Blocked is null;
}

/// <summary>The programs a repository's own configuration names for git to run on its files.</summary>
/// <param name="Filter">The first content filter that isn't a well-known one in its standard form ("nbstripout"); null: none.</param>
/// <param name="MergeDriver">The first merge driver that is a program; null: none.</param>
/// <param name="Unreadable">git couldn't list the configuration, so nothing is known about it.</param>
internal sealed record GitConfigPrograms(string? Filter, string? MergeDriver, bool Unreadable)
{
    public static readonly GitConfigPrograms None = new(null, null, false);
}

/// <summary>
/// The decision <see cref="GitHardening"/>'s switches can't make: git runs a repository's content filters
/// (<c>filter.NAME.clean</c>, <c>filter.NAME.process</c>) whenever it reads a file again, which <c>git status</c>,
/// <c>git diff</c> and <c>git add</c> do, and its merge drivers (<c>merge.NAME.driver</c>) in <c>git merge-tree</c>. Nothing
/// turns them off, and blanking them would make a repository that uses git-lfs or git-crypt look modified. So before
/// erikterm runs such a command on its own it asks what the repository's own configuration defines (its config and
/// config.worktree with what they include; reading configuration runs nothing). Only well-known filters in their
/// standard form (git-lfs, git-crypt): go on. Anything else: the caller shows the branch only, unless the folder is in
/// <c>git_trusted_folders</c>. Your own global and system configuration is yours, and isn't looked at.
/// </summary>
internal static class GitTrust
{
    /// <summary>Why a repository shows its branch only, for the pill and the dialogs.</summary>
    public const string FilterReason = "custom git filter", UnreadableReason = "git config unreadable", MergeDriverReason = "custom merge driver";
    /// <summary>The directory isn't in a work tree at all (a worktree whose folder is gone): nothing to trust, git has nothing to say.</summary>
    public const string NoWorkTreeReason = "not a work tree";

    /// <summary><paramref name="blocked"/> with what the user can do about it, for a dialog or a notification.</summary>
    public static string Explain(string blocked) =>
        blocked == NoWorkTreeReason ? blocked : $"{blocked}; list the folder in git_trusted_folders if the repository is yours";

    private const int ConfigTimeoutMs = 3000;
    private const string Wanted = @"^(filter\..*\.(clean|process)|merge\..*\.driver)$";

    private static Func<IReadOnlyList<string>> s_folders = FromConfigFile(SettingsLoader.DefaultPath());

    /// <summary>
    /// Where <c>git_trusted_folders</c> comes from in this process: the config file in its usual place until the main
    /// process sets its loaded settings, or <c>erikterm prompt</c> the file it was given (<see cref="FromConfigFile"/>).
    /// </summary>
    public static Func<IReadOnlyList<string>> Folders
    {
        get => Volatile.Read(ref s_folders);
        set => Volatile.Write(ref s_folders, value);
    }

    public static bool IsTrusted(string root) => TrustedFolders.Contains(Folders(), root, OperatingSystem.IsWindows());

    /// <summary>For the work tree of <paramref name="head"/>: may erikterm's own status, diff or add read its files?</summary>
    public static GitRead WorkTree(GitHead head) => WorkTree(head, Folders(), Programs);

    /// <summary>For the work tree <paramref name="directory"/> is in; a directory that isn't in one is refused (git would have nothing to say).</summary>
    public static GitRead WorkTree(string directory) =>
        GitHead.Find(directory) is { } head ? WorkTree(head) : new GitRead(NoWorkTreeReason, GitPermissions.None);

    internal static GitRead WorkTree(GitHead head, IReadOnlyList<string> trusted, Func<GitHead, GitConfigPrograms> programs)
    {
        // A trusted folder is the user's own: git there may also look inside submodules, with their configuration.
        if (TrustedFolders.Contains(trusted, head.Root, OperatingSystem.IsWindows())) return new GitRead(null, GitPermissions.Submodules);
        var found = programs(head);
        if (found.Unreadable) return new GitRead(UnreadableReason, GitPermissions.None);
        return new GitRead(found.Filter is null ? null : FilterReason, GitPermissions.None);
    }

    /// <summary>For <c>git merge-tree</c> in the repository <paramref name="directory"/> is in: null when no merge driver would run, else why not.</summary>
    public static string? MergeProblem(string directory)
    {
        // The main root of a "bare repository plus worktrees" layout has no .git to find: its own config is the one that counts.
        var head = GitHead.Find(directory) ?? (GitHardening.GitDir(directory).Length > 0 ? new GitHead(directory, directory, directory, "", false, 0) : null);
        if (head is null) return null; // no repository git would use from here: merge-tree fails on its own
        if (IsTrusted(head.Root)) return null;
        var found = Programs(head);
        if (found.Unreadable) return UnreadableReason;
        return found.MergeDriver is null ? null : MergeDriverReason;
    }

    // ---- What the configuration defines --------------------------------------------------------------------------

    private sealed record Known(long ConfigStamp, GitConfigPrograms Found);

    private const int MaxKnown = 256;
    private static readonly ConcurrentDictionary<string, Known> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// What the repository's own configuration defines, kept per repository until one of its config files changes in
    /// size or time. Most repositories never get as far as git: their config has no filter or merge section and
    /// includes nothing, which the file's text shows.
    /// </summary>
    public static GitConfigPrograms Programs(GitHead head) => Programs(head, RunConfig);

    internal static GitConfigPrograms Programs(GitHead head, Func<GitHead, bool, ToolResult> config)
    {
        string[] files = ConfigFiles(head);
        long stamp = Stamp(files);
        string key = head.GitDir + "\n" + head.CommonDir;
        if (Cache.TryGetValue(key, out var known) && known.ConfigStamp == stamp) return known.Found;
        var programs = Read(head, files, config);
        if (Cache.Count >= MaxKnown) Cache.Clear();
        Cache[key] = new Known(stamp, programs);
        return programs;
    }

    /// <summary>The repository's config, and config.worktree where git looks for it: in a linked worktree's own directory, else beside the config.</summary>
    private static string[] ConfigFiles(GitHead head) =>
        head.GitDir == head.CommonDir
            ? [Path.Combine(head.CommonDir, "config"), Path.Combine(head.CommonDir, "config.worktree")]
            : [Path.Combine(head.CommonDir, "config"), Path.Combine(head.GitDir, "config.worktree")];

    private static long Stamp(string[] files)
    {
        long h = 17;
        foreach (string file in files)
        {
            long length = -1, ticks = 0;
            try
            {
                var info = new FileInfo(file);
                if (info.Exists) (length, ticks) = (info.Length, info.LastWriteTimeUtc.Ticks);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* counts as not there */ }
            h = unchecked((h * 31 + length) * 31 + ticks);
        }
        return h;
    }

    private static GitConfigPrograms Read(GitHead head, string[] files, Func<GitHead, bool, ToolResult> config)
    {
        if (!files.Any(MayDefinePrograms)) return GitConfigPrograms.None;
        var found = GitConfigPrograms.None;
        // --worktree only where there is a config.worktree: without one it reads the same file as --local.
        foreach (bool worktree in File.Exists(files[1]) ? new[] { false, true } : [false])
        {
            var r = config(head, worktree);
            if (r.ExitCode == 1 && !r.TimedOut && r.StartError is null) continue; // no such key
            if (!r.Ok) return new GitConfigPrograms(null, null, Unreadable: true);
            found = Merge(found, Parse(r.Stdout));
        }
        return found;
    }

    private static GitConfigPrograms Merge(GitConfigPrograms a, GitConfigPrograms b) =>
        new(a.Filter ?? b.Filter, a.MergeDriver ?? b.MergeDriver, a.Unreadable || b.Unreadable);

    /// <summary>
    /// False when the file's text rules a filter or merge driver out: no <c>[filter</c> or <c>[merge</c> section and
    /// no include (which pulls in a file this doesn't see). A file that is there but can't be read this way (too big,
    /// not a regular file) is left to git.
    /// </summary>
    internal static bool MayDefinePrograms(string file)
    {
        if (!Path.Exists(file)) return false;
        if (SmallFile.ReadText(file) is not { } text) return true;
        return text.Contains("[filter", StringComparison.OrdinalIgnoreCase) || text.Contains("[merge", StringComparison.OrdinalIgnoreCase)
            || text.Contains("include", StringComparison.OrdinalIgnoreCase);
    }

    private static ToolResult RunConfig(GitHead head, bool worktree) =>
        ToolRunner.Run(["git", "-C", head.Root, .. GitHardening.GitDir(head.Root), "config", worktree ? "--worktree" : "--local", "--includes", "-z", "--get-regexp", Wanted],
            null, ConfigTimeoutMs);

    /// <summary><c>git config -z --get-regexp</c> output: <c>key LF value NUL</c> per entry (a key without a value has no LF).</summary>
    internal static GitConfigPrograms Parse(string output)
    {
        string? filter = null, driver = null;
        foreach (string entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int newline = entry.IndexOf('\n');
            string key = newline < 0 ? entry : entry[..newline], value = newline < 0 ? "" : entry[(newline + 1)..];
            int dot = key.IndexOf('.'), last = key.LastIndexOf('.');
            if (dot < 0 || last <= dot) continue;
            string name = key[(dot + 1)..last];
            if (key.StartsWith("filter.", StringComparison.Ordinal))
            {
                if (!IsWellKnownFilter(value)) filter ??= name;
            }
            else if (key.StartsWith("merge.", StringComparison.Ordinal) && !IsHarmlessDriver(value)) driver ??= name;
        }
        return new GitConfigPrograms(filter, driver, false);
    }

    private static readonly string[] LfsCommands =
    [
        "git-lfs clean -- %f", "git-lfs smudge -- %f", "git-lfs filter-process",
        "git-lfs smudge --skip -- %f", "git-lfs filter-process --skip", // git lfs install --skip-smudge
    ];

    /// <summary>
    /// A filter command erikterm lets git run: none at all, git-lfs as <c>git lfs install</c> writes it, or git-crypt
    /// as <c>git-crypt unlock</c> writes it (<c>"git-crypt" clean</c>, with <c>--key-name=NAME</c> for a named key). The
    /// program is a bare name, so it comes from your PATH and never from the repository's folder.
    /// </summary>
    internal static bool IsWellKnownFilter(string command)
    {
        string text = command.Trim();
        if (text.Length == 0 || Array.IndexOf(LfsCommands, text) >= 0) return true;
        const string Crypt = "git-crypt", Quoted = "\"git-crypt\"";
        string rest;
        if (text.StartsWith(Quoted + " ", StringComparison.Ordinal)) rest = text[(Quoted.Length + 1)..];
        else if (text.StartsWith(Crypt + " ", StringComparison.Ordinal)) rest = text[(Crypt.Length + 1)..];
        else return false;
        int space = rest.IndexOf(' ');
        string verb = space < 0 ? rest : rest[..space];
        if (verb is not ("clean" or "smudge" or "diff")) return false;
        if (space < 0) return true;
        const string KeyName = "--key-name=";
        string option = rest[(space + 1)..];
        return option.StartsWith(KeyName, StringComparison.Ordinal) && option.Length > KeyName.Length
            && option.AsSpan(KeyName.Length).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-") < 0;
    }

    /// <summary>No driver, or <c>true</c> (the "keep ours" recipe from git's own documentation).</summary>
    private static bool IsHarmlessDriver(string command) => command.Trim() is "" or "true";

    // ---- git_trusted_folders outside the main process -------------------------------------------------------------

    /// <summary>
    /// <c>git_trusted_folders</c> read from the config file at <paramref name="path"/>, again when the file changed: for
    /// the processes that don't load the whole configuration (<c>erikterm prompt</c>, the prompt service). Only asked
    /// when a repository's answer depends on it.
    /// </summary>
    public static Func<IReadOnlyList<string>> FromConfigFile(string path)
    {
        var gate = new Lock();
        DateTime read = DateTime.MinValue;
        IReadOnlyList<string> folders = [];
        return () =>
        {
            DateTime changed;
            try { changed = File.GetLastWriteTimeUtc(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return []; }
            lock (gate)
            {
                if (changed == read) return folders;
                (folders, read) = (ReadTrustedFolders(path), changed);
                return folders;
            }
        };
    }

    internal static IReadOnlyList<string> ReadTrustedFolders(string path)
    {
        try
        {
            if (SmallFile.ReadText(path) is not { } text || !text.Contains(TrustedFolders.Key, StringComparison.Ordinal)) return [];
            if (!Toml.Parse(text).TryGet(TrustedFolders.Key, out var value, out _) || value is not List<object> entries) return [];
            return [.. entries.OfType<string>().Select(TrustedFolders.Normalize).OfType<string>()];
        }
        catch (TomlException) { return []; }
    }
}
