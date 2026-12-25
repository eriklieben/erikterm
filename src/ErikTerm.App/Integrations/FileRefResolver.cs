namespace ErikTerm.App.Integrations;

/// <summary>
/// Turns a path printed in a pane into an existing file: <c>~</c> expands, relative paths resolve against the pane's
/// directory (then the repository root, then without git's <c>a/</c> / <c>b/</c> diff prefixes). Only regular files
/// count (see <see cref="IsRegularFile"/>). Pure apart from the injected file test, so it is unit-tested.
/// <para>
/// The file test runs when the pointer merely moves over the text, so a path is refused before it: one with a control
/// character, and on Windows a network or device path (<see cref="NetworkPaths"/>), whether it was printed that way
/// or the pane's directory makes it one.
/// </para>
/// </summary>
internal static class FileRefResolver
{
    public const int MaxPathLength = 4096;

    /// <summary>The absolute path of an existing regular file, or null.</summary>
    public static string? Resolve(string path, string? cwd, string? repoRoot, string? home, Func<string, bool> isFile) =>
        Resolve(path, cwd, repoRoot, home, isFile, OperatingSystem.IsWindows());

    /// <summary>
    /// <see cref="Resolve(string, string?, string?, string?, Func{string, bool})"/> for a given platform:
    /// <paramref name="windows"/> decides which paths are network paths, so a test on Linux covers Windows.
    /// </summary>
    public static string? Resolve(string path, string? cwd, string? repoRoot, string? home, Func<string, bool> isFile, bool windows)
    {
        if (path.Length == 0 || path.Length > MaxPathLength) return null;
        if (path.Any(char.IsControl)) return null;
        if (UnwrapFileUri(path, windows) is not { } unwrapped) return null;
        if (ExpandHome(unwrapped, home) is not { } local) return null;
        if (NetworkPaths.IsNetworkOrDevice(local, windows)) return null;
        if (Path.IsPathRooted(local)) return Check(local, isFile, windows);
        foreach (var dir in (ReadOnlySpan<string?>)[cwd, repoRoot])
            if (ResolveIn(dir, local, isFile, windows) is { } found) return found;
        return null;
    }

    /// <summary>
    /// A file:// URI's path on this machine, the path as it is when it isn't one, or null for a URI that isn't a local
    /// file: read by <see cref="FileUrl"/>, like a hyperlink's, so one naming another computer is not a path here.
    /// </summary>
    private static string? UnwrapFileUri(string path, bool windows)
    {
        if (!path.StartsWith("file://", StringComparison.Ordinal)) return path;
        return FileUrl.Parse(path, Panes.PaneCwd.IsLocalHost, windows) is { Local: true } file ? file.Path : null;
    }

    /// <summary>Expands a leading <c>~</c>; null when the path has one but there is no home directory.</summary>
    private static string? ExpandHome(string path, string? home)
    {
        if (path != "~" && !path.StartsWith("~/", StringComparison.Ordinal)) return path;
        return string.IsNullOrEmpty(home) ? null : home + path[1..];
    }

    /// <summary>A relative path in <paramref name="dir"/>, also without the prefix of a <c>git diff</c> header ("--- a/src/x.cs", "+++ b/src/x.cs").</summary>
    private static string? ResolveIn(string? dir, string path, Func<string, bool> isFile, bool windows)
    {
        if (string.IsNullOrEmpty(dir) || !Path.IsPathRooted(dir)) return null;
        if (Check(Path.Combine(dir, path), isFile, windows) is { } found) return found;
        bool diffPrefix = path.Length > 2 && path[1] == '/' && path[0] is 'a' or 'b';
        return diffPrefix ? Check(Path.Combine(dir, path[2..]), isFile, windows) : null;
    }

    /// <summary>
    /// The full path when it is a file. A network path is refused before the file test, also here: the directory a
    /// relative path was joined to can be one (a program reports its directory with OSC 7).
    /// </summary>
    private static string? Check(string candidate, Func<string, bool> isFile, bool windows)
    {
        if (NetworkPaths.IsNetworkOrDevice(candidate, windows)) return null;
        string full;
        try { full = Path.GetFullPath(candidate); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (NetworkPaths.IsNetworkOrDevice(full, windows)) return null;
        return isFile(full) ? full : null;
    }

    /// <summary>
    /// A non-empty regular file outside /proc, /sys and /dev (devices, FIFOs and sockets report a size of 0, and an
    /// editor opening a FIFO would hang). Follows symlinks. Never asks about a network path on Windows
    /// (<see cref="NetworkPaths"/>), nor about a path that a link, at the file or at a folder above it, leads to one.
    /// </summary>
    public static bool IsRegularFile(string path)
    {
        bool windows = OperatingSystem.IsWindows();
        if (IsVirtual(path) || NetworkPaths.IsNetworkOrDevice(path, windows)) return false;
        try
        {
            if (NetworkPaths.LeadsToNetwork(path, LinkTargetOf, windows)) return false;
            var info = new FileInfo(path);
            if (!info.Exists) return false;
            if (info.LinkTarget is { } link)
            {
                if (NetworkPaths.IsNetworkOrDevice(link, windows)) return false;
                if (info.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo target || !target.Exists || IsVirtual(target.FullName)) return false;
                info = target;
            }
            return (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0 && info.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// What <paramref name="path"/> points to when it is itself a link (a symbolic link or a junction), read from the
    /// link without following it; null when it is none or isn't there. What can't be read throws, and the file then
    /// doesn't count as one.
    /// </summary>
    private static string? LinkTargetOf(string path) => new FileInfo(path).LinkTarget;

    private static bool IsVirtual(string path) =>
        path.StartsWith("/proc/", StringComparison.Ordinal) || path.StartsWith("/sys/", StringComparison.Ordinal)
        || path.StartsWith("/dev/", StringComparison.Ordinal);

    /// <summary>A path as the status and worktree overlays show it: ~ for the home directory.</summary>
    public static string HomeRelative(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 1 && path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    /// <summary>For hints and toasts: ~ for the home directory, and long paths keep their tail (…/src/App.cs:12).</summary>
    public static string ShortDisplay(string path, string? home, int max = 56)
    {
        if (!string.IsNullOrEmpty(home) && home.Length > 1 && (path == home || path.StartsWith(home + "/", StringComparison.Ordinal)))
            path = "~" + path[home.Length..];
        if (path.Length <= max) return path;
        int start = path.Length - (max - 1);
        int slash = path.IndexOf('/', start);
        return "…" + (slash >= 0 && slash < path.Length - 1 ? path[slash..] : path[start..]);
    }

    /// <summary>"path:line:col" as shown and copied (line/col omitted when 0).</summary>
    public static string Describe(string path, int line, int col)
    {
        if (line <= 0) return path;
        return col <= 0 ? $"{path}:{line}" : $"{path}:{line}:{col}";
    }
}
