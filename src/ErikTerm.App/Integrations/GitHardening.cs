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
/// <item><c>core.hooksPath</c> at the null device: no hooks (git status writing the index back would run post-index-change).</item>
/// <item><c>log.showSignature=false</c>: git log doesn't start the configured signature checker.</item>
/// <item><c>diff.ignoreSubmodules=dirty</c>: status and diff don't run git inside submodules.</item>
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

    /// <summary>The <c>-c</c> options that go right after <c>git</c>, before anything the call site passes (a later <c>-c</c> of its own still counts).</summary>
    public static List<string> Options(GitPermissions allow, bool windows)
    {
        var options = new List<string>(10) { Config, "safe.bareRepository=explicit", Config, "core.fsmonitor=", Config, "log.showSignature=false" };
        if (!allow.HasFlag(GitPermissions.Hooks)) { options.Add(Config); options.Add("core.hooksPath=" + (windows ? "NUL" : "/dev/null")); }
        if (!allow.HasFlag(GitPermissions.Submodules)) { options.Add(Config); options.Add("diff.ignoreSubmodules=dirty"); }
        return options;
    }

    /// <summary><paramref name="argv"/> (git first) with <see cref="Options"/> after the program.</summary>
    public static List<string> Argv(IReadOnlyList<string> argv, GitPermissions allow, bool windows) =>
        [argv[0], .. Options(allow, windows), .. argv.Skip(1)];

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
