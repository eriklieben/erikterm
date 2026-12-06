using System.Text;

namespace ErikTerm.Config;

/// <summary>
/// One <c>[[profile]]</c> from the config: a named way to start a pane (PowerShell, a WSL distribution, fish with its own
/// colors…). It adds a profile, or changes or hides (<see cref="Hidden"/>) a detected one with the same name; erikterm
/// merges both lists at run time (App/Profiles/ProfileCatalog.cs).
/// </summary>
public sealed record ProfileSettings
{
    public required string Name { get; init; }
    /// <summary>The program and its arguments; null keeps a detected profile's own (a new profile needs one).</summary>
    public IReadOnlyList<string>? Command { get; init; }
    /// <summary>The command as written when it was a string: a path with spaces that exists runs as one word.</summary>
    public string? CommandText { get; init; }
    /// <summary>Where its panes start ("~" expanded); null: where a new tab or split would start anyway.</summary>
    public string? Cwd { get; init; }
    /// <summary>Added to the pane's environment, over set_environment_variables.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    /// <summary>color_scheme: the colors of its panes; null: the window's.</summary>
    public ColorScheme? Scheme { get; init; }
    /// <summary>A short text (an emoji or a Nerd Font glyph) before the tab's title.</summary>
    public string? Icon { get; init; }
    /// <summary>The color of a tab it opens, as <see cref="TabColors.TryNormalize"/> keeps it.</summary>
    public string? Color { get; init; }
    /// <summary>hidden = true: the detected profile with this name isn't offered.</summary>
    public bool Hidden { get; init; }
}

/// <summary>
/// The <c>profile</c> setting: an array of tables.
/// <code>
/// [[profile]]
/// name = "Ubuntu (work)"
/// command = ["wsl.exe", "-d", "Ubuntu", "--cd", "~"]
/// color_scheme = "Tokyo Night"
/// icon = "🐧"
/// color = "yellow"
///
/// [[profile]]
/// name = "Command Prompt"
/// hidden = true
/// </code>
/// </summary>
public static class Profiles
{
    public const int MaxNameLength = 64;
    public const int MaxIconLength = 8;

    private static readonly string[] Fields = ["name", "command", "cwd", "env", "color_scheme", "icon", "color", "hidden"];

    /// <summary>Reads the setting's value; a bad entry is reported through <paramref name="warn"/> and skipped.</summary>
    public static List<ProfileSettings> Read(object? value, IReadOnlyList<ColorScheme> customSchemes, Action<string> warn)
    {
        var result = new List<ProfileSettings>();
        List<object> entries;
        switch (value)
        {
            case List<object> array: entries = array; break;
            case TomlTable single: entries = [single]; break; // [profile] instead of [[profile]]: one profile
            default:
                warn("profile: expected [[profile]] tables with a name (and a command)");
                return result;
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Count; i++)
        {
            string where = $"profile[{i + 1}]";
            if (entries[i] is not TomlTable table) { warn($"{where}: expected a table with a name"); continue; }
            if (ReadOne(table, where, customSchemes, warn) is not { } profile) continue;
            if (!names.Add(profile.Name)) { warn($"{where}: \"{profile.Name}\" is defined twice (the first one counts)"); continue; }
            result.Add(profile);
        }
        return result;
    }

    private static ProfileSettings? ReadOne(TomlTable t, string where, IReadOnlyList<ColorScheme> customSchemes, Action<string> warn)
    {
        foreach (string key in t.Keys.Where(k => !Fields.Contains(k)))
            warn($"{where}: unknown field '{key}' ({string.Join(", ", Fields)})" + SettingsLoader.DidYouMean(key, Fields));
        t.TryGet("name", out var nameValue, out _);
        string name = (nameValue as string)?.Trim() ?? "";
        if (name.Length == 0 || name.Length > MaxNameLength || name.Any(char.IsControl))
        {
            warn($"{where}: needs a name: 1–{MaxNameLength} characters without control characters");
            return null;
        }
        where = $"{where} \"{name}\"";
        var reader = new Reader(t, where, warn);
        var command = reader.Command(out string? commandText);
        if (command is null && t.TryGet("command", out _, out _)) return null; // a bad command: reported, and nothing to start
        return new ProfileSettings
        {
            Name = name,
            Command = command,
            CommandText = commandText,
            Cwd = reader.Text("cwd") is { Length: > 0 } cwd ? SettingsLoader.ExpandHome(cwd) : null,
            Environment = reader.Environment(),
            Scheme = reader.Scheme(customSchemes),
            Icon = reader.Icon(),
            Color = reader.TabColor(),
            Hidden = reader.Flag("hidden"),
        };
    }

