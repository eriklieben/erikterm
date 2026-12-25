using System.Collections.Concurrent;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.App.Integrations;

/// <summary>How a repository stands with erikterm's own git.</summary>
internal enum GitTrustKind
{
    /// <summary>Its own configuration holds only settings known to be harmless (<see cref="GitConfigAllowList"/>).</summary>
    Plain,
    /// <summary>It is in a folder of <c>git_trusted_folders</c>.</summary>
    Folder,
    /// <summary>The user answered the question with "trust".</summary>
    Answered,
    /// <summary>The user ran git there themselves (<c>git_trust_after_command</c>).</summary>
    Used,
    /// <summary>Its configuration is not plain and nobody has answered yet: the branch only, and the question.</summary>
    Asks,
    /// <summary>The user answered "keep branch only".</summary>
    Declined,
    /// <summary>Nothing is known about its configuration (git didn't say where the repository is, or couldn't read it).</summary>
    Unknown,
}

/// <summary>
/// A repository's standing, for the places that show or change it (the question on the info bar, the pill's menu,
/// the palette).
/// </summary>
/// <param name="Repository">What its answer is kept under (<see cref="GitTrustStore.Key"/>); null when that isn't known.</param>
/// <param name="Settings">The settings of its own configuration that are not on the allow-list, in the files' order.</param>
internal sealed record GitTrustState(GitTrustKind Kind, string? Repository, IReadOnlyList<GitSetting> Settings)
{
    public static readonly GitTrustState Unknown = new(GitTrustKind.Unknown, null, []);
    public static readonly GitTrustState Folder = new(GitTrustKind.Folder, null, []);
}

/// <summary>
/// Whether erikterm's own git may read a work tree (<see cref="Blocked"/> null), and with what (<see cref="Allow"/>);
/// else why not, in a few words for the place that shows the status.
/// </summary>
internal readonly record struct GitRead(string? Blocked, GitPermissions Allow, GitTrustState? Trust = null)
{
    public bool Ok => Blocked is null;
}

/// <summary>What a repository's own configuration holds, as far as the trust decision goes.</summary>
/// <param name="NotPlain">The settings that are not on the allow-list.</param>
/// <param name="Unreadable">git couldn't say where the repository is or list its configuration, so nothing is known about it.</param>
/// <param name="Hook">The first hook the configuration names a command for (<c>hook.NAME.command</c>); null: none.</param>
/// <param name="Repository">The repository the configuration is of (<see cref="GitTrustStore.Key"/> of the shared git directory, as git named it).</param>
internal sealed record GitConfigFindings(IReadOnlyList<GitSetting> NotPlain, bool Unreadable, string? Hook = null, string? Repository = null)
{
    public static readonly GitConfigFindings None = new([], false);
    public static readonly GitConfigFindings Unknown = new([], Unreadable: true);
}

/// <summary><c>git_trusted_folders</c> and <c>git_trust_after_command</c> as a config file gives them.</summary>
internal sealed record GitTrustFileSettings(IReadOnlyList<string> Folders, bool AfterCommand)
{
    public static readonly GitTrustFileSettings Defaults = new([], true);
}

/// <summary>What the trust decision is made from; the process's own (<see cref="GitTrust.Current"/>), or a test's.</summary>
/// <param name="Folders"><c>git_trusted_folders</c>.</param>
/// <param name="AfterCommand"><c>git_trust_after_command</c>: a repository the user ran git in counts as trusted.</param>
/// <param name="Findings">What the repository's own configuration holds, for a git started in the given folder.</param>
internal sealed record GitTrustSources(IReadOnlyList<string> Folders, bool AfterCommand, GitTrustStore Store, Func<GitHead, string, GitConfigFindings> Findings);

