using ErikTerm.App.Integrations;

namespace ErikTerm.App.Containers;

/// <summary>
/// docker or podman, run through <see cref="ToolRunner"/> (argv lists, a timeout, nothing that can prompt): looking a
/// container up, finding a folder's dev container by its label, starting a stopped one. <see cref="Options"/> are the
/// global options (another context or connection) that go before every subcommand.
/// <para>
/// Which file is run is erikterm's own choice: docker or podman as found on its own PATH (<see cref="Find"/>). What a
/// pane's program, a session file or a container's labels say never names it. The one exception is the path a user
/// types after <c>erikterm devcontainer --engine</c> (<see cref="FromCommandLine"/>).
/// </para>
/// </summary>
internal sealed class ContainerEngine(string program, IReadOnlyList<string> options)
{
    private const string FilterFlag = "--filter";

    public const int TimeoutMs = 10_000;

    public string Program { get; } = program;
    public IReadOnlyList<string> Options { get; } = options;

    /// <summary>The engine argv: program, global options, then <paramref name="args"/>.</summary>
    public List<string> Argv(params ReadOnlySpan<string> args)
    {
        var argv = new List<string>(1 + Options.Count + args.Length) { Program };
        argv.AddRange(Options);
        foreach (var a in args) argv.Add(a);
        return argv;
    }

    /// <summary>
    /// The engine to use: <paramref name="requested"/> (docker or podman), else docker, else podman, as found on
    /// erikterm's own PATH by its bare name. Null when none is installed, or the request names something else. When
    /// <paramref name="requested"/> is a path (an older session file may hold one) only its file name counts, to
    /// tell which engine it is: the path itself is never run.
    /// </summary>
    public static ContainerEngine? Find(string? requested, IReadOnlyList<string>? options = null, Func<string, string?>? find = null)
    {
        find ??= ToolRunner.Find;
        options ??= [];
        if (requested is { Length: > 0 })
            return ContainerExec.EngineName(requested) is { } name && find(name) is { } found ? new ContainerEngine(found, options) : null;
        foreach (var name in (ReadOnlySpan<string>)["docker", "podman"])
            if (find(name) is { } path) return new ContainerEngine(path, options);
        return null;
    }

    /// <summary>
    /// The engine for <c>erikterm devcontainer --engine</c>: as <see cref="Find"/>, but a path is used as it is when
    /// its file is named docker or podman and exists. Only for what the user typed on their own command line; the
    /// window never puts a path there (<see cref="ContainerShellCommand.Build"/>).
    /// </summary>
    public static ContainerEngine? FromCommandLine(string? requested, IReadOnlyList<string>? options = null, Func<string, string?>? find = null,
        Func<string, bool>? exists = null)
    {
        if (requested is not { Length: > 0 } || !(requested.Contains('/') || requested.Contains('\\'))) return Find(requested, options, find);
        return ContainerExec.EngineName(requested) is not null && (exists ?? File.Exists)(requested) ? new ContainerEngine(requested, options ?? []) : null;
    }

    public ContainerInfo? Inspect(string container)
    {
        // The name is a word of its own in the call: only a plain one goes there, never one the engine could read as an option.
        if (!ContainerExec.IsPlainName(container)) return null;
        var r = ToolRunner.Run(Argv("inspect", "--type", "container", container), null, TimeoutMs);
        return r.Ok ? ContainerInfo.ParseInspect(r.Stdout) : null;
    }

    /// <summary>The dev container made for <paramref name="localFolder"/>: a running one first, else a stopped one; null when there is none.</summary>
    public ContainerInfo? FindDevContainer(string localFolder)
    {
        foreach (bool all in (ReadOnlySpan<bool>)[false, true])
        {
            string filter = $"label={ContainerInfo.LocalFolderLabel}={localFolder}";
            var argv = all ? Argv("ps", "-a", "-q", "--no-trunc", FilterFlag, filter) : Argv("ps", "-q", "--no-trunc", FilterFlag, filter);
            var r = ToolRunner.Run(argv, null, TimeoutMs);
            if (!r.Ok) return null;
            foreach (var line in r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Inspect(line) is { } info) return info;
        }
        return null;
    }

    /// <summary>The running container of a compose service (in <paramref name="project"/> when given) a compose exec started in <paramref name="cwd"/> talks to.</summary>
    public ContainerInfo? FindComposeContainer(string service, string? project, string? cwd)
    {
        var argv = Argv("ps", "-q", "--no-trunc", FilterFlag, $"label={ContainerInfo.ComposeServiceLabel}={service}");
        if (project is { Length: > 0 }) argv.AddRange([FilterFlag, $"label={ContainerInfo.ComposeProjectLabel}={project}"]);
        var r = ToolRunner.Run(argv, null, TimeoutMs);
        if (!r.Ok) return null;
        var candidates = new List<ContainerInfo>();
        foreach (var line in r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(20))
            if (Inspect(line) is { } info) candidates.Add(info);
        return ContainerInfo.PickCompose(candidates, cwd);
    }

