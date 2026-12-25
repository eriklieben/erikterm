namespace ErikTerm.Config;

/// <summary>
/// The settings that are tables of their own — [keys], [worktree_agents.*] and [colors] — read after the top-level
/// settings (<see cref="SettingRules"/>), [colors] on top of whichever color_scheme was chosen.
/// </summary>
internal static class SettingTables
{
    /// <summary>The settings that are tables of their own: read last, [colors] on top of whichever color_scheme was chosen.</summary>
    public static Settings Read(TomlTable root, Settings s, string path, List<string> diagnostics)
    {
        if (root.TryGet("keys", out var keysValue, out int keysLine))
        {
            if (keysValue is TomlTable keys) s = s with { Keys = ReadKeys(keys, path, diagnostics) };
            else diagnostics.Add($"{ConfigOverrides.Where(path, keysLine)}: keys: expected a table, e.g. [keys] \"CTRL+h\" = \"ActivatePaneDirection(Left)\"");
        }

        if (root.TryGet("worktree_agents", out var agentsValue, out int agentsLine))
        {
            if (agentsValue is TomlTable agents) s = s with { WorktreeAgents = ReadWorktreeAgents(agents, path, diagnostics) };
            else diagnostics.Add($"{ConfigOverrides.Where(path, agentsLine)}: worktree_agents: expected tables like [worktree_agents.claude]");
        }

        if (root.TryGet("colors", out var colorsValue, out int colorsLine))
        {
            if (colorsValue is TomlTable colors) s = WithColors(s, colors, path, diagnostics);
            else diagnostics.Add($"{ConfigOverrides.Where(path, colorsLine)}: colors: expected a table ([colors])");
        }
        return s;
    }

    /// <summary>The keys of [colors].</summary>
    internal static readonly string[] KnownColorKeys =
    [
        "foreground", "background", "cursor_bg", "cursor_fg", "selection_bg", "selection_fg", "cursor_border", "split",
        "accent", "ansi", "brights",
    ];

    private static readonly string[] KnownWorktreeAgentKeys = ["name", "command", "args", "prompt_args", "models", "model_flag", "efforts", "effort_flag"];

    private static List<WorktreeAgentSettings> ReadWorktreeAgents(TomlTable t, string path, List<string> diagnostics)
    {
        var agents = new List<WorktreeAgentSettings>();
        foreach (var name in t.Keys)
        {
            t.TryGet(name, out var value, out int line);
            if (value is not TomlTable table)
            {
                diagnostics.Add($"{ConfigOverrides.Where(path, line)}: worktree_agents.{name}: expected a table with command = \"...\"");
                continue;
            }
            var r = new ValueReader(table, path, diagnostics, $"worktree_agents.{name}.");
            agents.Add(ReadWorktreeAgent(name, table, r));
        }
        return agents;
    }

    private static WorktreeAgentSettings ReadWorktreeAgent(string name, TomlTable table, ValueReader r)
    {
        string? displayName = null, command = null, modelFlag = null, effortFlag = null;
        List<string>? args = null, promptArgs = null, models = null, efforts = null;
        foreach (var key in table.Keys)
        {
            switch (key)
            {
                case "name": displayName = r.String(key); break;
                case "command": command = r.String(key); break;
                case "args": args = r.StringList(key); break;
                case "prompt_args": promptArgs = ReadPromptArgs(r, key); break;
                case "models": models = ReadChoices(r, key); break;
                case "efforts": efforts = ReadChoices(r, key); break;
                case "model_flag": modelFlag = ReadFlag(r, key); break;
                case "effort_flag": effortFlag = ReadFlag(r, key); break;
                default: r.Warn(key, "unknown setting (ignored)" + SettingsLoader.DidYouMean(key, KnownWorktreeAgentKeys)); break;
            }
        }
        return new WorktreeAgentSettings(name, displayName, command, args, promptArgs)
        {
            Models = models, ModelFlag = modelFlag, Efforts = efforts, EffortFlag = effortFlag,
        };
    }

    private static List<string>? ReadPromptArgs(ValueReader r, string key)
    {
        var promptArgs = r.StringList(key);
        if (promptArgs is not { Count: > 0 } || promptArgs.Any(a => a.Contains("{prompt}", StringComparison.Ordinal))) return promptArgs;
        r.Warn(key, "must contain {prompt} (or be [] for an agent that takes no first prompt)");
        return null;
    }

