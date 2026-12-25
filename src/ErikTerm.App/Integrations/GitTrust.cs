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
/// <param name="Filter">
/// The first content filter that isn't a well-known one in its standard form ("nbstripout"), or the first program
/// git-lfs is told to run beside its own ("lfs.extension.NAME"); null: none.
/// </param>
/// <param name="MergeDriver">The first merge driver that is a program; null: none.</param>
/// <param name="Unreadable">git couldn't say where the repository is or list its configuration, so nothing is known about it.</param>
/// <param name="Hook">The first hook the configuration names a command for (<c>hook.NAME.command</c>); null: none.</param>
internal sealed record GitConfigPrograms(string? Filter, string? MergeDriver, bool Unreadable, string? Hook = null)
{
    public static readonly GitConfigPrograms None = new(null, null, false);
}

/// <summary>
/// The decision <see cref="GitHardening"/>'s switches can't make: git runs a repository's content filters
/// (<c>filter.NAME.clean</c>, <c>filter.NAME.smudge</c>, <c>filter.NAME.process</c>) whenever it reads a file again,
/// which <c>git status</c>, <c>git diff</c> and <c>git add</c> do, and its merge drivers (<c>merge.NAME.driver</c>) in
/// <c>git merge-tree</c>. Nothing turns them off, and blanking them would make a repository that uses git-lfs or
/// git-crypt look modified. So before erikterm runs such a command on its own it asks what the repository's own
/// configuration defines (its config and config.worktree with what they include; reading configuration runs nothing).
/// Only well-known filters in their standard form (git-lfs, git-crypt): go on. Anything else: the caller shows the
/// branch only, unless the folder is in <c>git_trusted_folders</c>. The same for what a well-known filter would start
/// in turn (the programs git-lfs takes from <c>lfs.extension.*</c> and its transfer agents), and, with a git that
/// can't switch them off (<see cref="HooksSwitchedOff"/>), for a hook the configuration names. Your own global and
/// system configuration is yours, and isn't looked at.
/// <para>
/// Which configuration that is, git says itself (<see cref="ConfigFiles"/>): erikterm also works out where the
/// repository is (<see cref="GitHead"/>), and if the two ever disagreed, the files read here would be one
/// repository's and the programs git runs another's.
/// </para>
/// </summary>
internal static class GitTrust
{
    /// <summary>Why a repository shows its branch only, for the pill and the dialogs.</summary>
    public const string FilterReason = "custom git filter", UnreadableReason = "git config unreadable", MergeDriverReason = "custom merge driver";
    /// <summary>The repository's own configuration names a hook, and the git in use has no switch that keeps it from running.</summary>
    public const string HookReason = "custom git hook";
    /// <summary>The directory isn't in a work tree at all (a worktree whose folder is gone): nothing to trust, git has nothing to say.</summary>
    public const string NoWorkTreeReason = "not a work tree";

    /// <summary><paramref name="blocked"/> with what the user can do about it, for a dialog or a notification.</summary>
    public static string Explain(string blocked) =>
        blocked == NoWorkTreeReason ? blocked : $"{blocked}; list the folder in git_trusted_folders if the repository is yours";

    private const int ConfigTimeoutMs = 3000;
    private const string Wanted = @"^(filter\..*\.(clean|smudge|process)|merge\..*\.driver|hook\..*\.command|lfs\..*)$";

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

    /// <summary>For the work tree of <paramref name="head"/>, with git started in its top directory: may erikterm's own status, diff or add read its files?</summary>
    public static GitRead WorkTree(GitHead head) => WorkTree(head, Folders(), h => Programs(h, h.Root));

    /// <summary>
    /// For the work tree <paramref name="directory"/> is in, with git started in that directory; a directory that isn't
    /// in one is refused (git would have nothing to say).
    /// </summary>
    public static GitRead WorkTree(string directory) =>
        GitHead.Find(directory) is { } head ? WorkTree(head, Folders(), h => Programs(h, directory)) : new GitRead(NoWorkTreeReason, GitPermissions.None);

    internal static GitRead WorkTree(GitHead head, IReadOnlyList<string> trusted, Func<GitHead, GitConfigPrograms> programs, Func<bool>? hooksSwitchedOff = null)
    {
        // A trusted folder is the user's own: git there may also look inside submodules, with their configuration.
        if (TrustedFolders.Contains(trusted, head.Root, OperatingSystem.IsWindows())) return new GitRead(null, GitPermissions.Submodules);
        var found = programs(head);
        if (found.Unreadable) return new GitRead(UnreadableReason, GitPermissions.None);
        if (found.Filter is not null) return new GitRead(FilterReason, GitPermissions.None);
        // Every command that reads the work tree can fire a hook (git status writes the index back).
        bool hookWouldRun = found.Hook is not null && !(hooksSwitchedOff ?? HooksSwitchedOff)();
        return new GitRead(hookWouldRun ? HookReason : null, GitPermissions.None);
    }