/// <summary>
/// The decision <see cref="GitHardening"/>'s switches can't make. git runs programs that a repository's own
/// configuration names: content filters whenever it reads a file again (which <c>git status</c>, <c>git diff</c> and
/// <c>git add</c> do), merge drivers in <c>git merge-tree</c>, a signing program in a commit, and more with every
/// release. Most can't be switched off, and blanking them would make a repository that uses git-lfs look modified. So
/// before erikterm runs such a command on its own it reads what the repository's own configuration holds (its config
/// and config.worktree; your global and system configuration is yours, and isn't looked at):
/// <list type="bullet">
/// <item>Only settings known to be harmless (<see cref="GitConfigAllowList"/>): go on, with nothing asked.</item>
/// <item>Anything else: the caller shows the branch only, and the window asks once whether to trust the repository
/// (WindowFeatures/WindowGitTrust.cs). Trusted are a folder under <c>git_trusted_folders</c>, a repository the user
/// said yes for, and one they ran git in themselves (<c>git_trust_after_command</c>); the last two are kept in
/// <see cref="GitTrustStore"/>.</item>
/// </list>
/// <para>
/// Which configuration that is, git says itself (<see cref="ConfigFiles"/>): erikterm also works out where the
/// repository is (<see cref="GitHead"/>), and if the two ever disagreed, the files read here would be one
/// repository's and the programs git runs another's.
/// </para>
/// </summary>
internal static class GitTrust
{
    /// <summary>Why a repository shows its branch only, for the pill and the dialogs.</summary>
    public const string UntrustedReason = "git configuration not trusted", UnreadableReason = "git config unreadable";
    /// <summary>The repository's own configuration names a hook, where the user's own hooks are to run and no others.</summary>
    public const string HookReason = "custom git hook";
    /// <summary>The directory isn't in a work tree at all (a worktree whose folder is gone): nothing to trust, git has nothing to say.</summary>
    public const string NoWorkTreeReason = "not a work tree";

    /// <summary>The setting that trusts a repository the user ran git in themselves; on unless the config file turns it off.</summary>
    public const string AfterCommandKey = "git_trust_after_command";

    /// <summary><paramref name="blocked"/> with what the user can do about it, for a dialog or a notification.</summary>
    public static string Explain(string blocked) => blocked switch
    {
        NoWorkTreeReason => blocked,
        UntrustedReason => $"{blocked}; trust the repository from the command palette (Git: Trust This Repository) or list its folder in git_trusted_folders",
        _ => $"{blocked}; list the folder in git_trusted_folders if the repository is yours",
    };

    private const int ConfigTimeoutMs = 3000;

    private static readonly Func<GitTrustFileSettings> s_usualFile = FromConfigFile(SettingsLoader.DefaultPath());
    private static Func<IReadOnlyList<string>> s_folders = () => s_usualFile().Folders;
    private static Func<bool> s_afterCommand = () => s_usualFile().AfterCommand;

    /// <summary>
    /// Where <c>git_trusted_folders</c> comes from in this process: the config file in its usual place until the main
    /// process sets its loaded settings, or <c>erikterm prompt</c> the file it was given (<see cref="UseConfigFile"/>).
    /// </summary>
    public static Func<IReadOnlyList<string>> Folders
    {
        get => Volatile.Read(ref s_folders);
        set => Volatile.Write(ref s_folders, value);
    }

    /// <summary>Where <c>git_trust_after_command</c> comes from in this process, as <see cref="Folders"/>.</summary>
    public static Func<bool> AfterCommand
    {
        get => Volatile.Read(ref s_afterCommand);
        set => Volatile.Write(ref s_afterCommand, value);
    }

    /// <summary>
    /// Both settings from the config file at <paramref name="path"/>, read again when the file changed: for the
    /// processes that don't load the whole configuration (<c>erikterm prompt</c>, the prompt service).
    /// </summary>
    public static void UseConfigFile(string path)
    {
        var read = FromConfigFile(path);
        Folders = () => read().Folders;
        AfterCommand = () => read().AfterCommand;
    }

    /// <summary>What this process decides from.</summary>
    public static GitTrustSources Current => new(Folders(), AfterCommand(), GitTrustStore.Default, Findings);

