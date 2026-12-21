namespace ErikTerm.Ui.AgentStatus;

/// <summary>
/// Which profile (subscription) an agent runs under. Claude Code: its <c>CLAUDE_CONFIG_DIR</c>, as the status line
/// command inherits it; null is the default profile (<c>~/.claude</c>, or the variable not set). GitHub Copilot CLI: the
/// GitHub account it is signed in to (<see cref="CopilotAccount"/>), since Copilot bills the account, whichever
/// <c>COPILOT_HOME</c> it runs from. Each profile has its own usage windows and its own spending.
/// </summary>
public static class AgentProfile
{
    /// <summary>The longest profile id kept (a folder path).</summary>
    public const int MaxLength = 256;

    /// <summary>GitHub Copilot CLI's spending, kept apart from Claude Code's profiles (no folder path starts with a colon); its account unknown.</summary>
    public const string Copilot = ":copilot";

    /// <summary>A GitHub Copilot CLI account's profile: <c>:copilot:login</c>, or <c>:copilot:login@host</c> off github.com.</summary>
    private const string CopilotPrefix = Copilot + ":";

    /// <summary>The longest GitHub login (39) with room for an enterprise host.</summary>
    private const int MaxAccount = 120;

    /// <summary>A GitHub Copilot CLI profile, of a known account or not.</summary>
    public static bool IsCopilot(string? profile) =>
        profile is not null && (profile == Copilot || profile.StartsWith(CopilotPrefix, StringComparison.Ordinal));

    /// <summary>
    /// The profile of the GitHub account <paramref name="login"/> on <paramref name="host"/> ("https://github.com", or an
    /// enterprise server's address); <see cref="Copilot"/> when the login is missing or not a login.
    /// </summary>
    public static string CopilotAccount(string? login, string? host)
    {
        if (login is not { Length: > 0 and <= 39 } || !login.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return Copilot;
        string? server = host is { Length: > 0 } && Uri.TryCreate(host, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : null;
        string account = server is null or "github.com" ? login : $"{login}@{server}";
        return account.Length <= MaxAccount ? CopilotPrefix + account : Copilot;
    }

    /// <summary>
    /// <paramref name="configDir"/> as a profile id: null for the default profile (unset, empty, or <c>~/.claude</c>),
    /// else the folder without a trailing separator; null too when it is too long or holds control characters.
    /// </summary>
    public static string? FromConfigDir(string? configDir, string? home)
    {
        if (string.IsNullOrWhiteSpace(configDir)) return null;
        string dir = configDir.Trim().TrimEnd('/', '\\');
        if (Clean(dir) is null) return null;
        if (home is { Length: > 0 } && SameFolder(dir, Path.Combine(home, ".claude"))) return null;
        return dir;
    }

    /// <summary>The same folder path, however its separators are written: Windows takes both.</summary>
    private static bool SameFolder(string a, string b) =>
        string.Equals(a.Replace('\\', '/').TrimEnd('/'), b.Replace('\\', '/').TrimEnd('/'), StringComparison.Ordinal);

    /// <summary>A profile id as it arrives over IPC: kept when it could have come from <see cref="FromConfigDir"/>, else null.</summary>
    public static string? Clean(string? profile) =>
        profile is { Length: > 0 and <= MaxLength } p && !p.Any(char.IsControl) ? p : null;

    /// <summary>"claude" for the default profile, else the folder's name without a leading dot: "claude-work"; "copilot · login" for a Copilot account.</summary>
    public static string Label(string? profile)
    {
        if (profile is null) return "claude";
        if (profile == Copilot) return "copilot";
        if (profile.StartsWith(CopilotPrefix, StringComparison.Ordinal)) return "copilot · " + profile[CopilotPrefix.Length..];
        string name = profile[(profile.LastIndexOfAny(['/', '\\']) + 1)..].TrimStart('.');
        return name.Length == 0 ? profile : name;
    }

    /// <summary>
    /// The variable that moves <paramref name="agentId"/>'s folder to another profile: <c>CLAUDE_CONFIG_DIR</c> for
    /// Claude Code, <c>COPILOT_HOME</c> for GitHub Copilot CLI; null for an agent without one.
    /// </summary>
    public static string? HomeVariable(string? agentId) => agentId switch
    {
        "claude-code" => "CLAUDE_CONFIG_DIR",
        "copilot-cli" => "COPILOT_HOME",
        _ => null,
    };

    /// <summary>The default profile first, then the others by name.</summary>
    public static int Compare(string? a, string? b)
    {
        if (a is null || b is null) return (a is null ? 0 : 1) - (b is null ? 0 : 1);
        int c = string.CompareOrdinal(Label(a), Label(b));
        return c != 0 ? c : string.CompareOrdinal(a, b);
    }
}