    /// <summary>For <c>git merge-tree</c> in the repository <paramref name="directory"/> is in: null when no merge driver would run, else why not.</summary>
    public static string? MergeProblem(string directory)
    {
        // The main root of a "bare repository plus worktrees" layout has no .git to find: its own config is the one that counts.
        var head = GitHead.Find(directory) ?? (GitHardening.GitDir(directory).Length > 0 ? new GitHead(directory, directory, directory, "", false, 0) : null);
        if (head is null) return null; // no repository git would use from here: merge-tree fails on its own
        if (IsTrusted(head.Root)) return null;
        var found = Programs(head, directory);
        if (found.Unreadable) return UnreadableReason;
        return found.MergeDriver is null ? null : MergeDriverReason;
    }

    /// <summary>
    /// For a git command in <paramref name="directory"/> that is to run the user's own hooks and no others
    /// (<see cref="GitPermissions.OwnHooks"/>): null when the repository's own configuration names no hook, else why
    /// not. A trusted folder is asked too: whose hooks an unattended commit runs is the automation's setting to make.
    /// </summary>
    public static string? HookProblem(string directory)
    {
        if (GitHead.Find(directory) is not { } head) return NoWorkTreeReason;
        var found = Programs(head, directory);
        if (found.Unreadable) return UnreadableReason;
        return found.Hook is null ? null : HookReason;
    }

    /// <summary>0: not asked yet; 1: with this git no hook named in the configuration runs; 2: one could.</summary>
    private static int s_hooksOff;

    /// <summary>
    /// True when the git on PATH runs no hook named in the configuration under <see cref="GitHardening"/>'s options
    /// (<see cref="GitHardening.ConfigHooksStayOff"/>; its version is asked once). git 2.54 has such hooks and no
    /// switch for them: there a repository that names one shows its branch only. A git that didn't answer counts as
    /// that one, and is asked again.
    /// </summary>
    internal static bool HooksSwitchedOff()
    {
        int known = Volatile.Read(ref s_hooksOff);
        if (known != 0) return known == 1;
        var version = ToolRunner.Run(["git", "version"], null, ConfigTimeoutMs);
        if (!version.Ok) return false;
        bool off = GitHardening.ConfigHooksStayOff(version.Stdout);
        Volatile.Write(ref s_hooksOff, off ? 1 : 2);
        return off;
    }

    // ---- What the configuration defines --------------------------------------------------------------------------

    /// <param name="ConfigStamp">The size and time of <paramref name="Files"/> when the answer was read.</param>
    /// <param name="Files">The repository's config and config.worktree, where git said they are.</param>
    /// <param name="Includes">
    /// The configuration includes other files. Which of them apply can depend on the branch
    /// (<c>includeIf "onbranch:…"</c>) and on files that aren't looked at here, so the answer is asked for again each time.
    /// </param>
    private sealed record Known(long ConfigStamp, GitConfigPrograms Found, string[] Files, bool Includes);

    private const int MaxKnown = 256;
    private static readonly ConcurrentDictionary<string, Known> Cache = new(StringComparer.Ordinal);
    private static readonly GitConfigPrograms Unknown = new(null, null, Unreadable: true);

    /// <summary><see cref="Programs(GitHead, string)"/> for git started in the work tree's top directory.</summary>
    public static GitConfigPrograms Programs(GitHead head) => Programs(head, head.Root);

    /// <summary>
    /// What the repository's own configuration defines for a git started in <paramref name="from"/>, kept per
    /// repository until one of its config files changes in size or time. Once per repository git is asked where it
    /// is (<see cref="ConfigFiles"/>); after that most repositories never get as far as git again: their config has no
    /// filter, merge, hook or lfs section and includes nothing, which the file's text shows.
    /// </summary>
    public static GitConfigPrograms Programs(GitHead head, string from) =>
        ToolRunner.ProgramPath("git") is null ? GitConfigPrograms.None : Programs(head, from, RunConfig, RunGit); // no git: nothing can run, and each caller says so itself