    /// <summary>For the work tree of <paramref name="head"/>, with git started in its top directory: may erikterm's own status, diff or add read its files?</summary>
    public static GitRead WorkTree(GitHead head) => WorkTree(head, head.Root, Current);

    /// <summary>
    /// For the work tree <paramref name="directory"/> is in, with git started in that directory; a directory that isn't
    /// in one is refused (git would have nothing to say).
    /// </summary>
    public static GitRead WorkTree(string directory) =>
        GitHead.Find(directory) is { } head ? WorkTree(head, directory, Current) : new GitRead(NoWorkTreeReason, GitPermissions.None, GitTrustState.Unknown);

    internal static GitRead WorkTree(GitHead head, string from, GitTrustSources sources)
    {
        // A trusted folder is the user's own: git there may also look inside submodules, with their configuration.
        if (TrustedFolders.Contains(sources.Folders, head.Root, OperatingSystem.IsWindows())) return new GitRead(null, GitPermissions.Submodules, GitTrustState.Folder);
        var found = sources.Findings(head, from);
        if (found.Unreadable) return new GitRead(UnreadableReason, GitPermissions.None, GitTrustState.Unknown);
        if (found.NotPlain.Count == 0) return new GitRead(null, GitPermissions.None, new GitTrustState(GitTrustKind.Plain, found.Repository, []));
        // Only now the answers: an ordinary repository never gets as far as their file.
        var kind = (found.Repository is { } repository ? sources.Store.Lookup(repository) : null) switch
        {
            GitTrustAnswer.Trusted => GitTrustKind.Answered,
            GitTrustAnswer.Used when sources.AfterCommand => GitTrustKind.Used,
            GitTrustAnswer.Declined => GitTrustKind.Declined,
            _ => GitTrustKind.Asks,
        };
        bool trusted = kind is GitTrustKind.Answered or GitTrustKind.Used;
        return new GitRead(trusted ? null : UntrustedReason, GitPermissions.None, new GitTrustState(kind, found.Repository, found.NotPlain));
    }

    /// <summary>
    /// For <c>git merge-tree</c> in the repository <paramref name="directory"/> is in, which runs its merge drivers:
    /// null when its configuration is plain or trusted, else why not.
    /// </summary>
    public static string? MergeProblem(string directory)
    {
        // The main root of a "bare repository plus worktrees" layout has no .git to find: its own config is the one that counts.
        var head = GitHead.Find(directory) ?? (GitHardening.GitDir(directory).Length > 0 ? new GitHead(directory, directory, directory, "", false, 0) : null);
        if (head is null) return null; // no repository git would use from here: merge-tree fails on its own
        return WorkTree(head, directory, Current).Blocked;
    }

    /// <summary>
    /// For a git command in <paramref name="directory"/> that is to run the user's own hooks and no others
    /// (<see cref="GitPermissions.OwnHooks"/>): null when the repository's own configuration names no hook, else why
    /// not. A trusted repository is asked too: whose hooks an unattended commit runs is the automation's setting to make.
    /// </summary>
    public static string? HookProblem(string directory)
    {
        if (GitHead.Find(directory) is not { } head) return NoWorkTreeReason;
        var found = Findings(head, directory);
        if (found.Unreadable) return UnreadableReason;
        return found.Hook is null ? null : HookReason;
    }

    /// <summary>
    /// The repository <paramref name="directory"/> is in, as its answer is kept (<see cref="GitTrustStore.Key"/>), once
    /// git has confirmed that it is the one git itself uses from there; null when there is none or git says otherwise.
    /// Starts git: call it off the UI thread.
    /// </summary>
    public static string? Repository(string directory) => GitHead.Find(directory) is { } head ? Findings(head, directory).Repository : null;

    // ---- What the configuration holds ----------------------------------------------------------------------------

    /// <param name="Bytes">The bytes of <paramref name="Files"/> when the answer was read (null: no such file).</param>
    /// <param name="Files">The repository's config and config.worktree, where git said they are.</param>
    private sealed record Known(byte[]?[] Bytes, GitConfigFindings Found, string[] Files);

