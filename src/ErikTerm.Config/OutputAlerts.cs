using System.Text.RegularExpressions;

namespace ErikTerm.Config;

/// <summary>What an output alert does when its pattern matches (the <c>action</c> of an <c>[[alert]]</c>).</summary>
public enum AlertAction
{
    /// <summary>A notification: the bar, the history and, when allowed, the desktop, with Jump to the pane.</summary>
    Notify,
    /// <summary>A colored dot on the pane's tab, until you look at the pane.</summary>
    Tab,
    /// <summary>Like a bell from the program: the pane flashes and the window asks for attention.</summary>
    Bell,
}

/// <summary>When an output alert fires: only for panes you aren't looking at (the default), or always.</summary>
public enum AlertWhen { Unfocused, Always }

/// <summary>
/// One <c>[[alert]]</c> from the config: a regular expression matched against each completed line a pane prints.
/// <see cref="Pattern"/> is built once per config load, with a match timeout, and the non-backtracking engine when
/// the pattern allows it (no backreferences or lookarounds).
/// </summary>
/// <param name="Name">Shown in the notification ("Build failed"); the pattern itself when the rule has no name.</param>
/// <param name="Color">action = "tab": the dot's color (a tab color: "red", "bright-yellow", "#ff8800"); null: red.</param>
public sealed record OutputAlertRule(string Name, Regex Pattern, AlertAction Action, AlertWhen When, string? Color = null);

/// <summary>
/// The <c>alert</c> setting: an array of tables.
/// <code>
/// [[alert]]
/// match = "(?i)\\b(error|failed)\\b"   # .NET regular expression, matched per line of output
/// action = "notify"                     # notify | tab | bell
/// when = "unfocused"                    # unfocused (default) | always
/// name = "Build failed"                 # shown in the notification
/// color = "yellow"                      # action = "tab" only: the dot's color (default red)
/// </code>
/// A rule with a problem (no match, a bad regular expression, an unknown action) is reported and skipped.
/// </summary>
public static class OutputAlerts
{
    public const int MaxRules = 32;
    public const int MaxPatternLength = 1000;
    public const int MaxNameLength = 100;

    /// <summary>Per line: a pattern that takes longer than this is given up on (that line doesn't match).</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(50);

    private static readonly string[] Fields = ["match", "action", "when", "name", "color"];

