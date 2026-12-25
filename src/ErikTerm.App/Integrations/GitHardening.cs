namespace ErikTerm.App.Integrations;

/// <summary>
/// What a git that erikterm starts may do on top of reading: by default nothing a repository's own configuration names
/// runs. A call site asks for more only where the user asked for the command, and says why there.
/// </summary>
[Flags]
internal enum GitPermissions
{
    /// <summary>For every git erikterm runs to look at a repository (status, diff, rev-parse, log): no hook, no fetch, no look inside submodules.</summary>
    None = 0,
    /// <summary>The repository's hooks run (post-checkout, pre-commit, pre-push): tools such as git-lfs and husky rely on them.</summary>
    Hooks = 1,
    /// <summary>A partial clone's missing objects are fetched when the command needs them (a checkout does).</summary>
    LazyFetch = 2,
    /// <summary>
    /// status and diff look inside submodules, which runs git there with the submodule's own configuration: only for a
    /// folder the user trusts (<see cref="GitTrust"/>).
    /// </summary>
    Submodules = 4,
    /// <summary>
    /// The hooks of the user's own git configuration run, and no others: the call site names their hooks folder itself
    /// and has made sure the repository's configuration names no hook of its own (<see cref="GitTrust.HookProblem"/>).
    /// For the commit and push of an automation's on_change, where a push guard of the user's is meant to hold.
    /// </summary>
    OwnHooks = 8,
    /// <summary>A command the user asked for in their own repository (a new worktree, a checkout, a fetch): as if they had typed it.</summary>
    UserAsked = Hooks | LazyFetch | Submodules,
}

/// <summary>
/// The options and environment of every git erikterm starts on its own (<see cref="ToolRunner"/> and
/// <see cref="Compare.GitTool"/> add them, so no call site can leave them out). erikterm runs git in folders it didn't
/// choose: the directory of a pane, a worktree an agent just edited. A repository's configuration can name programs
/// for git to run, and a folder inside a clone can itself be a repository with a configuration of its own. So:
/// <list type="bullet">
/// <item><c>safe.bareRepository=explicit</c>: a folder that only looks like a git directory isn't taken for the repository.</item>
/// <item><c>core.fsmonitor=</c>: no file system monitor program.</item>
/// <item><c>core.hooksPath</c> at the null device: no hooks from a hooks folder (git status writing the index back would run post-index-change).</item>
/// <item><c>hook.EVENT.enabled=false</c> for every hook event: no hooks named in the configuration either, which the
/// hooks folder has no say over. git knows this switch from 2.55; a git before that ignores it, and where such a git
/// has hooks in its configuration (2.54, <see cref="ConfigHooksStayOff"/>) <see cref="GitTrust"/> shows the branch only instead.</item>
/// <item><c>log.showSignature=false</c>: git log doesn't start the configured signature checker.</item>
/// <item><c>merge.renormalize=false</c>: a merge (git merge-tree) doesn't pass the files through the content filters.</item>
/// <item><c>diff.ignoreSubmodules=dirty</c>, and <c>--ignore-submodules=dirty</c> as an argument of status and diff
/// (a submodule's own <c>ignore</c> setting outranks the first, not the second): git isn't run inside submodules.</item>
/// <item><c>GIT_NO_LAZY_FETCH=1</c>: an object missing from a partial clone isn't fetched (which runs the remote's programs).</item>
/// </list>
/// Content filters have no such switch: <see cref="GitTrust"/> decides whether git may read the work tree at all.
/// </summary>
internal static class GitHardening
{
    private const string Config = "-c";

