using System.Text.Json;
using System.Text.Json.Serialization;

namespace ErikTerm.App.Automations;

/// <summary>One ended or skipped run in the log: what ran, how it went, what it cost and what the agent showed last.</summary>
internal sealed class AutomationLogEntry
{
    [JsonPropertyName("automation")] public string Automation { get; set; } = "";
    /// <summary>The scheduled time it was for (Unix ms); a Run Now run: when it was asked for.</summary>
    [JsonPropertyName("slot")] public long Slot { get; set; }
    [JsonPropertyName("started")] public long Started { get; set; }
    [JsonPropertyName("ended")] public long Ended { get; set; }
    [JsonPropertyName("state")] public AutomationRunState State { get; set; }
    [JsonPropertyName("detail")] public string? Detail { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("agent")] public string? Agent { get; set; }
    [JsonPropertyName("profile")] public string? Profile { get; set; }
    [JsonPropertyName("branch")] public string? Branch { get; set; }
    [JsonPropertyName("cost_usd")] public double? CostUsd { get; set; }
    [JsonPropertyName("waited")] public bool? Waited { get; set; }
    /// <summary>It changed nothing, and its tab, worktree and branch were removed (cleanup).</summary>
    [JsonPropertyName("cleaned")] public bool? Cleaned { get; set; }
    [JsonPropertyName("item")] public string? Item { get; set; }
    /// <summary>on_change: the draft pull request's URL, or "pushed".</summary>
    [JsonPropertyName("published")] public string? Published { get; set; }
    [JsonPropertyName("prompt")] public string? Prompt { get; set; }
    /// <summary>The last lines the agent's pane showed when the run ended (at most <see cref="AutomationLog.MaxOutputChars"/>).</summary>
    [JsonPropertyName("output")] public string? Output { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AutomationLogEntry))]
internal sealed partial class AutomationLogJsonContext : JsonSerializerContext;

/// <summary>
/// automation-runs.jsonl next to automations.json: every run that ended or was skipped, one JSON object per line, appended
/// (two erikterm processes can both write). Readable only by you, from the moment it is created (it holds prompts and
/// what agents showed). Past <see cref="MaxBytes"/> the oldest half goes.
/// </summary>
internal sealed class AutomationLog(string path)
{
    public const string FileName = "automation-runs.jsonl";
    public const int MaxOutputChars = 6000, MaxPromptChars = 4000;
    public const long MaxBytes = 8L << 20;

    public string Path { get; } = path;

    public static string DefaultPath() => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Notifications.PreferencesStore.DefaultPath())!, FileName);

    /// <summary>Adds one run; false (said on stderr) when it can't be written.</summary>
    public bool Append(AutomationLogEntry entry)
    {
        if (entry.Output is { Length: > MaxOutputChars } output) entry.Output = "…" + output[^(MaxOutputChars - 1)..];
        if (entry.Prompt is { Length: > MaxPromptChars } prompt) entry.Prompt = prompt[..(MaxPromptChars - 1)] + "…";
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (var writer = new StreamWriter(Private(Path, FileMode.Append)))
                writer.Write(JsonSerializer.Serialize(entry, AutomationLogJsonContext.Default.AutomationLogEntry) + "\n");
            if (new FileInfo(Path).Length > MaxBytes) Trim();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"erikterm: can't write {Path}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Keeps the newer half of the lines.</summary>
    private void Trim()
    {
        var lines = File.ReadAllLines(Path);
        string temp = Path + ".tmp";
        using (var writer = new StreamWriter(Private(temp, FileMode.Create)))
            foreach (string line in lines.Skip(lines.Length / 2)) writer.WriteLine(line);
        File.Move(temp, Path, overwrite: true);
    }

    /// <summary>
    /// The file opened for writing, created for its owner only (0600) when it isn't there: restricting it after it was
    /// created would leave a moment in which others could open it. A file that exists keeps its mode.
    /// </summary>
    private static FileStream Private(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    /// <summary>The newest runs first, of one automation or all (<paramref name="automation"/> null), at most <paramref name="limit"/>; a bad line is left out.</summary>
    public List<AutomationLogEntry> Read(string? automation = null, int limit = 200)
    {
        var result = new List<AutomationLogEntry>();
        string[] lines;
        try
        {
            if (!File.Exists(Path)) return result;
            lines = File.ReadAllLines(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }
        for (int i = lines.Length - 1; i >= 0 && result.Count < limit; i--)
        {
            if (lines[i].Length == 0) continue;
            AutomationLogEntry? entry;
            try { entry = JsonSerializer.Deserialize(lines[i], AutomationLogJsonContext.Default.AutomationLogEntry); }
            catch (JsonException) { continue; }
            if (entry is null || (automation is not null && entry.Automation != automation)) continue;
            result.Add(entry);
        }
        return result;
    }
}
