using System.Collections.Concurrent;

namespace ErikTerm.App.Prompt;

/// <summary>
/// Where the shell runs: as root or an elevated administrator, over ssh, in a container or a Codespace, as whom, on what
/// system. Read by the shell's side (<c>erikterm prompt print</c>, or <c>prompt init zsh</c> once, baked into the hook)
/// from its own environment and files, so a prompt the running instance draws describes the shell, not the instance.
/// </summary>
internal sealed class PromptFacts
{
    public bool Elevated { get; set; }
    public bool Ssh { get; set; }
    public bool Container { get; set; }
    public bool Codespaces { get; set; }
    public string? User { get; set; }
    public string? Host { get; set; }
    /// <summary>
    /// The shell's terminal is erikterm (TERM_PROGRAM; inside tmux or over ssh it isn't): the prompt may use what only
    /// erikterm draws, soft fills and the empty line that depends on the last command's output.
    /// </summary>
    public bool Erikterm { get; set; }
    /// <summary>"windows", "macos", or a Linux distribution's ID from /etc/os-release ("arch", "ubuntu"), else "linux".</summary>
    public string? Os { get; set; }

    /// <summary>The facts of this process (the shell's child), from its environment and a few files.</summary>
    public static PromptFacts Here(Func<string, string?> env) => Here(env, File.Exists, "/etc/os-release");

    internal static PromptFacts Here(Func<string, string?> env, Func<string, bool> exists, string osRelease) => new()
    {
        Elevated = Environment.IsPrivilegedProcess,
        Ssh = Set(env("SSH_CONNECTION")) || Set(env("SSH_TTY")),
        Container = Set(env("REMOTE_CONTAINERS")) || exists("/.dockerenv") || exists("/run/.containerenv"),
        Codespaces = string.Equals(env("CODESPACES"), "true", StringComparison.OrdinalIgnoreCase),
        User = env("USER") is { Length: > 0 } u ? u : Environment.UserName,
        Host = Environment.MachineName,
        Erikterm = string.Equals(env("TERM_PROGRAM"), "erikterm", StringComparison.Ordinal),
        Os = OsName(osRelease),
    };

    private static bool Set(string? value) => !string.IsNullOrEmpty(value);

    private static string OsName(string osRelease)
    {
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        return LinuxId(osRelease);
    }

    private static readonly ConcurrentDictionary<string, string> s_ids = new(StringComparer.Ordinal);

    /// <summary>The ID= line of an os-release file ("arch", "ubuntu"); "linux" without one. Read once per file.</summary>
    internal static string LinuxId(string osRelease) => s_ids.GetOrAdd(osRelease, static path =>
    {
        try
        {
            if (!File.Exists(path)) return "linux";
            foreach (string line in File.ReadLines(path))
                if (line.StartsWith("ID=", StringComparison.Ordinal) && line[3..].Trim().Trim('"', '\'') is { Length: > 0 } id)
                    return id.ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable: plain linux */ }
        return "linux";
    });

    /// <summary>The system's icon: the distribution's for Arch, Ubuntu, Debian and Fedora, else Linux, Windows or Apple.</summary>
    internal static string OsIcon(string? os) => os switch
    {
        "arch" => "",
        "ubuntu" => "",
        "debian" => "",
        "fedora" => "",
        "windows" => "",
        "macos" => "",
        _ => "",
    };
}