    /// <summary>Reads the setting's value; problems go to <paramref name="warn"/> and the rule is skipped.</summary>
    public static List<OutputAlertRule> Read(object? value, Action<string> warn)
    {
        var rules = new List<OutputAlertRule>();
        switch (value)
        {
            case TomlTable one: Add(one, 1, rules, warn); break; // [alert] instead of [[alert]]: a single rule
            case List<object> array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is TomlTable entry) Add(entry, i + 1, rules, warn);
                    else warn($"alert[{i + 1}]: expected a table ([[alert]] with match, action, when, name)");
                }
                break;
            default:
                warn("alert: expected an array of tables ([[alert]] with match, action, when, name)");
                break;
        }
        return rules;
    }

    private static void Add(TomlTable entry, int number, List<OutputAlertRule> rules, Action<string> warn)
    {
        string where = $"alert[{number}]";
        foreach (string k in entry.Keys.Where(k => Array.IndexOf(Fields, k) < 0))
            warn($"{where}: unknown field '{k}' ({string.Join(", ", Fields)})");
        if (rules.Count >= MaxRules) { warn($"{where}: more than {MaxRules} alerts (the rest are ignored)"); return; }

        entry.TryGet("match", out var m, out _);
        if (m is not string pattern || pattern.Length == 0) { warn($"{where}: needs match, a regular expression (a non-empty string)"); return; }
        if (pattern.Length > MaxPatternLength) { warn($"{where}: match is longer than {MaxPatternLength} characters"); return; }

        if (!TryGetWord(entry, "action", "notify", out string action, where, warn)) return;
        AlertAction? parsedAction = action switch { "notify" => AlertAction.Notify, "tab" => AlertAction.Tab, "bell" => AlertAction.Bell, _ => null };
        if (parsedAction is not { } act) { warn($"{where}: action \"{action}\": expected \"notify\", \"tab\" or \"bell\""); return; }

        if (!TryGetWord(entry, "when", "unfocused", out string when, where, warn)) return;
        AlertWhen? parsedWhen = when switch { "unfocused" => AlertWhen.Unfocused, "always" => AlertWhen.Always, _ => null };
        if (parsedWhen is not { } w) { warn($"{where}: when \"{when}\": expected \"unfocused\" or \"always\""); return; }

        if (!TryGetName(entry, out string name, where, warn)) return;
        if (!TryGetColor(entry, out string? color, where, warn)) return;

        if (!TryCompile(pattern, out var regex, out string? error)) { warn($"{where}: match isn't a valid regular expression: {error}"); return; }
        rules.Add(new OutputAlertRule(name.Length > 0 ? name : pattern, regex, act, w, color));
    }

    private static bool TryGetName(TomlTable entry, out string name, string where, Action<string> warn)
    {
        entry.TryGet("name", out var n, out _);
        name = "";
        if (n is not (null or string)) { warn($"{where}: name must be a string"); return false; }
        name = ((string?)n ?? "").Trim();
        if (name.Length <= MaxNameLength && !name.Any(char.IsControl)) return true;
        warn($"{where}: name must be at most {MaxNameLength} characters without control characters");
        return false;
    }

    private static bool TryGetColor(TomlTable entry, out string? color, string where, Action<string> warn)
    {
        entry.TryGet("color", out var c, out _);
        color = null;
        if (c is null || (c is string colorText && TabColors.TryNormalize(colorText, out color))) return true;
        warn($"{where}: color: expected a color name (\"red\", \"bright-yellow\") or \"#rrggbb\"");
        return false;
    }

    private static bool TryGetWord(TomlTable entry, string key, string fallback, out string word, string where, Action<string> warn)
    {
        entry.TryGet(key, out var v, out _);
        word = fallback;
        if (v is null) return true;
        if (v is not string s) { warn($"{where}: {key} must be a string"); return false; }
        word = s.Trim().ToLowerInvariant();
        return true;
    }

    /// <summary>
    /// Builds the pattern for matching output lines: culture-invariant, with <see cref="MatchTimeout"/>; the
    /// non-backtracking engine (linear time, whatever the line) when the pattern has nothing it can't do.
    /// </summary>
    public static bool TryCompile(string pattern, out Regex regex, out string? error) => TryCompile(pattern, MatchTimeout, out regex, out error);

    /// <summary>
    /// <see cref="TryCompile(string, out Regex, out string?)"/> with another time limit. The limit is wall-clock time and
    /// a pattern's first match also pays for compiling the engine's code, so tests that aren't about the limit give
    /// their patterns <see cref="Regex.InfiniteMatchTimeout"/>: on a busy machine that first match can take longer.
    /// </summary>
    public static bool TryCompile(string pattern, TimeSpan matchTimeout, out Regex regex, out string? error)
    {
        const RegexOptions options = RegexOptions.CultureInvariant;
        error = null;
        try
        {
            regex = new Regex(pattern, options | RegexOptions.NonBacktracking, matchTimeout);
            return true;
        }
        catch (NotSupportedException)
        {
            // Backreferences, lookarounds, atomic groups: the backtracking engine, kept in check by the timeout.
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            regex = null!;
            return false;
        }
        try
        {
            regex = new Regex(pattern, options, matchTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            regex = null!;
            return false;
        }
    }

    /// <summary>A rule that matches <paramref name="text"/> literally, case-insensitively ("Alert When This Pane Prints…").</summary>
    public static OutputAlertRule Literal(string text) => Literal(text, MatchTimeout);

    /// <summary><see cref="Literal(string)"/> with another time limit (see <see cref="TryCompile(string, TimeSpan, out Regex, out string?)"/>).</summary>
    public static OutputAlertRule Literal(string text, TimeSpan matchTimeout) =>
        new(text, new Regex(Regex.Escape(text), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, matchTimeout),
            AlertAction.Notify, AlertWhen.Always);
}
