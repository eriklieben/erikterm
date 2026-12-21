using ErikTerm.Config;

namespace ErikTerm.App.Automations;

/// <summary>
/// An automation's prompt with its variables filled in when the run starts: <c>{since}</c>, <c>{last_result}</c>,
/// <c>{item_url}</c>, … (<see cref="AutomationConfig.PromptVariables"/>). Any other <c>{…}</c> is left as written, so a
/// prompt can still hold braces of its own.
/// </summary>
internal static class AutomationPrompt
{
    public static string Fill(string template, IReadOnlyDictionary<string, string> values)
    {
        if (!template.Contains('{')) return template;
        var sb = new System.Text.StringBuilder(template.Length + 64);
        int i = 0;
        while (i < template.Length)
        {
            int open = template.IndexOf('{', i);
            if (open < 0) break;
            int close = template.IndexOf('}', open + 1);
            if (close < 0) break;
            string key = template[(open + 1)..close];
            sb.Append(template, i, open - i);
            if (values.TryGetValue(key, out var value)) sb.Append(value);
            else sb.Append(template, open, close - open + 1);
            i = close + 1;
        }
        sb.Append(template, i, template.Length - i);
        return sb.ToString();
    }

    /// <summary>
    /// prompt_file: the file's text, trimmed (a relative <paramref name="path"/> is relative to <paramref name="configDir"/>);
    /// null with why when it is missing, empty, unreadable or longer than a prompt can be.
    /// </summary>
    public static string? Read(string path, string? configDir, out string? error)
    {
        error = null;
        string full = Path.IsPathRooted(path) || configDir is null ? path : Path.GetFullPath(Path.Combine(configDir, path));
        string text;
        try
        {
            if (!File.Exists(full)) { error = $"prompt_file {full} doesn't exist"; return null; }
            if (new FileInfo(full).Length > 4 * ErikTerm.Ui.WorktreeLauncher.MaxPromptChars) { error = $"prompt_file {full} is too long for a prompt"; return null; }
            text = File.ReadAllText(full).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"can't read prompt_file {full}: {ex.Message}";
            return null;
        }
        if (text.Length == 0) { error = $"prompt_file {full} is empty"; return null; }
        if (text.Length > ErikTerm.Ui.WorktreeLauncher.MaxPromptChars) { error = $"prompt_file {full} is longer than {ErikTerm.Ui.WorktreeLauncher.MaxPromptChars} characters"; return null; }
        return text;
    }
}