    private sealed class Reader(TomlTable t, string where, Action<string> warn)
    {
        public string? Text(string key)
        {
            if (!t.TryGet(key, out var v, out _)) return null;
            if (v is string s && !s.Any(char.IsControl)) return s.Trim();
            warn($"{where}: {key} must be a string without control characters");
            return null;
        }

        public bool Flag(string key)
        {
            if (!t.TryGet(key, out var v, out _)) return false;
            if (v is bool b) return b;
            warn($"{where}: {key} must be true or false");
            return false;
        }

        /// <summary>command: a list of words as is, or a string split like a command line.</summary>
        public IReadOnlyList<string>? Command(out string? text)
        {
            text = null;
            if (!t.TryGet("command", out var v, out _)) return null;
            switch (v)
            {
                case string s when s.Trim().Length > 0 && !s.Any(char.IsControl):
                    text = s.Trim();
                    return SplitCommandLine(text);
                case List<object> list when list.Count > 0 && list.All(x => x is string w && !w.Any(char.IsControl)) && ((string)list[0]).Length > 0:
                    return [.. list.Cast<string>()];
                default:
                    warn($"{where}: command must be a command line (\"pwsh -NoLogo\") or a list of words ([\"wsl.exe\", \"-d\", \"Ubuntu\"])");
                    return null;
            }
        }

        public IReadOnlyDictionary<string, string> Environment()
        {
            var env = new Dictionary<string, string>();
            if (!t.TryGet("env", out var v, out _)) return env;
            if (v is not TomlTable table)
            {
                warn($"{where}: env must be a table, e.g. env = {{ EDITOR = \"nvim\" }}");
                return env;
            }
            foreach (string key in table.Keys)
            {
                table.TryGet(key, out var value, out _);
                if (value is string s && key.Length > 0 && !key.Contains('=') && !key.Any(char.IsControl) && !s.Contains('\0')) env[key] = s;
                else warn($"{where}: env.{key} must be a string");
            }
            return env;
        }

        public ColorScheme? Scheme(IReadOnlyList<ColorScheme> customSchemes)
        {
            if (Text("color_scheme") is not { Length: > 0 } name) return null;
            if (ColorSchemes.Find(name, customSchemes) is { } scheme) return scheme;
            warn($"{where}: unknown color scheme \"{name}\" (the window's colors instead)");
            return null;
        }

        public string? Icon()
        {
            if (Text("icon") is not { Length: > 0 } icon) return null;
            if (icon.Length <= MaxIconLength) return icon;
            warn($"{where}: icon must be a short text (an emoji or a glyph), up to {MaxIconLength} characters");
            return null;
        }

        public string? TabColor()
        {
            if (Text("color") is not { Length: > 0 } color) return null;
            if (TabColors.TryNormalize(color, out var canonical)) return canonical;
            warn($"{where}: color expects a color name ({string.Join(", ", TabColors.Offered)}, …), \"#rrggbb\" or \"none\"");
            return null;
        }
    }

    /// <summary>
    /// A command line as words: spaces separate them, double quotes group (and are dropped), a backslash before a double
    /// quote keeps the quote. Other backslashes stay as they are, so Windows paths need no escaping.
    /// </summary>
    public static List<string> SplitCommandLine(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        int i = 0;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < line.Length && line[i + 1] == '"')
            {
                word.Append('"');
                any = true;
                i += 2;
                continue;
            }
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) words.Add(word.ToString());
                word.Clear();
                any = false;
            }
            else { word.Append(c); any = true; }
            i++;
        }
        if (any) words.Add(word.ToString());
        return words;
    }
}
