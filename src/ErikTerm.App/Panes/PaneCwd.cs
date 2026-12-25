namespace ErikTerm.App.Panes;

/// <summary>
/// Where a split, tab or window opened from a pane starts: the directory the shell reported (OSC 7), else the
/// foreground program's current directory, else the shell's (both from /proc on Linux), else default_cwd. A report
/// counts when it is the pane's own shell's or fits where the pane really is (<see cref="Believable"/>).
/// </summary>
internal static class PaneCwd
{
    /// <summary>The first of the candidates that names an existing directory; lookups are only made when needed.</summary>
    public static string? Resolve(string? reported, Func<string?> foreground, Func<string?> shell, string? defaultCwd,
        Func<string, bool>? exists = null)
    {
        exists ??= Directory.Exists;
        if (Usable(reported, exists)) return reported;
        if (foreground() is { } fg && Usable(fg, exists)) return fg;
        if (shell() is { } sh && Usable(sh, exists)) return sh;
        return defaultCwd;
    }

    /// <summary>
    /// The directory in an OSC 7 report (<c>file://host/path</c>, percent-encoded), or null when it isn't one or
    /// names another machine: only an empty host, <c>localhost</c> or this machine's name count (a shell on a remote
    /// host reports a path there, which must not become the directory of a local split). Not checked for existence.
    /// <para>
    /// A file URI's path always begins with a slash, so a Windows directory arrives as <c>/C:/src</c> — which is a
    /// path no Windows API accepts, and the report would be dropped as a directory that doesn't exist. Shells report
    /// it that way because the URI form is the same everywhere, so the slash before a drive letter is taken off here.
    /// </para>
    /// <para>
    /// On Windows a network or device path (<see cref="NetworkPaths"/>) is null too, before anyone can ask the file
    /// system about it: Windows answers any question about <c>\\server\share</c> by signing the user in to that
    /// server, and anything printed in a pane can send a report. Only with <paramref name="fromShell"/>, a report
    /// that carried the key of the pane's own shell, is such a path taken: that shell is in the folder already.
    /// </para>
    /// </summary>
    public static string? FromOsc7(string? uri, Func<string, bool>? isLocalHost = null, bool? windows = null, bool fromShell = false)
    {
        if (uri is null || !uri.StartsWith("file://", StringComparison.Ordinal)) return null;
        int slash = uri.IndexOf('/', 7);
        if (slash < 0) return null;
        string host = uri[7..slash];
        if (!(isLocalHost ?? IsLocalHost)(host)) return null;
        string path;
        try { path = Uri.UnescapeDataString(uri[slash..]); }
        catch (UriFormatException) { return null; }
        // "/C:/src" -> "C:/src". Only on Windows, and only for a drive letter: a Unix path that happens to start
        // with a letter and a colon is a real directory there, and dropping its leading slash would break it.
        bool onWindows = windows ?? OperatingSystem.IsWindows();
        if (onWindows && path.Length >= 3 && path[0] == '/' && path[2] == ':' && char.IsAsciiLetter(path[1]))
            path = path[1..];
        if (!fromShell && NetworkPaths.IsNetworkOrDevice(path, onWindows)) return null;
        return path.Contains('\0') ? null : path;
    }

    /// <summary>Empty, localhost, or this machine's host name (full or its first label), ignoring case.</summary>
    public static bool IsLocalHost(string host)
    {
        if (host.Length == 0 || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return LocalNames.Value.Any(name => host.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly Lazy<string[]> LocalNames = new(() =>
    {
        var names = new List<string>();
        try { names.Add(System.Net.Dns.GetHostName()); } catch (System.Net.Sockets.SocketException) { /* no host name: the machine name may still match */ }
        try { names.Add(Environment.MachineName); } catch (InvalidOperationException) { /* no machine name: the host name may still match */ }
        foreach (string n in names.ToArray())
            if (n.IndexOf('.') is > 0 and var dot) names.Add(n[..dot]);
        return names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    });

    private static bool Usable(string? dir, Func<string, bool> exists) => dir is { Length: > 0 } && exists(dir);

    /// <summary>
    /// Whether an OSC 7 report that came without the shell's key can be taken as the pane's directory. Such a report can
    /// come from anything that prints in the pane: a shell started inside the pane's shell, but also a remote host in
    /// an ssh session or a file shown with cat, and its directory is where splits open, where git runs and what Recent
    /// Directories keeps. So it counts only when it names where the pane's shell (<paramref name="shellCwd"/>) or the
    /// program in front (<paramref name="frontCwd"/>) really is; symbolic links are followed on both sides, since a
    /// shell reports the path it was given. It also counts when there is nothing to compare with: neither directory can
    /// be read here, or the program in front (<paramref name="frontProgram"/>) is one that puts the user in a shell
    /// which shares this machine's folders while the program itself stays where it was started
    /// (<see cref="EntersContainer"/>).
    /// </summary>
    public static bool Believable(string reported, string? shellCwd, string? frontCwd, string? frontProgram, Func<string, string>? physical = null)
    {
        if (shellCwd is null && frontCwd is null) return true;
        if (frontProgram is not null && EntersContainer(frontProgram)) return true;
        physical ??= Physical;
        string wanted = physical(reported);
        return (shellCwd is not null && SameDirectory(wanted, physical(shellCwd))) || (frontCwd is not null && SameDirectory(wanted, physical(frontCwd)));
    }

    /// <summary>
    /// toolbox or distrobox: the shell that reports is inside a container that has the user's folders under the same
    /// names as here, and the program in front is outside it. Not docker or podman by their name alone: in front they
    /// may just as well be showing a container's log or building an image, whose output isn't a shell's word about
    /// where the pane is. A shell in a container the window has looked up (WindowFeatures/WindowContainers.cs) doesn't
    /// come through here: its report is a path in that container, mapped through its mounts (Containers/PaneContainer.cs).
    /// </summary>
    internal static bool EntersContainer(string program) =>
        Path.GetFileNameWithoutExtension(program) is "toolbox" or "distrobox" or "distrobox-enter";

    private static bool SameDirectory(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private const int MaxLinkDepth = 16;

    /// <summary>
    /// <paramref name="path"/> with the symbolic links in it followed, as the system reports a process's directory
    /// (<c>cd</c> through a link leaves the link's name in the shell's own idea of it). The path as given when it
    /// can't be read.
    /// </summary>
    internal static string Physical(string path) => Physical(path, 0);

    private static string Physical(string path, int depth)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string done = Path.GetPathRoot(full) ?? "";
            foreach (string part in full[done.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                string next = Path.Combine(done, part);
                done = depth < MaxLinkDepth && Directory.ResolveLinkTarget(next, returnFinalTarget: true) is { } target ? Physical(target.FullName, depth + 1) : next;
            }
            return done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return path;
        }
    }
}
