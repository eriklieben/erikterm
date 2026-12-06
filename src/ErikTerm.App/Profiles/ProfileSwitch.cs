using ErikTerm.App.Panes;
using ErikTerm.Config;

namespace ErikTerm.App.Profiles;

/// <summary>
/// Switch Pane To: a profile's program replaces the one in a pane (WindowFeatures/WindowProfiles.cs). Pure: whether to
/// ask first, and where the new program starts, including across the Windows / WSL boundary.
/// </summary>
internal static class ProfileSwitch
{
    /// <summary>
    /// What switching would end in the pane, as the close prompt names it ("nvim", "Claude"), or null to switch at once:
    /// a shell at its prompt, or the pane's profile's own program at the front (wsl.exe, whose shell Windows can't see
    /// into), loses nothing.
    /// </summary>
    public static string? RunningProgram(WindowCloseConfirmation policy, string? foreground, string? agent, IReadOnlyList<string> skip, string? profileProgram)
    {
        if (foreground is { Length: > 0 } && profileProgram is { Length: > 0 }
            && string.Equals(Session.RestorePrograms.NameOf(foreground), profileProgram, StringComparison.OrdinalIgnoreCase) && agent is null)
            return null;
        return CloseConfirmation.RunningProgram(policy, foreground, agent, skip);
    }

    /// <summary>The WSL distribution a profile starts (<c>wsl.exe -d NAME</c>); "" for wsl's default one; null when it isn't WSL.</summary>
    public static string? WslDistribution(IReadOnlyList<string> argv)
    {
        if (argv.Count == 0 || !Session.RestorePrograms.NameOf(argv[0]).Equals("wsl", StringComparison.OrdinalIgnoreCase)) return null;
        for (int i = 1; i + 1 < argv.Count; i++)
            if (argv[i] is "-d" or "--distribution") return argv[i + 1];
        return "";
    }

    /// <summary>"C:\x", "C:/x" or a UNC path: a folder Windows programs can use.</summary>
    public static bool IsWindowsPath(string path) =>
        (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/') || path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// A folder inside WSL as Windows sees it: /mnt/c/Users/x → C:\Users\x, else \\wsl$\DISTRO\home\x. Null for a
    /// distribution with no name (wsl's default: its share isn't known).
    /// </summary>
    public static string? WslToWindows(string path, string distro)
    {
        if (path.StartsWith("/mnt/", StringComparison.Ordinal) && path.Length >= 6 && char.IsAsciiLetter(path[5]) && (path.Length == 6 || path[6] == '/'))
            return char.ToUpperInvariant(path[5]) + @":\" + path[Math.Min(path.Length, 7)..].Replace('/', '\\');
        return distro.Length > 0 ? @"\\wsl$\" + distro + path.Replace('/', '\\') : null;
    }

    /// <summary>\\wsl$\DISTRO\home\x (or \\wsl.localhost\…) → /home/x when it is <paramref name="distro"/>'s; else null.</summary>
    public static string? WindowsShareToWsl(string path, string distro)
    {
        if (distro.Length == 0) return null;
        foreach (string share in new[] { @"\\wsl$\", @"\\wsl.localhost\" })
        {
            string prefix = share + distro;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string rest = path[prefix.Length..];
            if (rest.Length == 0) return "/";
            if (rest[0] == '\\') return rest.Replace('\\', '/');
        }
        return null;
    }

    /// <summary>
    /// Where <paramref name="to"/> starts when it replaces a pane whose folder is <paramref name="current"/> (a path as its
    /// shell reported it; inside WSL a Linux path of <paramref name="fromDistro"/>), and the argv to run. The pane's folder
    /// wins when the new program can use it (a switch stays where the user is); the profile's own cwd is only the fallback
    /// (null: the default). On Windows a WSL profile gets <c>--cd FOLDER</c> (wsl.exe takes Windows paths as well as its
    /// own) in place of a <c>--cd</c> or <c>~</c> of its own, and a Linux folder becomes a Windows one for a Windows shell
    /// (/mnt/c/x → C:\x, /home/x → \\wsl$\DISTRO\home\x).
    /// </summary>
    public static (string? Cwd, string[] Argv) Plan(string? current, string? fromDistro, ShellProfile to, bool windows, Func<string, bool> folderExists)
    {
        string[] argv = to.Argv;
        if (current is not { Length: > 0 }) return (to.Cwd, argv);
        if (!windows) return (folderExists(current) ? current : to.Cwd, argv);
        if (WslDistribution(argv) is { } toDistro)
        {
            string? inside = InsideWsl(current, fromDistro, toDistro, folderExists);
            return inside is null ? (to.Cwd, argv) : (null, [.. WithoutStartFolder(argv), "--cd", inside]);
        }
        string? folder = current;
        if (current.StartsWith('/')) folder = fromDistro is { } from ? WslToWindows(current, from) : null;
        return (folder is not null && folderExists(folder) ? folder : to.Cwd, argv);
    }

    /// <summary>A WSL command without its own start folder: <c>--cd X</c> and a <c>~</c> right after wsl.exe go.</summary>
    private static List<string> WithoutStartFolder(string[] argv)
    {
        var result = new List<string> { argv[0] };
        int i = 1;
        while (i < argv.Length)
        {
            if (argv[i] == "--cd" && i + 1 < argv.Length)
            {
                i += 2; // --cd and its folder
                continue;
            }
            if (argv[i] != "~" || i != 1) result.Add(argv[i]);
            i++;
        }
        return result;
    }

    /// <summary>The folder for <c>wsl.exe --cd</c>: a Linux path of the same distribution, or a Windows folder; null: wsl's own default.</summary>
    private static string? InsideWsl(string current, string? fromDistro, string toDistro, Func<string, bool> folderExists)
    {
        if (current.StartsWith('/'))
        {
            if (fromDistro == toDistro) return current;
            // Another distribution's folder: only its Windows drives are shared.
            return fromDistro is not null && WslToWindows(current, "") is { } drive && folderExists(drive) ? drive : null;
        }
        if (WindowsShareToWsl(current, toDistro) is { } own) return own;
        return IsWindowsPath(current) && !current.StartsWith(@"\\", StringComparison.Ordinal) && folderExists(current) ? current : null;
    }
}