    /// <summary>models / efforts: each one argument, so no spaces, and never read as a flag.</summary>
    private static List<string>? ReadChoices(ValueReader r, string key)
    {
        if (r.StringList(key) is not { } list) return null;
        var bad = list.FirstOrDefault(v => v.Length == 0 || v[0] == '-' || v.Length > 200 || v.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)));
        if (bad is null) return list.Distinct(StringComparer.Ordinal).ToList();
        r.Warn(key, $"\"{bad}\" can't be a choice: each must be one word that doesn't start with - (ignored)");
        return null;
    }

    /// <summary>model_flag / effort_flag: like "--model" (the value follows) or "--model=" (the value is joined on); "" passes none.</summary>
    private static string? ReadFlag(ValueReader r, string key)
    {
        if (r.String(key) is not { } flag) return null;
        if (flag.Length == 0 || (flag[0] == '-' && !flag.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))) return flag;
        r.Warn(key, "expected a flag like \"--model\" (or \"--model=\" to join the value on)");
        return null;
    }

    private static List<KeyBinding> ReadKeys(TomlTable t, string path, List<string> diagnostics)
    {
        var list = new List<KeyBinding>();
        foreach (string key in t.Keys)
        {
            t.TryGet(key, out var value, out int line);
            if (!KeyChord.TryParse(key, out var chord, out string chordError))
            {
                diagnostics.Add($"{ConfigOverrides.Where(path, line)}: keys.\"{key}\": {chordError}");
                continue;
            }
            if (value is not string actionText)
            {
                diagnostics.Add($"{ConfigOverrides.Where(path, line)}: keys.\"{key}\": expected an action string like \"SplitHorizontal\"");
                continue;
            }
            if (!ActionSpec.TryParse(actionText, out var action, out string actionError))
            {
                diagnostics.Add($"{ConfigOverrides.Where(path, line)}: keys.\"{key}\": {actionError}");
                continue;
            }
            list.Add(new KeyBinding(chord, action));
        }
        return list;
    }

    /// <summary>[colors] on top of the scheme; with a scheme per system appearance, on top of both (a problem is reported once).</summary>
    private static Settings WithColors(Settings s, TomlTable colors, string path, List<string> diagnostics)
    {
        var scheme = ReadColors(colors, s.Colors, path, diagnostics);
        if (s.SystemSchemes is not { } pair) return s with { Colors = scheme };
        var light = ReferenceEquals(pair.Light, pair.Dark) ? scheme : ReadColors(colors, pair.Light, path, []);
        return s with { Colors = scheme, SystemSchemes = new SchemePair(scheme, light) };
    }

    private static ColorScheme ReadColors(TomlTable t, ColorScheme baseScheme, string path, List<string> diagnostics)
    {
        var r = new ValueReader(t, path, diagnostics, "colors.");
        var c = baseScheme with { Ansi = (uint[])baseScheme.Ansi.Clone(), Brights = (uint[])baseScheme.Brights.Clone() };
        foreach (string key in t.Keys)
        {
            if (key is "ansi" or "brights")
            {
                if (r.ColorList(key, 8) is { } list) c = key == "ansi" ? c with { Ansi = list } : c with { Brights = list };
            }
            else if (!KnownColorKeys.Contains(key)) r.Warn(key, "unknown color (ignored)" + SettingsLoader.DidYouMean(key, KnownColorKeys));
            else if (r.ReadColor(key) is { } value) c = WithColor(c, key, value);
        }
        return c;
    }

    private static ColorScheme WithColor(ColorScheme c, string key, uint value) => key switch
    {
        "foreground" => c with { Foreground = value },
        "background" => c with { Background = value },
        "cursor_bg" => c with { CursorBg = value },
        "cursor_fg" => c with { CursorFg = value },
        "selection_bg" => c with { SelectionBg = value },
        "selection_fg" => c with { SelectionFg = value },
        "cursor_border" => c with { CursorBorder = value },
        "split" => c with { Split = value },
        "accent" => c with { Accent = value },
        _ => c,
    };
}