    private const int MaxKnown = 256;
    private static readonly ConcurrentDictionary<string, Known> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// What the repository's own configuration holds for a git started in <paramref name="from"/>, kept per repository
    /// while its two config files read the same, byte for byte. Once per repository git is asked where it is
    /// (<see cref="ConfigFiles"/>); after that most repositories never get as far as git again: their config is in the
    /// plain form <see cref="GitConfigText"/> reads.
    /// </summary>
    public static GitConfigFindings Findings(GitHead head, string from) =>
        ToolRunner.ProgramPath("git") is null ? GitConfigFindings.None : Findings(head, from, RunList, RunGit); // no git: nothing can run, and each caller says so itself

    /// <param name="list">Lists one config file's settings (<c>git config --file FILE --list -z</c>), for a file this process doesn't read itself.</param>
    /// <param name="git">Runs git, for the question where the repository is.</param>
    internal static GitConfigFindings Findings(GitHead head, string from, Func<string, ToolResult> list, Func<string[], ToolResult> git)
    {
        string key = from + "\n" + head.GitDir + "\n" + head.CommonDir;
        if (Cache.TryGetValue(key, out var known) && Contents(known.Files) is { } now && Same(now, known.Bytes)) return known.Found;
        if (ConfigFiles(head, from, git) is not { } files) return GitConfigFindings.Unknown; // not kept: a git that didn't answer this time is asked again
        var contents = Contents(files);
        var (found, keep) = Read(head, files, contents, list);
        // Kept only when the files still read as they did: an answer git gave about a file that changed meanwhile isn't about these bytes.
        if (!keep || contents is null || Contents(files) is not { } after || !Same(after, contents)) return found;
        if (Cache.Count >= MaxKnown) Cache.Clear();
        Cache[key] = new Known(contents, found, files);
        return found;
    }

    /// <summary>
    /// The bytes of each of <paramref name="files"/> (null for one that isn't there); null when one is there and can't
    /// be read this way (too big, not a regular file), which is then left to git each time.
    /// </summary>
    private static byte[]?[]? Contents(string[] files)
    {
        var contents = new byte[]?[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            contents[i] = SmallFile.ReadBytes(files[i]);
            if (contents[i] is null && Path.Exists(files[i])) return null;
        }
        return contents;
    }

    private static bool Same(byte[]?[] a, byte[]?[] b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            if ((a[i] is null) != (b[i] is null)) return false;
            if (a[i] is { } bytes && !bytes.AsSpan().SequenceEqual(b[i])) return false;
        }
        return true;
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

    /// <summary>
    /// What <paramref name="files"/> hold, and whether the answer may be kept (one git didn't give in time isn't). A
    /// file in the plain form is read here; any other is listed by git, which reads it as it will when it runs.
    /// </summary>
    private static (GitConfigFindings Found, bool Keep) Read(GitHead head, string[] files, byte[]?[]? contents, Func<string, ToolResult> list)
    {
        var notPlain = new List<GitSetting>();
        string? hook = null;
        for (int i = 0; i < files.Length; i++)
        {
            byte[]? bytes = contents?[i];
            if (bytes is null && !Path.Exists(files[i])) continue;
            if (SettingsOf(files[i], bytes, list, out bool answered) is not { } settings) return (GitConfigFindings.Unknown, answered);
            foreach (var setting in settings)
            {
                hook ??= HookNamed(setting);
                if (!GitConfigAllowList.IsPlain(setting, path => IsWorkTreeOf(head, path))) notPlain.Add(setting);
            }
        }
        return (new GitConfigFindings(notPlain, false, hook, GitTrustStore.Key(Path.GetDirectoryName(files[0])!)), true);
    }

