namespace ErikTerm.Config;

/// <summary>
/// One <c>[[automation]]</c>: a coding agent that erikterm starts on a schedule, while it is running, in a new worktree
/// and branch of <see cref="Repo"/> (from its default branch), in a background tab. Only the config file can hold one:
/// <c>--set</c> and <c>:set</c> can't add or change them (<see cref="ConfigOverrides.ApplyTo"/>).
/// </summary>
public sealed record AutomationSettings
{
    public required string Name { get; init; }
    /// <summary>When it runs by the clock; null for one that only runs on its <see cref="Trigger"/>.</summary>
    public AutomationSchedule? Schedule { get; init; }
    /// <summary>What starts a run besides the schedule: a new item in Issues &amp; PRs for this repository.</summary>
    public AutomationTrigger Trigger { get; init; } = AutomationTrigger.None;
    /// <summary>The repository's directory, with ~ expanded.</summary>
    public required string Repo { get; init; }
    /// <summary>The agent's key: a built-in one (claude, copilot, codex) or a [worktree_agents.NAME].</summary>
    public required string Agent { get; init; }
    /// <summary>The prompt as written in the config; "" when it comes from <see cref="PromptFile"/>.</summary>
    public required string Prompt { get; init; }
    /// <summary>
    /// prompt_file: a markdown or text file holding the prompt, read when each run starts (~ expanded; a relative path is
    /// relative to the config file's folder); null: <see cref="Prompt"/>.
    /// </summary>
    public string? PromptFile { get; init; }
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
    /// <summary>What a due run does while a usage window is over <see cref="SkipAbove"/>: skip it, or wait for the window to come down.</summary>
    public AutomationWhenOver WhenOver { get; init; } = AutomationWhenOver.Skip;
    /// <summary>A slot missed while erikterm wasn't running (or the computer slept) runs once when it can, instead of only being listed as missed.</summary>
    public bool CatchUp { get; init; }
    /// <summary>What a run that changed something does with its branch: nothing, push it, or push it and open a draft pull request.</summary>
    public AutomationOnChange OnChange { get; init; } = AutomationOnChange.None;
    /// <summary>
    /// on_change_hooks: on_change's commit and push run the repository's git hooks. Off by default: the agent edited the
    /// tree unattended, and a hook (or a file it reads) may be among what it changed. The hooks of the user's own git
    /// configuration (a global core.hooksPath outside the worktree) run either way.
    /// </summary>
    public bool OnChangeHooks { get; init; }
    /// <summary>on_change_output: the draft pull request also quotes the last lines the agent's screen showed. Off by default: nobody read them first.</summary>
    public bool OnChangeOutput { get; init; }
    /// <summary>
    /// max_triggered_day: at most this many runs a day start from the trigger (the items are created by others, a pull
    /// request or an issue each); further items that day are skipped and logged. 0: no limit.
    /// </summary>
    public int MaxTriggeredDay { get; init; } = AutomationConfig.DefaultMaxTriggeredDay;

    /// <summary>The schedule, the trigger, or both, as the lists show it: "weekdays 07:30", "on review requests".</summary>
    public string When => (Schedule?.Text, AutomationConfig.TriggerText(Trigger)) switch
    {
        ({ } schedule, { } trigger) => $"{schedule}, {trigger}",
        ({ } schedule, null) => schedule,
        (null, { } trigger) => trigger,
        _ => "",
    };
}

/// <summary>trigger: a run for each new item of Issues &amp; PRs in the automation's repository (GitHub).</summary>
public enum AutomationTrigger { None, ReviewRequested, Assigned }

/// <summary>when_over: a due run while a usage window is over skip_above is skipped, or waits until the window is below it.</summary>
public enum AutomationWhenOver { Skip, Wait }

