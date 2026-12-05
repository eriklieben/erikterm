using System.Diagnostics;
using System.Text;

namespace ErikTerm.App.Profiles;

/// <summary>
/// Finds the shells installed on this machine, as profiles. Linux and macOS: the login shells /etc/shells lists that
/// exist, the user's own ($SHELL) first, one per program. Windows: PowerShell 7, Windows PowerShell, Command Prompt,
/// Git Bash when installed, and each WSL distribution (<c>wsl.exe -l -q</c>, which is slow: <see cref="ProfileCatalog"/>
/// runs it off the UI thread). The parsing is pure, for the tests.
/// </summary>
internal static class ProfileDetection
{
    /// <summary>Lines of /etc/shells that aren't shells to open a tab in.</summary>
    private static readonly HashSet<string> NotInteractive =
        ["nologin", "false", "true", "git-shell", "rbash", "systemd-home-fallback-shell", "tmux", "screen", "sync", "halt", "shutdown"];

    // ---- Linux and macOS --------------------------------------------------------------------------------------

    /// <summary>The absolute paths /etc/shells lists, in order, without comments, blank lines and non-shells.</summary>
    public static List<string> ParseEtcShells(string text)
    {
        var list = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            int hash = raw.IndexOf('#');
            string line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0 || line[0] != '/' || line.Any(char.IsControl)) continue;
            if (NotInteractive.Contains(Path.GetFileName(line))) continue;
            list.Add(line);
        }
        return list;
    }

    /// <summary>
    /// One profile per shell: <paramref name="userShell"/> first (when it exists), then the listed ones that exist, named
    /// by their file name. /bin/zsh and /usr/bin/zsh, or sh linked to bash, are one shell: it keeps the place of the
    /// first, and the path whose name is the program's own (bash rather than sh). macOS starts them as login shells, as
    /// the default shell is (Pty.DefaultShellCommand).
    /// </summary>
    public static List<ShellProfile> UnixShells(IEnumerable<string> listed, string? userShell, Func<string, bool> exists, Func<string, string> realPath, bool macOS)
    {
        IEnumerable<string> candidates = userShell is { Length: > 0 } own && own[0] == '/' ? listed.Prepend(own) : listed;
        var groups = new List<(string Real, List<string> Paths)>();
        foreach (string path in candidates)
        {
            string name = Path.GetFileName(path);
            if (name.Length == 0 || NotInteractive.Contains(name) || !exists(path)) continue;
            string real = realPath(path);
            int at = groups.FindIndex(g => g.Real == real);
            if (at >= 0) groups[at].Paths.Add(path);
            else groups.Add((real, [path]));
        }
        var result = new List<ShellProfile>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (real, paths) in groups)
        {
            string path = paths.FirstOrDefault(p => Path.GetFileName(p) == Path.GetFileName(real)) ?? paths[0];
            if (!names.Add(Path.GetFileName(path))) continue; // /usr/local/bin/fish after /usr/bin/fish: the first
            result.Add(new ShellProfile { Name = Path.GetFileName(path), Argv = macOS ? [path, "-l"] : [path], Detected = true });
        }
        return result;
    }

    /// <summary>/etc/shells on this machine (Linux, macOS); empty when it can't be read.</summary>
    public static List<ShellProfile> DetectUnix()
    {
        string text;
        try { text = File.ReadAllText("/etc/shells"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text = ""; }
        return UnixShells(ParseEtcShells(text), Environment.GetEnvironmentVariable("SHELL"), IsExecutable, RealPath, OperatingSystem.IsMacOS());
    }

    internal static bool IsExecutable(string path)
    {
        try
        {
            return File.Exists(path) && (OperatingSystem.IsWindows()
                || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The file a path ends up at, through a symlinked directory (/bin → usr/bin) and symlinks to the file.</summary>
    internal static string RealPath(string path)
    {
        try
        {
            string dir = Path.GetDirectoryName(path) ?? "/";
            if (new DirectoryInfo(dir).ResolveLinkTarget(returnFinalTarget: true) is { } dirTarget) path = Path.Combine(dirTarget.FullName, Path.GetFileName(path));
            return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return path; }
    }

    // ---- Windows ----------------------------------------------------------------------------------------------

    /// <summary>The name the profiles of WSL distributions get: "WSL: Ubuntu".</summary>
    public static string WslName(string distribution) => "WSL: " + distribution;

    /// <summary>
    /// The distributions in <c>wsl.exe -l -q</c>'s output: UTF-16LE (with or without a BOM; UTF-8 when WSL_UTF8=1),
    /// one per line, blank lines and NULs dropped, "(Default)" taken off (plain <c>-l</c> marks the default with it).
    /// Docker Desktop's own distributions aren't shells to open.
    /// </summary>
    public static List<string> ParseWslList(ReadOnlySpan<byte> output)
    {
        string text = DecodeWsl(output);
        var list = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Replace("\0", "").Trim();
            if (line.EndsWith("(Default)", StringComparison.OrdinalIgnoreCase)) line = line[..^"(Default)".Length].TrimEnd();
            if (line.Length == 0 || line.Any(char.IsControl) || line.EndsWith(':')) continue; // "Windows Subsystem for Linux Distributions:" (plain -l)
            if (line.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;
            if (!list.Contains(line, StringComparer.OrdinalIgnoreCase)) list.Add(line);
        }
        return list;
    }

    private static string DecodeWsl(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(bytes[3..]);
        // UTF-16LE text from ASCII names has a zero in every odd byte; UTF-8 never has zeros.
        int zeros = 0;
        for (int i = 1; i < bytes.Length; i += 2) if (bytes[i] == 0) zeros++;
        return zeros > 0 && zeros >= bytes.Length / 4 ? Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]) : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The profiles of the distributions, started with <c>wsl.exe -d NAME</c>.</summary>
    public static List<ShellProfile> WslProfiles(IEnumerable<string> distributions, string wsl) =>
        [.. distributions.Select(d => new ShellProfile { Name = WslName(d), Argv = [wsl, "-d", d], Detected = true })];

    /// <summary>
    /// The Windows shells that are installed, given where Windows and Program Files are and a PATH lookup:
    /// PowerShell 7, Windows PowerShell, Command Prompt and Git Bash.
    /// </summary>
    public static List<ShellProfile> WindowsShells(string system32, IReadOnlyList<string> programFolders, string? comspec, Func<string, string?> onPath, Func<string, bool> exists)
    {
        var list = new List<ShellProfile>();
        string? pwsh = onPath("pwsh.exe") ?? programFolders.Select(p => Path.Combine(p, "PowerShell", "7", "pwsh.exe")).FirstOrDefault(exists);
        if (pwsh is not null) list.Add(new ShellProfile { Name = "PowerShell", Argv = [pwsh], Detected = true });
        string windowsPs = Path.Combine(system32, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (exists(windowsPs)) list.Add(new ShellProfile { Name = "Windows PowerShell", Argv = [windowsPs], Detected = true });
        string cmd = comspec is { Length: > 0 } c && exists(c) ? c : Path.Combine(system32, "cmd.exe");
        if (exists(cmd)) list.Add(new ShellProfile { Name = "Command Prompt", Argv = [cmd], Detected = true });
        string? gitBash = programFolders.Select(p => Path.Combine(p, "Git", "bin", "bash.exe")).FirstOrDefault(exists);
        if (gitBash is not null) list.Add(new ShellProfile { Name = "Git Bash", Argv = [gitBash, "--login", "-i"], Detected = true });
        return list;
    }

    /// <summary>The Windows shells on this machine (fast: file checks only).</summary>
    public static List<ShellProfile> DetectWindows()
    {
        var folders = new List<string>();
        foreach (var name in new[] { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } f && !folders.Contains(f, StringComparer.OrdinalIgnoreCase)) folders.Add(f);
        if (Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } local) folders.Add(Path.Combine(local, "Programs"));
        return WindowsShells(Environment.SystemDirectory, folders, Environment.GetEnvironmentVariable("COMSPEC"),
            p => Integrations.ToolRunner.Search(p, Environment.GetEnvironmentVariable("PATH")), File.Exists);
    }

    /// <summary>Runs <c>wsl.exe -l -q</c> (a few seconds at most) for the distributions; none without WSL.</summary>
    public static List<ShellProfile> DetectWsl()
    {
        string wsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
        if (!File.Exists(wsl)) return [];
        try
        {
            var psi = new ProcessStartInfo(wsl) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            psi.ArgumentList.Add("-l");
            psi.ArgumentList.Add("-q");
            using var process = Process.Start(psi);
            if (process is null) return [];
            using var output = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000) || !copy.Wait(1000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* gone meanwhile */ }
                return [];
            }
            return process.ExitCode == 0 ? WslProfiles(ParseWslList(output.ToArray()), wsl) : []; // no distribution: a message and an error code
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            return [];
        }
    }
}