    /// <summary>True when <paramref name="program"/> (argv[0], a name or a path) is git.</summary>
    public static bool IsGit(string program)
    {
        var name = program.AsSpan();
        int slash = name.LastIndexOfAny('/', '\\');
        if (slash >= 0) name = name[(slash + 1)..];
        return name.Equals("git", StringComparison.Ordinal) || name.Equals("git.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Every hook event git has (githooks(5) of git 2.98). All of them, not only the ones today's commands fire: the
    /// list then doesn't depend on which command a call site runs.
    /// </summary>
    internal static readonly string[] HookEvents =
    [
        "applypatch-msg", "pre-applypatch", "post-applypatch", "pre-commit", "pre-merge-commit", "prepare-commit-msg", "commit-msg", "post-commit",
        "pre-rebase", "post-checkout", "post-merge", "pre-push", "pre-receive", "update", "proc-receive", "post-receive", "post-update",
        "reference-transaction", "receive-report", "push-to-checkout", "pre-auto-gc", "post-rewrite", "sendemail-validate", "fsmonitor-watchman",
        "p4-changelist", "p4-prepare-changelist", "p4-post-changelist", "p4-pre-submit", "post-index-change",
    ];

    /// <summary>The <c>-c</c> options that go right after <c>git</c>, before anything the call site passes (a later <c>-c</c> of its own still counts).</summary>
    public static List<string> Options(GitPermissions allow, bool windows) => Options(allow, HooksPath(windows, windows ? s_ownEmptyFolder.Value : null));

    /// <summary><see cref="Options(GitPermissions, bool)"/> with the value of <c>core.hooksPath</c> for "no hooks folder" given.</summary>
    internal static List<string> Options(GitPermissions allow, string noHooksPath)
    {
        var options = new List<string>(76) { Config, "safe.bareRepository=explicit", Config, "core.fsmonitor=", Config, "log.showSignature=false" };
        if (!allow.HasFlag(GitPermissions.Hooks))
        {
            options.Add(Config);
            options.Add("core.hooksPath=" + noHooksPath);
            options.Add(Config);
            options.Add("merge.renormalize=false");
            if (!allow.HasFlag(GitPermissions.OwnHooks))
                foreach (string hookEvent in HookEvents) { options.Add(Config); options.Add($"hook.{hookEvent}.enabled=false"); }
        }
        if (!allow.HasFlag(GitPermissions.Submodules)) { options.Add(Config); options.Add("diff.ignoreSubmodules=dirty"); }
        return options;
    }

    /// <summary>
    /// What <c>core.hooksPath</c> is set to so that git finds no hooks folder. The null device where it has a full
    /// path. On Windows <c>NUL</c> has none (git would take it for a folder of that name in the work tree), so there it
    /// is an empty folder of erikterm's own (<paramref name="ownEmptyFolder"/>), and <c>NUL</c> only when there is none.
    /// </summary>
    internal static string HooksPath(bool windows, string? ownEmptyFolder)
    {
        if (!windows) return "/dev/null";
        return ownEmptyFolder ?? "NUL";
    }

    private static readonly Lazy<string?> s_ownEmptyFolder = new(() => OperatingSystem.IsWindows() ? OwnEmptyFolder(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData)) : null);

    /// <summary>
    /// <c>erikterm\no-git-hooks</c> under <paramref name="localData"/> (the user's own application data folder), made
    /// when it isn't there; null when that isn't a full path, the folder can't be made or something is in it.
    /// </summary>
    internal static string? OwnEmptyFolder(string localData)
    {
        try
        {
            if (!Path.IsPathFullyQualified(localData)) return null;
            string folder = Path.Combine(localData, "erikterm", "no-git-hooks");
            Directory.CreateDirectory(folder);
            return Directory.EnumerateFileSystemEntries(folder).Any() ? null : folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary><paramref name="argv"/> (git first) with <see cref="Options(GitPermissions, bool)"/> after the program, and its arguments as <see cref="Arguments"/> gives them.</summary>
    public static List<string> Argv(IReadOnlyList<string> argv, GitPermissions allow, bool windows) =>
        [argv[0], .. Options(allow, windows), .. Arguments([.. argv.Skip(1)], allow)];

    private const string IgnoreSubmodules = "--ignore-submodules=dirty";

    /// <summary>git's own options that take their value as the next argument (the others carry it after <c>=</c> or have none).</summary>
    private static readonly string[] OptionsWithValue = ["-C", "-c", "--git-dir", "--work-tree", "--namespace", "--config-env", "--attr-source", "--super-prefix"];

    /// <summary>The commands that look at the work tree's submodules, and take <c>--ignore-submodules</c>.</summary>
    private static readonly string[] SubmoduleCommands = ["status", "diff", "diff-index", "diff-files"];

    /// <summary>
    /// What the call site passes after <c>git</c>, with <c>--ignore-submodules=dirty</c> right after a <c>status</c> or
    /// <c>diff</c> command unless <paramref name="allow"/> has <see cref="GitPermissions.Submodules"/>. Added here, where
    /// every argument list passes, so that no call site can leave it out: the <c>diff.ignoreSubmodules</c> option is only
    /// a default that a submodule's own <c>ignore</c> setting (a line in <c>.gitmodules</c>) outranks.
    /// </summary>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<string> arguments, GitPermissions allow)
    {
        if (allow.HasFlag(GitPermissions.Submodules)) return arguments;
        int command = CommandIndex(arguments);
        if (command < 0 || Array.IndexOf(SubmoduleCommands, arguments[command]) < 0) return arguments;
        return [.. arguments.Take(command + 1), IgnoreSubmodules, .. arguments.Skip(command + 1)];
    }

    /// <summary>Where the git command (status, diff, rev-parse) is among <paramref name="arguments"/>, after git's own options; -1 when there is none.</summary>
    internal static int CommandIndex(IReadOnlyList<string> arguments)
    {
        int i = 0;
        while (i < arguments.Count)
        {
            string a = arguments[i];
            if (Array.IndexOf(OptionsWithValue, a) >= 0) i += 2;
            else if (a.StartsWith('-')) i++;
            else return i;
        }
        return -1;
    }

    /// <summary>
    /// True when no hook named in the configuration can run under <see cref="Options(GitPermissions, bool)"/> with the
    /// git that printed <paramref name="versionOutput"/> (<c>git version 2.55.0</c>): from 2.55 git knows
    /// <c>hook.EVENT.enabled</c>, and before 2.54 it has no such hooks. False for 2.54, which has the hooks and not
    /// the switch, for 2.53 (builds on the way to 2.54 carry that number), and for a version that can't be read.
    /// </summary>
    internal static bool ConfigHooksStayOff(string versionOutput)
    {
        string[] words = versionOutput.Trim().Split(' ');
        string[] parts = (words.Length >= 3 ? words[2] : "").Split('.');
        if (parts.Length < 2 || !int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor)) return false;
        return major != 2 || minor is < 53 or >= 55;
    }

    /// <summary>The environment that goes with <see cref="Options"/>.</summary>
    public static void Environment(IDictionary<string, string?> environment, GitPermissions allow)
    {
        if (!allow.HasFlag(GitPermissions.LazyFetch)) environment["GIT_NO_LAZY_FETCH"] = "1";
    }

    /// <summary>
    /// <c>--git-dir=…</c> for a bare repository erikterm means to work in: under <c>safe.bareRepository=explicit</c> git
    /// only uses one that is named. Only for a bare repository that isn't inside a work tree (a "bare repository plus
    /// worktrees" layout, reached from one of its worktrees or opened by the user): a git directory inside a checkout
    /// is what a clone can deliver, and stays unused. Empty for anything else, where git finds the repository itself.
    /// </summary>
    public static string[] GitDir(string directory)
    {
        try
        {
            string full = Path.GetFullPath(directory);
            if (!LooksLikeGitDirectory(full)) return [];
            for (string? dir = full; dir is not null; dir = Path.GetDirectoryName(dir))
                if (Path.Exists(Path.Combine(dir, ".git"))) return []; // in a checkout (or it is a normal one): git decides
            return ["--git-dir=" + full];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>What git itself asks of a git directory: HEAD, objects and refs.</summary>
    private static bool LooksLikeGitDirectory(string dir) =>
        File.Exists(Path.Combine(dir, "HEAD")) && Directory.Exists(Path.Combine(dir, "objects")) && Directory.Exists(Path.Combine(dir, "refs"));
}