/// <summary>on_change: a run that changed something has its work committed and its branch pushed, and a draft pull request opened.</summary>
public enum AutomationOnChange { None, Push, DraftPr }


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
    /// <summary>max_triggered_day when it isn't set: room for a busy day of review requests, an end to a flood of them.</summary>
    public const int DefaultMaxTriggeredDay = 10;
    private const int MostTriggeredDay = 1000;
    private const string PromptField = "prompt";

    private static readonly string[] Fields =
    [
        "name", "schedule", "trigger", "repo", "agent", PromptField, "prompt_file", "branch_prefix", "enabled", "model", "effort", "prompt_input", "profile", "skip_above",
        "when_over", "cleanup", "max_cost", "max_cost_month", "catch_up", "on_change", "on_change_hooks", "on_change_output", "max_triggered_day",
    ];

    /// <summary>The placeholders a prompt can hold, filled in when the run starts (AutomationPrompt in ErikTerm.App).</summary>
    public static readonly IReadOnlyList<string> PromptVariables = ["name", "date", "time", "since", "last_run", "last_result", "branch", "repo", "item_url", "item_title", "item_number", "item_repo"];

    /// <summary>"on review requests", "on assigned issues"; null for no trigger.</summary>
    public static string? TriggerText(AutomationTrigger trigger) => trigger switch
    {
        AutomationTrigger.ReviewRequested => "on review requests",
        AutomationTrigger.Assigned => "on assigned issues",
        _ => null,
    };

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
    public static string Branch(string template, string name, DateTime at, int? item = null)
    {
        if (!template.Contains('{')) template = template.EndsWith('/') || template.EndsWith('-') ? template + "{name}-{date}" : template + "-{name}-{date}";
        template = template.Replace("{item}", item?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal).Replace("--", "-", StringComparison.Ordinal);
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
        var trigger = Trigger(t, where, warn);
        bool hasSchedule = t.TryGet("schedule", out _, out _);
        if (!hasSchedule && trigger is AutomationTrigger.None)
        {
            warn($"{where}: needs schedule = \"…\" or trigger = \"review-requested\" / \"assigned\"");
            return null;
        }
        var schedule = hasSchedule ? Schedule(t, where, warn) : null;
        string? promptFile = Text(t, "prompt_file", where, warn) is { Length: > 0 } file ? SettingsLoader.ExpandHome(file) : null;
        string? repo = Required(t, "repo", where, warn), agent = Required(t, "agent", where, warn);
        string? prompt = Prompt(t, promptFile, where, warn);
        if ((hasSchedule && schedule is null) || repo is null || agent is null || prompt is null) return null;
        repo = SettingsLoader.ExpandHome(repo);
        if (!Path.IsPathRooted(repo))
        {
            warn($"{where}: repo must be an absolute path (or start with ~/)");
            return null;
        }
        var onChange = Choice(t, "on_change", where, warn, AutomationOnChange.None,
            ("none", AutomationOnChange.None), ("push", AutomationOnChange.Push), ("draft-pr", AutomationOnChange.DraftPr), ("draft_pr", AutomationOnChange.DraftPr));
        return new AutomationSettings
        {
            Name = name, Schedule = schedule, Trigger = trigger, Repo = repo, Agent = agent, Prompt = prompt, PromptFile = promptFile,
            WhenOver = Choice(t, "when_over", where, warn, AutomationWhenOver.Skip, ("skip", AutomationWhenOver.Skip), ("wait", AutomationWhenOver.Wait)),
            CatchUp = Flag(t, "catch_up", where, warn, fallback: false),
            OnChange = onChange,
            OnChangeHooks = Flag(t, "on_change_hooks", where, warn, fallback: false),
            OnChangeOutput = Flag(t, "on_change_output", where, warn, fallback: false),
            MaxTriggeredDay = TriggeredDay(t, where, warn),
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

    /// <summary>The prompt; empty when <paramref name="promptFile"/> holds it, null (and a warning) when there is neither.</summary>
    private static string? Prompt(TomlTable t, string? promptFile, string where, Action<string> warn)
    {
        if (promptFile is null) return Required(t, PromptField, where, warn);
        if (t.TryGet(PromptField, out _, out _)) warn($"{where}: has both prompt and prompt_file; prompt_file is used");
        return "";
    }

    private static string? ProfileDir(TomlTable t, string where, Action<string> warn)
    {
        if (Text(t, "profile", where, warn) is not { Length: > 0 } text) return null;
        string dir = SettingsLoader.ExpandHome(text);
        if (OperatingSystem.IsWindows()) dir = dir.Replace('/', '\\'); // as the agent's own variable has it
        if (Path.IsPathRooted(dir)) return dir.Length > 1 ? dir.TrimEnd('/', '\\') : dir;
        warn($"{where}: profile must be an absolute path (or start with ~/): Claude Code's CLAUDE_CONFIG_DIR or GitHub Copilot CLI's COPILOT_HOME");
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

    private static int TriggeredDay(TomlTable t, string where, Action<string> warn)
    {
        const string Key = "max_triggered_day";
        if (!t.TryGet(Key, out var v, out _)) return DefaultMaxTriggeredDay;
        if (v is long n and >= 0 and <= MostTriggeredDay) return (int)n;
        warn($"{where}: {Key} must be a whole number from 0 (no limit) to {MostTriggeredDay}");
        return DefaultMaxTriggeredDay;
    }

    private static double? Dollars(TomlTable t, string key, string where, Action<string> warn)
    {
        if (!t.TryGet(key, out var v, out _)) return null;
        double? amount = v switch { long n => n, double d => d, _ => null };
        if (amount is { } a && double.IsFinite(a) && a > 0) return a;
        warn($"{where}: {key} must be an amount in dollars above 0, such as 2 or 0.50");
        return null;
    }

    private static AutomationTrigger Trigger(TomlTable t, string where, Action<string> warn) =>
        Choice(t, "trigger", where, warn, AutomationTrigger.None,
            ("review-requested", AutomationTrigger.ReviewRequested), ("review_requested", AutomationTrigger.ReviewRequested),
            ("assigned", AutomationTrigger.Assigned), ("issue-assigned", AutomationTrigger.Assigned));

    /// <summary>A string key that names one of <paramref name="choices"/> (case ignored); missing or wrong: <paramref name="fallback"/> (wrong is said).</summary>
    private static T Choice<T>(TomlTable t, string key, string where, Action<string> warn, T fallback, params (string Name, T Value)[] choices)
    {
        if (Text(t, key, where, warn) is not { Length: > 0 } text) return fallback;
        foreach (var (name, value) in choices)
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase)) return value;
        warn($"{where}: {key} \"{text}\" should be {string.Join(" or ", choices.Select(c => c.Name).Where(n => !n.Contains('_')).Select(n => $"\"{n}\""))}");
        return fallback;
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

    private static bool Flag(TomlTable t, string key, string where, Action<string> warn, bool fallback = true)
    {
        if (!t.TryGet(key, out var v, out _)) return fallback;
        if (v is bool b) return b;
        warn($"{where}: {key} must be true or false");
        return fallback;
    }

    /// <summary>"22:00-07:00" as minutes after midnight (the end may be before the start: over midnight); null when it isn't one.</summary>
    public static (int From, int To)? QuietHours(string text)
    {
        var parts = text.Split('-', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && ClockTime(parts[0]) is { } from && ClockTime(parts[1]) is { } to && from != to ? (from, to) : null;
    }

    /// <summary>"07:30" as minutes after midnight; null when it isn't a time of day.</summary>
    public static int? ClockTime(string text)
    {
        var parts = text.Trim().Split(':');
        return parts.Length == 2 && parts[0].Length is 1 or 2 && parts[1].Length == 2
            && int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int h) && h < 24
            && int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int m) && m < 60
            ? h * 60 + m : null;
    }
}