    /// <summary>For tests: with <paramref name="config"/> in place of the <c>git config</c> question.</summary>
    internal static GitConfigPrograms Programs(GitHead head, Func<GitHead, bool, ToolResult> config) =>
        Programs(head, head.Root, (_, worktree) => config(head, worktree), RunGit);

    internal static GitConfigPrograms Programs(GitHead head, string from, Func<string, bool, ToolResult> config, Func<string[], ToolResult> git)
    {
        string key = from + "\n" + head.GitDir + "\n" + head.CommonDir;
        string[]? files = null;
        if (Cache.TryGetValue(key, out var known) && known.ConfigStamp == Stamp(known.Files))
        {
            if (!known.Includes) return known.Found;
            files = known.Files;
        }
        files ??= ConfigFiles(head, from, git);
        if (files is null) return Unknown; // not kept: a git that didn't answer this time is asked again
        long stamp = Stamp(files);
        var (programs, includes, answered) = Read(from, files, config);
        if (!answered) return programs;
        if (Cache.Count >= MaxKnown) Cache.Clear();
        Cache[key] = new Known(stamp, programs, files, includes);
        return programs;
    }

    /// <summary>
    /// The repository's config and config.worktree as git itself places them when started in <paramref name="from"/>
    /// (<c>git rev-parse --absolute-git-dir --git-common-dir</c>): the config in the shared directory, config.worktree
    /// in the work tree's own. Null when git doesn't answer, or names another repository than <paramref name="head"/>:
    /// then what erikterm read about the repository isn't what git would use, and nothing is known.
    /// </summary>
    internal static string[]? ConfigFiles(GitHead head, string from, Func<string[], ToolResult> git)
    {
        try
        {
            var r = git(["git", "-C", from, .. GitHardening.GitDir(from), "rev-parse", "--absolute-git-dir", "--git-common-dir"]);
            // Two lines, no more: a path with a line break in it can't be told from two paths.
            if (!r.Ok || Lines(r.Stdout) is not [{ Length: > 0 } gitDir, { Length: > 0 } common] || !Path.IsPathFullyQualified(gitDir)) return null;
            common = Path.GetFullPath(common, Path.GetFullPath(from)); // git names it from the directory it was started in
            if (!SameFolder(gitDir, head.GitDir, git) || !SameFolder(common, head.CommonDir, git)) return null;
            return [Path.Combine(common, "config"), Path.Combine(Path.GetFullPath(gitDir), "config.worktree")];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string[] Lines(string output)
    {
        string[] lines = (output.EndsWith('\n') ? output[..^1] : output).Split('\n');
        if (OperatingSystem.IsWindows()) for (int i = 0; i < lines.Length; i++) lines[i] = lines[i].TrimEnd('\r');
        return lines;
    }

    /// <summary>
    /// True when git's <paramref name="fromGit"/> and erikterm's <paramref name="own"/> are the same folder: as text,
    /// then with links followed (git names a folder by where it really is). Two spellings this process can't bring
    /// together (a short name on Windows) are both put to git, which answers in one form for one folder.
    /// </summary>
    private static bool SameFolder(string fromGit, string own, Func<string[], ToolResult> git)
    {
        if (SamePath(fromGit, own) || SamePath(PromptPaths.RealPath(Path.GetFullPath(fromGit)), PromptPaths.RealPath(Path.GetFullPath(own)))) return true;
        return Canonical(fromGit, git) is { } a && Canonical(own, git) is { } b && SamePath(a, b);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>The git directory <paramref name="gitDir"/> as git names it: one full path per folder, however it was reached.</summary>
    private static string? Canonical(string gitDir, Func<string[], ToolResult> git) =>
        git(["git", "--git-dir=" + gitDir, "rev-parse", "--absolute-git-dir"]) is { Ok: true } r && Lines(r.Stdout) is [{ Length: > 0 } path] && Path.IsPathFullyQualified(path)
            ? path
            : null;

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

    /// <summary>What <paramref name="files"/> define, whether they include other files, and whether git answered (an answer it didn't give isn't kept).</summary>
    private static (GitConfigPrograms Found, bool Includes, bool Answered) Read(string from, string[] files, Func<string, bool, ToolResult> config)
    {
        bool programs = false, includes = false;
        foreach (string file in files)
        {
            var (mayDefine, mayInclude) = Scan(file);
            programs |= mayDefine;
            includes |= mayInclude;
        }
        if (!programs && !includes) return (GitConfigPrograms.None, false, true);
        var found = GitConfigPrograms.None;
        // --worktree only where there is a config.worktree: without one it reads the same file as --local.
        foreach (bool worktree in File.Exists(files[1]) ? new[] { false, true } : [false])
        {
            var r = config(from, worktree);
            if (r.ExitCode == 1 && !r.TimedOut && r.StartError is null) continue; // no such key
            if (!r.Ok) return (Unknown, includes, !r.TimedOut && r.StartError is null);
            found = Merge(found, Parse(r.Stdout));
        }
        return (found, includes, true);
    }

    private static GitConfigPrograms Merge(GitConfigPrograms a, GitConfigPrograms b) =>
        new(a.Filter ?? b.Filter, a.MergeDriver ?? b.MergeDriver, a.Unreadable || b.Unreadable, a.Hook ?? b.Hook);

    /// <summary>
    /// False when the file's text rules a program out: no <c>[filter</c>, <c>[merge</c>, <c>[hook</c> or <c>[lfs</c>
    /// section and no include (which pulls in a file this doesn't see). A file that is there but can't be read this
    /// way (too big, not a regular file) is left to git.
    /// </summary>
    internal static bool MayDefinePrograms(string file) => Scan(file) is not (false, false);

    private static readonly string[] ProgramSections = ["[filter", "[merge", "[hook", "[lfs"];

    /// <summary>Whether the config file's text may define a program (one of <see cref="ProgramSections"/>), and whether it may include another file.</summary>
    private static (bool Programs, bool Includes) Scan(string file)
    {
        if (!Path.Exists(file)) return (false, false);
        if (SmallFile.ReadText(file) is not { } text) return (true, true);
        return (ProgramSections.Any(section => text.Contains(section, StringComparison.OrdinalIgnoreCase)), text.Contains("include", StringComparison.OrdinalIgnoreCase));
    }

    private static ToolResult RunGit(string[] argv) => ToolRunner.Run(argv, null, ConfigTimeoutMs);

    private static ToolResult RunConfig(string from, bool worktree) =>
        ToolRunner.Run(["git", "-C", from, .. GitHardening.GitDir(from), "config", worktree ? "--worktree" : "--local", "--includes", "-z", "--get-regexp", Wanted],
            null, ConfigTimeoutMs);

    /// <summary><c>git config -z --get-regexp</c> output: <c>key LF value NUL</c> per entry (a key without a value has no LF).</summary>
    internal static GitConfigPrograms Parse(string output)
    {
        string? filter = null, driver = null, hook = null;
        foreach (string entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int newline = entry.IndexOf('\n');
            string key = newline < 0 ? entry : entry[..newline], value = newline < 0 ? "" : entry[(newline + 1)..];
            if (key.StartsWith("lfs.", StringComparison.Ordinal))
            {
                if (LfsProgram(key, value) is { } program) filter ??= program;
                continue;
            }
            int dot = key.IndexOf('.'), last = key.LastIndexOf('.');
            if (dot < 0 || last <= dot) continue;
            string name = key[(dot + 1)..last];
            if (key.StartsWith("filter.", StringComparison.Ordinal))
            {
                if (!IsWellKnownFilter(value)) filter ??= name;
            }
            else if (key.StartsWith("merge.", StringComparison.Ordinal))
            {
                if (!IsHarmlessDriver(value)) driver ??= name;
            }
            else if (key.StartsWith("hook.", StringComparison.Ordinal) && value.Trim().Length > 0) hook ??= name;
        }
        return new GitConfigPrograms(filter, driver, false, hook);
    }

    /// <summary>
    /// The setting group of a git-lfs key that names a program for git-lfs to run ("lfs.extension.NAME"), or null for
    /// any other key. git-lfs in its standard form passes as a filter, and then reads these from the same
    /// configuration: an extension's clean and smudge commands, a custom transfer agent's path and arguments, and the
    /// agent that transfers without asking the server (its own <c>lfs-standalone-file</c> is none of the repository's).
    /// git-lfs reads its keys without regard to case.
    /// </summary>
    internal static string? LfsProgram(string key, string value)
    {
        if (value.Trim().Length == 0) return null;
        string lower = key.ToLowerInvariant();
        int last = lower.LastIndexOf('.');
        string setting = lower[(last + 1)..], group = lower[..last];
        if (setting == "standalonetransferagent") return value.Trim() == "lfs-standalone-file" ? null : lower;
        if (group.StartsWith("lfs.extension.", StringComparison.Ordinal)) return setting is "clean" or "smudge" ? group : null;
        if (group.StartsWith("lfs.customtransfer.", StringComparison.Ordinal)) return setting is "path" or "args" ? group : null;
        return null;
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
