using System.Text.Json;
using System.Text.Json.Serialization;

namespace ErikTerm.App.Notifications;

/// <summary>
/// Choices erikterm remembers for you without touching your config file (preferences.json in the state
/// directory). A setting in erikterm.toml always wins over what is stored here.
/// </summary>
internal sealed class PreferencesFile
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    /// <summary>"on" or "off" (the answer to "… wants to send desktop notifications"); null = not asked yet.</summary>
    [JsonPropertyName("os_notifications")] public string? OsNotifications { get; set; }
    /// <summary>The agent last started from New Agent Worktree (its key).</summary>
    [JsonPropertyName("worktree_agent")] public string? WorktreeAgent { get; set; }
    /// <summary>Per agent: the arguments field as last launched, where it differs from the config. Only ever applied by showing it in that field.</summary>
    [JsonPropertyName("worktree_agent_arguments")] public Dictionary<string, string>? WorktreeAgentArguments { get; set; }
    /// <summary>Per agent: the model and the effort last launched with in New Agent Worktree (none: the agent's default).</summary>
    [JsonPropertyName("worktree_agent_models")] public Dictionary<string, string>? WorktreeAgentModels { get; set; }
    [JsonPropertyName("worktree_agent_efforts")] public Dictionary<string, string>? WorktreeAgentEfforts { get; set; }
    /// <summary>Per repository (its main worktree): how Finish Worktree was last done.</summary>
    [JsonPropertyName("worktree_finish_options")] public Dictionary<string, string>? WorktreeFinishOptions { get; set; }
    /// <summary>The agents ("claude-code", "copilot-cli") whose status line set-up was answered with Don't Ask Again.</summary>
    [JsonPropertyName("statusline_offer_declined")] public List<string>? StatuslineOfferDeclined { get; set; }
    /// <summary>The agents ("claude-code", "codex", …) whose skill offer was answered with Don't Ask Again.</summary>
    [JsonPropertyName("skill_offer_declined")] public List<string>? SkillOfferDeclined { get; set; }
    /// <summary>
    /// Per Claude Code profile (its CLAUDE_CONFIG_DIR; "" the default one, ":copilot" Copilot CLI): the name and colour
    /// Agent Usage shows it with, set in Agent Usage Settings (Agents/AgentProfileSettings.cs).
    /// </summary>
    [JsonPropertyName("agent_profiles")] public Dictionary<string, AgentProfilePreference>? AgentProfiles { get; set; }
    /// <summary>Agent Usage shows automations as cards with their runs (true) or as a list with a sparkline (null/false); its <c>c</c> key.</summary>
    [JsonPropertyName("agent_usage_automation_cards")] public bool? AgentUsageAutomationCards { get; set; }
    /// <summary>The first start's hint (the keys for the palette and the settings) was shown (Host/FirstStartHint.cs); it comes once.</summary>
    [JsonPropertyName("first_start_hint_shown")] public bool? FirstStartHintShown { get; set; }
}

/// <summary>One profile's look in Agent Usage; a null field keeps erikterm's own choice.</summary>
internal sealed class AgentProfilePreference
{
    /// <summary>The name shown for it (else its folder's).</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }
    /// <summary>A colour as tab colours take it ("green", "bright-blue", "#ff8800"); else one is picked.</summary>
    [JsonPropertyName("color")] public string? Color { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PreferencesFile))]
internal sealed partial class PreferencesJsonContext : JsonSerializerContext;

/// <summary>$XDG_STATE_HOME/erikterm/preferences.json (default ~/.local/state); Windows: %LOCALAPPDATA%\erikterm. 0600, written atomically.</summary>
internal static class PreferencesStore
{
    public const string FileName = "preferences.json";

    public static string DefaultPath()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "erikterm", FileName);
        string state = Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } x && Path.IsPathRooted(x)
            ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        return Path.Combine(state, "erikterm", FileName);
    }

    /// <summary>The stored preferences; empty ones when the file is missing, unreadable, too large or malformed.</summary>
    public static PreferencesFile Load(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 << 10) return new PreferencesFile();
            return JsonSerializer.Deserialize(File.ReadAllText(path), PreferencesJsonContext.Default.PreferencesFile) ?? new PreferencesFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PreferencesFile();
        }
    }

    /// <summary>Writes a temporary file (0600) next to <paramref name="path"/> and renames it over the old one.</summary>
    public static void Save(string path, PreferencesFile prefs)
    {
        WriteAtomic(path, JsonSerializer.Serialize(prefs, PreferencesJsonContext.Default.PreferencesFile));
    }

    /// <summary>The directory holding <paramref name="path"/>, private to the user when this creates it.</summary>
    internal static void EnsureDirectory(string path)
    {
        string dir = Path.GetDirectoryName(path)!;
        StateFolder.Create(dir); // not Ensure: this also writes next to an agent's settings, a folder that isn't erikterm's to close
    }

    /// <summary>The content in a temporary file (0600) next to <paramref name="path"/>, renamed over the old one.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        EnsureDirectory(path);
        string tmp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(tmp, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the original error is rethrown below; a stray temp file does no harm */ }
            throw;
        }
    }

    public static OsNotificationMode? ParseMode(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "on" or "true" or "allow" => OsNotificationMode.On,
        "off" or "false" or "never" => OsNotificationMode.Off,
        "ask" => OsNotificationMode.Ask,
        _ => null,
    };

    public static string ModeWord(OsNotificationMode m) => m switch
    {
        OsNotificationMode.On => "on",
        OsNotificationMode.Off => "off",
        _ => "ask",
    };
}
