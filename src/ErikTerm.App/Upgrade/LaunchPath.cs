namespace ErikTerm.App.Upgrade;

/// <summary>
/// The path erikterm was started by, before symlinks are followed: what an update replaces. Environment.ProcessPath
/// is no good for that: on Linux it is /proc/self/exe, the file the running image came from, which an install that
/// swaps a <c>current</c> symlink (or a package that replaces /usr/bin/erikterm) leaves behind. So the launch path is
/// argv[0] (looked up on PATH when it has no slash, as the shell did), else the process path.
/// </summary>
internal static class LaunchPath
{
    /// <summary>This process's launch path, worked out at startup (before anything changes the working directory).</summary>
    public static string? Current { get; } = Find();

    private static string? Find()
    {
        if (OperatingSystem.IsWindows()) return Environment.ProcessPath;
        try
        {
            return Resolve(ArgvZero(), Environment.CurrentDirectory, Environment.GetEnvironmentVariable("PATH"), IsExecutableFile, Environment.ProcessPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Environment.ProcessPath;
        }
    }

    /// <summary>
    /// argv[0] as the process was started: /proc/self/cmdline on Linux; elsewhere the runtime's first argument, unless
    /// that is the managed assembly (an apphost, not a native build).
    /// </summary>
    private static string? ArgvZero()
    {
        if (OperatingSystem.IsLinux())
        {
            string cmdline = File.ReadAllText("/proc/self/cmdline");
            int nul = cmdline.IndexOf('\0');
            return nul > 0 ? cmdline[..nul] : null;
        }
        string[] args = Environment.GetCommandLineArgs();
        return args.Length > 0 && !args[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? args[0] : null;
    }

    /// <summary>
    /// The launch path from <paramref name="argv0"/>: a path (with a slash) made absolute against <paramref name="cwd"/>,
    /// a bare name looked up in <paramref name="pathVariable"/>; <paramref name="processPath"/> when neither leads to an
    /// executable file. A relative PATH entry (".") is skipped, like a careful shell.
    /// </summary>
    internal static string? Resolve(string? argv0, string cwd, string? pathVariable, Func<string, bool> isExecutable, string? processPath)
    {
        if (string.IsNullOrEmpty(argv0)) return processPath;
        if (argv0.Contains('/') && !Path.IsPathFullyQualified(argv0) && !Path.IsPathFullyQualified(cwd)) return processPath; // no base to resolve against (GetFullPath would throw)
        if (argv0.Contains('/'))
        {
            string full = Path.GetFullPath(argv0, cwd);
            return isExecutable(full) ? full : processPath;
        }
        foreach (string dir in (pathVariable ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathRooted(dir)) continue;
            string candidate = Path.Combine(dir, argv0);
            if (isExecutable(candidate)) return candidate;
        }
        return processPath;
    }

    private static bool IsExecutableFile(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }
}
