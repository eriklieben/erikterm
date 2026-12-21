namespace ErikTerm.Config;

/// <summary>
/// One <c>[[automation]]</c>: a coding agent that erikterm starts on a schedule, while it is running, in a new worktree
/// and branch of <see cref="Repo"/> (from its default branch), in a background tab. Only the config file can hold one:
/// <c>--set</c> and <c>:set</c> can't add or change them (<see cref="ConfigOverrides.ApplyTo"/>).
/// </summary>
public sealed record AutomationSettings
{
    public required string Name { get; init; }
    public required AutomationSchedule Schedule { get; init; }
    /// <summary>The repository's directory, with ~ expanded.</summary>
    public required string Repo { get; init; }
    /// <summary>The agent's key: a built-in one (claude, copilot, codex) or a [worktree_agents.NAME].</summary>
    public required string Agent { get; init; }
    public required string Prompt { get; init; }
    /// <summary>The branch name: <c>{name}</c>, <c>{date}</c> (2026-12-06) and <c>{time}</c> (0930) are filled in; a name that is taken gets -2, -3, ….</summary>
    public string BranchTemplate { get; init; } = AutomationConfig.DefaultBranch;
    public bool Enabled { get; init; } = true;
    /// <summary>Passed with the agent's model_flag / effort_flag; null: the agent's own default.</summary>
    public string? Model { get; init; }
    public string? Effort { get; init; }
    /// <summary>How the prompt reaches the agent: typed into its input box once it is ready (any agent), or as arguments.</summary>
    public AutomationPromptInput PromptInput { get; init; } = AutomationPromptInput.Type;
    /// <summary>
    /// A Claude Code profile's folder (CLAUDE_CONFIG_DIR, ~ expanded) the agent runs under, for a second subscription;
    /// null: the agent's own default. Not on Windows (the agent is started through <c>env</c>).
    /// </summary>
    public string? Profile { get; init; }
    /// <summary>Skip a run while one of the profile's usage windows is at or over this percentage; null: never.</summary>
    public int? SkipAbove { get; init; }
    /// <summary>A run that changed nothing (no commit, no changed or new file) closes its tab and removes its worktree and branch.</summary>
    public bool CleanUp { get; init; } = true;
    /// <summary>Stop a run (Esc to the agent) once its cost passes this many dollars; null: no limit.</summary>
    public double? MaxCost { get; init; }
    /// <summary>Skip runs (and stop one going) once this automation's cost this calendar month reaches this many dollars; null: no limit.</summary>
    public double? MaxCostMonth { get; init; }
}

/// <summary>
/// The <c>prompt_input</c> of an automation: <see cref="Type"/> starts the agent on its own and types the prompt into its
/// input box, as you would, once it is ready (works with every agent); <see cref="Argument"/> passes it on the command
/// line with the agent's prompt_args, as New Agent Worktree does.
/// </summary>
public enum AutomationPromptInput { Type, Argument }

/// <summary>
/// The <c>automation</c> setting: an array of tables.
/// <code>
/// [[automation]]
/// name = "nightly-deps"
/// schedule = "weekdays 07:30"
/// repo = "~/src/shop"
/// agent = "claude"
/// prompt = "Update the dependencies, run the tests and summarise what changed"
/// </code>
/// </summary>
public static class AutomationConfig
{
    public const int MaxNameLength = 48;
    public const string DefaultBranch = "auto/{name}-{date}";
    private const string PromptField = "prompt";

    private static readonly string[] Fields = ["name", "schedule", "repo", "agent", PromptField, "branch_prefix", "enabled", "model", "effort", "prompt_input", "profile", "skip_above", "cleanup", "max_cost", "max_cost_month"];

    /// <summary>Reads the setting's value; a bad entry is reported through <paramref name="warn"/> and skipped.</summary>
    public static List<AutomationSettings> Read(object? value, Action<string> warn)
    {
        var result = new List<AutomationSettings>();
        List<object> entries;
        switch (value)
        {
            case List<object> array: entries = array; break;
            case TomlTable single: entries = [single]; break; // [automation] instead of [[automation]]
            default:
                warn("automation: expected [[automation]] tables with a name, schedule, repo, agent and prompt");
                return result;
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Count; i++)
        {
            string where = $"automation[{i + 1}]";
            if (entries[i] is not TomlTable table) { warn($"{where}: expected a table with a name, schedule, repo, agent and prompt"); continue; }
            if (ReadOne(table, where, warn) is not { } automation) continue;
            if (!names.Add(automation.Name)) { warn($"{where}: \"{automation.Name}\" is defined twice (the first one counts)"); continue; }
            result.Add(automation);
        }
        return result;
    }

