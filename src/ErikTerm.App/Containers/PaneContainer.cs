using ErikTerm.App.Panes;

namespace ErikTerm.App.Containers;

/// <summary>
/// The container a pane's shell runs in (WindowFeatures/WindowContainers.cs sets it when the foreground program is a container
/// exec, and clears it when that ends). Translates the directory the shell inside reports (OSC 7, a path in the
/// container) to the host, so git status, file links and the repository badge follow it.
/// </summary>
internal sealed class PaneContainer(ContainerExecTarget target, ContainerInfo info, string? uriAtStart)
{
    public ContainerExecTarget Target { get; } = target;
    public ContainerInfo Info { get; } = info;

    /// <summary>The OSC 7 report from before the container's shell started (the host shell's): not a directory in the container.</summary>
    private readonly string? _uriAtStart = uriAtStart;

    /// <summary>
    /// Where the shell inside is: its OSC 7 (whatever host name the container gives itself), else the exec's
    /// <c>--workdir</c>, else the workspace folder.
    /// </summary>
    public string ContainerDirectory(string? uri)
    {
        if (uri is not null && !ReferenceEquals(uri, _uriAtStart) && PaneCwd.FromOsc7(uri, static _ => true, windows: false) is { Length: > 0 } reported)
            return reported;
        return Target.Workdir is { Length: > 0 } w && w[0] == '/' ? w : Info.WorkspaceFolder;
    }

    /// <summary>That directory on the host (through the bind mounts), else the dev container's folder, else null.</summary>
    public string? HostDirectory(string? uri, Func<string, bool> exists)
    {
        if (ContainerPaths.ToHost(Info.Mounts, ContainerDirectory(uri)) is { } host && exists(host)) return host;
        return Info.LocalFolder is { } folder && exists(folder) ? folder : null;
    }

    /// <summary>A path printed in the container, on the host: absolute ones through the bind mounts, others unchanged (they resolve against the host directory).</summary>
    public string ToHostPath(string path) =>
        path.StartsWith('/') && ContainerPaths.ToHost(Info.Mounts, path) is { } host ? host : path;

    /// <summary>The pane command for another shell in this container, starting in <paramref name="workdir"/>; null when it can't be built safely (<see cref="ContainerShellCommand.Build"/>).</summary>
    public string[]? ShellCommand(string self, string workdir, bool shellIntegration) =>
        ContainerShellCommand.Build(self, new ContainerShellSpec(Target.Engine, Target.EngineOptions, Info.Id, Info.LocalFolder, Target.User, workdir), shellIntegration);
}

/// <summary>Which shell <see cref="ContainerShellCommand"/> opens: the engine (and its global options), the container, its dev container folder, the user and the directory.</summary>
internal readonly record struct ContainerShellSpec(string Engine, IReadOnlyList<string> EngineOptions, string Id, string? WorkspaceFolder, string? User, string? Workdir);

/// <summary>
/// The pane command for a shell in a container: <c>erikterm devcontainer shell</c> with the container, its folder (to
/// find it again after a rebuild), the user and the directory, and <c>--fallback-shell</c> (a host shell when the
/// container is gone, never a dead pane).
/// <para>
/// Every such command the window starts (a split, a new tab, a restored session) is built here, from what a pane's
/// program showed or a session file holds. So this is where it is made sure that neither decides which file is run or
/// where the engine connects: the engine goes in by its name (<c>docker</c> or <c>podman</c>, found on PATH by the
/// command), the options are only those <see cref="ContainerExec.Replayable"/> lets through, and the container is a
/// plain name or id. Null when that can't be done; the pane then gets the default shell.
/// </para>
/// </summary>
internal static class ContainerShellCommand
{
    public static string[]? Build(string self, in ContainerShellSpec shell, bool shellIntegration)
    {
        var (engine, engineOptions, id, workspaceFolder, user, workdir) = shell;
        if (ContainerExec.EngineName(engine) is not { } name || ContainerExec.Replayable(engineOptions) is not { } options) return null;
        if (!ContainerExec.IsPlainName(id)) return null;

        var argv = new List<string> { self, "devcontainer", "shell", "--engine", name };
        foreach (var o in options) argv.AddRange(["--engine-option", o]);
        argv.AddRange(["--container", id]);
        if (workspaceFolder is { Length: > 0 } folder) argv.AddRange(["--workspace-folder", folder]);
        if (user is { Length: > 0 }) argv.AddRange(["--user", user]);
        if (workdir is { Length: > 0 }) argv.AddRange(["--workdir", workdir]);
        argv.Add("--fallback-shell");
        if (!shellIntegration) argv.Add("--no-shell-integration");
        return [.. argv];
    }
}