    public bool Start(string id) => ContainerExec.IsPlainName(id) && ToolRunner.Run(Argv("start", id), null, 60_000).Ok;

    /// <summary>
    /// The devcontainer CLI: on PATH, else where npm, pnpm or VS Code (its "Install devcontainer CLI" command) put it,
    /// since a session started from the desktop often lacks those PATH entries.
    /// </summary>
    public static string? FindDevcontainerCli() =>
        ToolRunner.Find("devcontainer") ?? DevcontainerCliOutsidePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OperatingSystem.IsWindows());

    /// <summary>The devcontainer CLI in the places <see cref="FindDevcontainerCli"/> looks besides PATH; on Windows npm's devcontainer.cmd.</summary>
    internal static string? DevcontainerCliOutsidePath(string home, string appData, bool windows)
    {
        string[] dirs = windows
            ? [Path.Combine(appData, "npm")]
            :
            [
                Path.Combine(home, ".local", "bin"), Path.Combine(home, ".npm-global", "bin"), Path.Combine(home, ".local", "share", "pnpm"),
                Path.Combine(home, ".config", "Code", "User", "globalStorage", "ms-vscode-remote.remote-containers", "cli-bin"),
                Path.Combine(home, "Library", "Application Support", "Code", "User", "globalStorage", "ms-vscode-remote.remote-containers", "cli-bin"),
                "/usr/local/bin", "/opt/homebrew/bin",
            ];
        return ToolRunner.Search(windows ? "devcontainer.cmd" : "devcontainer", string.Join(Path.PathSeparator, dirs), windows);
    }

    /// <summary>The folder a dev container is for: <c>.devcontainer/devcontainer.json</c>, <c>.devcontainer.json</c> or <c>.devcontainer/*/devcontainer.json</c> in it.</summary>
    public static bool HasDevcontainerConfig(string folder)
    {
        try
        {
            if (File.Exists(Path.Combine(folder, ".devcontainer", "devcontainer.json")) || File.Exists(Path.Combine(folder, ".devcontainer.json"))) return true;
            string dir = Path.Combine(folder, ".devcontainer");
            return Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any(d => File.Exists(Path.Combine(d, "devcontainer.json")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The nearest folder with a dev container configuration, from <paramref name="start"/> up to the root of the git
    /// repository it is in; outside a repository only <paramref name="start"/> itself. Null when there is none.
    /// A configuration says how a container is built and what it gets of this machine, so it has to belong to the
    /// project being worked in: one in a folder above the repository (a shared parent, the temp folder) is not that.
    /// </summary>
    public static string? ConfigFolderFor(string start, Func<string, bool>? hasConfig = null, Func<string, bool>? isRepositoryRoot = null)
    {
        hasConfig ??= HasDevcontainerConfig;
        string full = Path.GetFullPath(start);
        string? root = RepositoryRootFor(full, isRepositoryRoot);
        if (root is null) return hasConfig(full) ? full : null;
        for (string? d = full; d is not null; d = Path.GetDirectoryName(d))
        {
            if (hasConfig(d)) return d;
            if (d == root) break;
        }
        return null;
    }

    /// <summary>The nearest folder from <paramref name="full"/> up that holds a <c>.git</c> (a folder, or a worktree's or submodule's file), or null.</summary>
    private static string? RepositoryRootFor(string full, Func<string, bool>? isRepositoryRoot)
    {
        isRepositoryRoot ??= static d => Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git"));
        for (string? d = full; d is not null; d = Path.GetDirectoryName(d))
            if (isRepositoryRoot(d)) return d;
        return null;
    }

    /// <summary>
    /// The folder a dev container belongs to, from <paramref name="start"/>: the nearest one with a dev container
    /// configuration (<see cref="ConfigFolderFor"/>), else the git repository's root, else <paramref name="start"/>.
    /// </summary>
    public static string WorkspaceFolderFor(string start, Func<string, bool>? hasConfig = null, Func<string, bool>? isRepositoryRoot = null)
    {
        string full = Path.GetFullPath(start);
        return ConfigFolderFor(full, hasConfig, isRepositoryRoot) ?? RepositoryRootFor(full, isRepositoryRoot) ?? full;
    }
}