    /// <summary>A name is part of the branch: letters, digits, '.', '_' and '-', starting with a letter or digit.</summary>
    public static bool IsValidName(string name) =>
        name.Length is > 0 and <= MaxNameLength && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') && !name.EndsWith(".lock", StringComparison.Ordinal)
        && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>
    /// The branch for a run at <paramref name="at"/> (local time): <c>{name}</c>, <c>{date}</c> and <c>{time}</c> filled in.
    /// A template without any placeholder is a prefix: the name and date follow it.
    /// </summary>
    public static string Branch(string template, string name, DateTime at)
    {
        if (!template.Contains('{')) template = template.EndsWith('/') || template.EndsWith('-') ? template + "{name}-{date}" : template + "-{name}-{date}";
        return template.Replace("{name}", name, StringComparison.Ordinal)
            .Replace("{date}", at.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{time}", at.ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static AutomationSettings? ReadOne(TomlTable t, string where, Action<string> warn)
    {
        foreach (string key in t.Keys.Where(k => !Fields.Contains(k)))
            warn($"{where}: unknown field '{key}' ({string.Join(", ", Fields)})" + SettingsLoader.DidYouMean(key, Fields));
        string name = Text(t, "name", where, warn) ?? "";
        if (!IsValidName(name))
        {
            warn($"{where}: needs a name of 1–{MaxNameLength} letters, digits, '.', '_' or '-' (it is part of the branch name)");
            return null;
        }
        where = $"{where} \"{name}\"";
        var schedule = Schedule(t, where, warn);
        string? repo = Required(t, "repo", where, warn), agent = Required(t, "agent", where, warn), prompt = Required(t, PromptField, where, warn);
        if (schedule is null || repo is null || agent is null || prompt is null) return null;
        repo = SettingsLoader.ExpandHome(repo);
        if (!Path.IsPathRooted(repo))
        {
            warn($"{where}: repo must be an absolute path (or start with ~/)");
            return null;
        }
        return new AutomationSettings
        {
            Name = name, Schedule = schedule, Repo = repo, Agent = agent, Prompt = prompt,
            BranchTemplate = BranchTemplate(t, name, where, warn),
            Enabled = Flag(t, "enabled", where, warn),
            Model = Text(t, "model", where, warn) is { Length: > 0 } model ? model : null,
            Effort = Text(t, "effort", where, warn) is { Length: > 0 } effort ? effort : null,
            PromptInput = PromptInput(t, where, warn),
            Profile = ProfileDir(t, where, warn),
            SkipAbove = Percent(t, "skip_above", where, warn),
            CleanUp = Flag(t, "cleanup", where, warn),
            MaxCost = Dollars(t, "max_cost", where, warn),
            MaxCostMonth = Dollars(t, "max_cost_month", where, warn),
        };
    }

    private static string? ProfileDir(TomlTable t, string where, Action<string> warn)
    {
        if (Text(t, "profile", where, warn) is not { Length: > 0 } text) return null;
        string dir = SettingsLoader.ExpandHome(text);
        if (OperatingSystem.IsWindows()) dir = dir.Replace('/', '\\'); // as the agent's own variable has it
        if (Path.IsPathRooted(dir)) return dir.Length > 1 ? dir.TrimEnd('/', '\\') : dir;
        warn($"{where}: profile must be an absolute path (or start with ~/), the folder Claude Code's CLAUDE_CONFIG_DIR names");
        return null;
    }

    private static int? Percent(TomlTable t, string key, string where, Action<string> warn)
    {
        if (!t.TryGet(key, out var v, out _)) return null;
        if (v is long n and >= 1 and <= 100) return (int)n;
        if (v is double d && d is >= 1 and <= 100) return (int)Math.Round(d);
        warn($"{where}: {key} must be a percentage from 1 to 100");
        return null;
    }

    private static double? Dollars(TomlTable t, string key, string where, Action<string> warn)
    {
        if (!t.TryGet(key, out var v, out _)) return null;
        double? amount = v switch { long n => n, double d => d, _ => null };
        if (amount is { } a && double.IsFinite(a) && a > 0) return a;
        warn($"{where}: {key} must be an amount in dollars above 0, such as 2 or 0.50");
        return null;
    }

    private static AutomationPromptInput PromptInput(TomlTable t, string where, Action<string> warn)
    {
        string? text = Text(t, "prompt_input", where, warn);
        switch (text?.Trim().ToLowerInvariant())
        {
            case null or "" or "type" or "typed": return AutomationPromptInput.Type;
            case "argument" or "arguments" or "args": return AutomationPromptInput.Argument;
            default:
                warn($"{where}: prompt_input \"{text}\" should be \"type\" or \"argument\"");
                return AutomationPromptInput.Type;
        }
    }

    private static AutomationSchedule? Schedule(TomlTable t, string where, Action<string> warn)
    {
        if (Required(t, "schedule", where, warn) is not { } text) return null;
        if (AutomationSchedule.TryParse(text, out var schedule, out string error)) return schedule;
        warn($"{where}: schedule \"{text}\" {error}");
        return null;
    }

    private static string BranchTemplate(TomlTable t, string name, string where, Action<string> warn)
    {
        if (Text(t, "branch_prefix", where, warn) is not { Length: > 0 } template) return DefaultBranch;
        string sample = Branch(template, name, new DateTime(2026, 1, 2, 3, 4, 0, DateTimeKind.Unspecified));
        if (sample.Length > 0 && sample[0] != '-' && !sample.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '~' or '^' or ':' or '?' or '*' or '[' or '\\')
            && !sample.Contains("..", StringComparison.Ordinal) && !sample.Contains("@{", StringComparison.Ordinal))
            return template;
        warn($"{where}: branch_prefix \"{template}\" doesn't make a valid branch name (\"{DefaultBranch}\" instead)");
        return DefaultBranch;
    }

    private static string? Required(TomlTable t, string key, string where, Action<string> warn)
    {
        string? value = Text(t, key, where, warn);
        if (value is { Length: > 0 }) return value;
        if (!t.TryGet(key, out _, out _) || value is not null) warn($"{where}: needs {key} = \"…\""); // a value of the wrong type was reported already
        return null;
    }

    private static string? Text(TomlTable t, string key, string where, Action<string> warn)
    {
        if (!t.TryGet(key, out var v, out _)) return null;
        if (v is string s && (key == PromptField ? !s.Contains('\0') : !s.Any(char.IsControl))) return s.Trim();
        warn($"{where}: {key} must be a string{(key == PromptField ? "" : " without control characters")}");
        return null;
    }

    private static bool Flag(TomlTable t, string key, string where, Action<string> warn)
    {
        if (!t.TryGet(key, out var v, out _)) return true;
        if (v is bool b) return b;
        warn($"{where}: {key} must be true or false");
        return true;
    }
}
