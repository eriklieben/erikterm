using ErikTerm.App.Notifications;
using ErikTerm.Config;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>How Agent Usage shows one profile: its name, and its colour by name or hex (null: picked by erikterm).</summary>
internal readonly record struct AgentProfileLook(string Label, string? Color);

/// <summary>
/// The names and colours you gave Claude Code profiles in Agent Usage Settings, kept in preferences.json
/// (<see cref="PreferencesFile.AgentProfiles"/>). A profile without one keeps its folder's name and a picked colour.
/// Read on first use and again when the settings open; each change is written at once. Main thread only.
/// </summary>
internal sealed class AgentProfileSettings(string? path)
{
    /// <summary>The longest name kept.</summary>
    public const int MaxName = 40;

    private Dictionary<string, AgentProfilePreference>? _map;

    private Dictionary<string, AgentProfilePreference> Map => _map ??= Read();

    /// <summary>The key a profile is stored under: "" for the default one.</summary>
    public static string Key(string? profile) => profile ?? "";

    /// <summary>The profiles that have a name or colour set (null: the default one).</summary>
    public IEnumerable<string?> Configured => Map.Keys.Select(k => k.Length == 0 ? null : k);

    /// <summary>The name you gave it, or null.</summary>
    public string? Name(string? profile) => Map.GetValueOrDefault(Key(profile))?.Name;

    /// <summary>The colour you gave it (canonical: "green", "#ff8800"), or null.</summary>
    public string? Color(string? profile) => Map.GetValueOrDefault(Key(profile))?.Color;

    /// <summary>How it is shown: your name or the folder's, and your colour if any.</summary>
    public AgentProfileLook Look(string? profile) => new(Name(profile) ?? AgentProfile.Label(profile), Color(profile));

    /// <summary>The looks of <paramref name="profiles"/>, keyed by <see cref="Key"/>, for the panel.</summary>
    public Dictionary<string, AgentProfileLook> Looks(IEnumerable<string?> profiles) =>
        profiles.Distinct().ToDictionary(Key, Look, StringComparer.Ordinal);

    /// <summary>Reads the file again (another window or process may have changed it).</summary>
    public void Reload() { _map = Read(); _cards = null; }

    private bool? _cards;

    /// <summary>Agent Usage shows automations as cards with their recent runs, not as a list (its <c>c</c> key; kept in preferences.json).</summary>
    public bool AutomationCards => _cards ??= path is not null && PreferencesStore.Load(path).AgentUsageAutomationCards == true;

    /// <summary>Sets <see cref="AutomationCards"/> and saves; an error message when it couldn't be saved, else null.</summary>
    public string? SetAutomationCards(bool cards)
    {
        _cards = cards;
        if (path is null) return null;
        try
        {
            var prefs = PreferencesStore.Load(path);
            prefs.AgentUsageAutomationCards = cards ? true : null;
            PreferencesStore.Save(path, prefs);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Sets a profile's name and colour (blank or null: erikterm's own; a colour that isn't one is dropped) and saves.
    /// An error message when it couldn't be saved, else null.
    /// </summary>
    public string? Set(string? profile, string? name, string? color)
    {
        name = name?.Trim();
        if (name is { Length: > MaxName }) name = name[..MaxName];
        if (string.IsNullOrEmpty(name) || name.Any(char.IsControl)) name = null;
        if (!TabColors.TryNormalize(color, out string? canonical)) canonical = null;
        string key = Key(profile);
        if (name is null && canonical is null) Map.Remove(key);
        else Map[key] = new AgentProfilePreference { Name = name, Color = canonical };
        return Save();
    }

    private Dictionary<string, AgentProfilePreference> Read()
    {
        var map = new Dictionary<string, AgentProfilePreference>(StringComparer.Ordinal);
        if (path is null) return map;
        foreach (var (key, p) in PreferencesStore.Load(path).AgentProfiles ?? [])
        {
            if (p is null || (key.Length > 0 && AgentProfile.Clean(key) is null)) continue;
            string? name = p.Name is { Length: > 0 and <= MaxName } n && !n.Any(char.IsControl) ? n : null;
            string? color = TabColors.TryNormalize(p.Color, out string? c) ? c : null;
            if (name is not null || color is not null) map[key] = new AgentProfilePreference { Name = name, Color = color };
        }
        return map;
    }

    /// <summary>Merges into the file (its other preferences stay as they are).</summary>
    private string? Save()
    {
        if (path is null) return null;
        try
        {
            var prefs = PreferencesStore.Load(path);
            prefs.AgentProfiles = Map.Count == 0 ? null : new Dictionary<string, AgentProfilePreference>(Map, StringComparer.Ordinal);
            PreferencesStore.Save(path, prefs);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