    /// <summary>
    /// One config file's settings: read here from <paramref name="bytes"/> when the file is in the plain form, else
    /// listed by git. Null when git couldn't list them; <paramref name="answered"/> then says whether it answered at all.
    /// </summary>
    private static List<GitSetting>? SettingsOf(string file, byte[]? bytes, Func<string, ToolResult> list, out bool answered)
    {
        answered = true;
        if (bytes is not null && GitConfigText.Parse(bytes) is { } read) return read;
        var listed = list(file);
        if (listed.Ok) return Listed(listed.Stdout);
        answered = !listed.TimedOut && listed.StartError is null;
        return null;
    }

    /// <summary>The name of the hook <paramref name="setting"/> gives a command to (<c>hook.NAME.command</c>); null for any other setting.</summary>
    private static string? HookNamed(GitSetting setting) =>
        setting is { Section: "hook", Variable: "command", Subsection: { } name } && setting.Value.Trim().Length > 0 ? name : null;

    /// <summary><c>git config --list -z</c> output: <c>key LF value NUL</c> per setting (a key without a value has no LF).</summary>
    internal static List<GitSetting> Listed(string output)
    {
        var settings = new List<GitSetting>();
        foreach (string entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // A key git printed that has no section or no variable can't be judged: it counts as a setting that isn't plain.
            settings.Add(GitSetting.FromListEntry(entry) ?? new GitSetting("", null, entry, ""));
        }
        return settings;
    }

    /// <summary>
    /// True when <paramref name="path"/>, as <c>core.worktree</c> gives it (relative to the git directory), is the
    /// folder <paramref name="head"/> was found from: what a submodule's git directory says about its own checkout.
    /// Any other folder would have git read, and stage, files that aren't the repository's.
    /// </summary>
    private static bool IsWorkTreeOf(GitHead head, string path)
    {
        try
        {
            if (path.Length == 0) return false;
            return SamePath(PromptPaths.RealPath(Path.GetFullPath(path, Path.GetFullPath(head.GitDir))), PromptPaths.RealPath(Path.GetFullPath(head.Root)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static ToolResult RunGit(string[] argv) => ToolRunner.Run(argv, null, ConfigTimeoutMs);

    /// <summary>The settings of one file and no other: nothing it includes, and not the repository's or the user's configuration around it.</summary>
    private static ToolResult RunList(string file) =>
        ToolRunner.Run(["git", "config", "--file", file, "--no-includes", "--list", "-z"], null, ConfigTimeoutMs);

    // ---- The settings outside the main process --------------------------------------------------------------------

    /// <summary>
    /// The two settings read from the config file at <paramref name="path"/>, again when the file changed. Only asked
    /// when a repository's answer depends on them.
    /// </summary>
    public static Func<GitTrustFileSettings> FromConfigFile(string path)
    {
        var gate = new Lock();
        DateTime read = DateTime.MinValue;
        var settings = GitTrustFileSettings.Defaults;
        return () =>
        {
            DateTime changed;
            try { changed = File.GetLastWriteTimeUtc(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return GitTrustFileSettings.Defaults; }
            lock (gate)
            {
                if (changed == read) return settings;
                (settings, read) = (ReadSettings(path), changed);
                return settings;
            }
        };
    }

    internal static GitTrustFileSettings ReadSettings(string path)
    {
        try
        {
            if (SmallFile.ReadText(path) is not { } text) return GitTrustFileSettings.Defaults;
            bool folders = text.Contains(TrustedFolders.Key, StringComparison.Ordinal), afterCommand = text.Contains(AfterCommandKey, StringComparison.Ordinal);
            if (!folders && !afterCommand) return GitTrustFileSettings.Defaults;
            var toml = Toml.Parse(text);
            IReadOnlyList<string> trusted = toml.TryGet(TrustedFolders.Key, out var value, out _) && value is List<object> entries
                ? [.. entries.OfType<string>().Select(TrustedFolders.Normalize).OfType<string>()]
                : [];
            return new GitTrustFileSettings(trusted, !toml.TryGet(AfterCommandKey, out var flag, out _) || flag is not false);
        }
        catch (TomlException) { return GitTrustFileSettings.Defaults; }
    }

    internal static IReadOnlyList<string> ReadTrustedFolders(string path) => ReadSettings(path).Folders;
}
