using System.Text.Json;
using System.Text.Json.Serialization;

namespace ErikTerm.App.Automations;

/// <summary>How a run of an automation went, as the Agents list shows it.</summary>
internal enum AutomationRunState { Starting, Working, Waiting, Done, Exited, Closed, Failed, Skipped }

/// <summary>One run: the slot it was for, when it started, how it went and what it cost.</summary>
internal sealed class AutomationRun
{
    /// <summary>The scheduled time it ran for (Unix ms); a Run Now run: when it was asked for.</summary>
    [JsonPropertyName("slot")] public long Slot { get; set; }
    [JsonPropertyName("started")] public long Started { get; set; }
    [JsonPropertyName("state")] public AutomationRunState State { get; set; }
    /// <summary>Why it was skipped or failed, or the agent's last message.</summary>
    [JsonPropertyName("detail")] public string? Detail { get; set; }
    [JsonPropertyName("cost_usd")] public double? CostUsd { get; set; }
    [JsonPropertyName("branch")] public string? Branch { get; set; }
    /// <summary>The erikterm process that runs it: another process's run in progress isn't overlapped either.</summary>
    [JsonPropertyName("pid")] public int Pid { get; set; }
    /// <summary>It waited on you at some point (a question, a permission), for the run squares in Agent Usage.</summary>
    [JsonPropertyName("waited")] public bool? Waited { get; set; }
    /// <summary>Why it was skipped, as a word ("busy", "repo", "limit", "budget"), so the same reason isn't announced every slot.</summary>
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    /// <summary>It changed nothing, and its tab, worktree and branch were removed (cleanup).</summary>
    [JsonPropertyName("cleaned")] public bool? Cleaned { get; set; }
    /// <summary>When it ended (Unix ms); null while it runs, and for a run recorded before this was kept.</summary>
    [JsonPropertyName("ended")] public long? Ended { get; set; }
    /// <summary>The Issues &amp; PRs item a triggered run was for: its URL.</summary>
    [JsonPropertyName("item")] public string? Item { get; set; }
    /// <summary>on_change: the draft pull request it opened, or the branch it pushed (a URL or "pushed").</summary>
    [JsonPropertyName("published")] public string? Published { get; set; }

    [JsonIgnore] public bool InProgress => State is AutomationRunState.Starting or AutomationRunState.Working or AutomationRunState.Waiting;
}

/// <summary>What erikterm keeps about one automation between runs (by name).</summary>
internal sealed class AutomationRecord
{
    /// <summary>When erikterm first saw it, or saw it enabled again: slots before this were never due.</summary>
    [JsonPropertyName("since")] public long Since { get; set; }
    /// <summary>Enable or Disable… from the palette; null: the config's enabled. Dropped when the config's value changes.</summary>
    [JsonPropertyName("enabled")] public bool? Enabled { get; set; }
    /// <summary>The config's enabled when <see cref="Enabled"/> was set.</summary>
    [JsonPropertyName("enabled_in_config")] public bool? EnabledInConfig { get; set; }
    [JsonPropertyName("last_run")] public AutomationRun? LastRun { get; set; }
    /// <summary>The runs before <see cref="LastRun"/>, oldest first, at most <see cref="HistoryKept"/> (without their detail and branch).</summary>
    [JsonPropertyName("history")] public List<AutomationRun>? History { get; set; }

    public const int HistoryKept = 24;

    /// <summary>The runs to show, oldest first: the history and the last run, at most <paramref name="count"/>.</summary>
    public List<AutomationRun> Recent(int count)
    {
        var all = new List<AutomationRun>(History ?? []);
        if (LastRun is not null) all.Add(LastRun);
        return all.Count <= count ? all : all.GetRange(all.Count - count, count);
    }

    /// <summary>Moves <see cref="LastRun"/> into the history, for a new run to take its place.</summary>
    public void Archive()
    {
        if (LastRun is not { } run) return;
        History ??= [];
        History.Add(new AutomationRun
        {
            Slot = run.Slot, Started = run.Started, State = run.State, CostUsd = run.CostUsd, Waited = run.Waited, Pid = run.Pid, Cleaned = run.Cleaned, Ended = run.Ended,
            Published = run.Published,
        });
        if (History.Count > HistoryKept) History.RemoveRange(0, History.Count - HistoryKept);
    }
    /// <summary>The last slot that was skipped (the repository was gone, the previous run still going); kept apart so a run in progress stays known.</summary>
    [JsonPropertyName("skipped")] public AutomationRun? Skipped { get; set; }
    /// <summary>The latest slot that passed without a run (erikterm wasn't running, or the computer slept).</summary>
    [JsonPropertyName("missed")] public long? Missed { get; set; }

    /// <summary>trigger: the items already seen ("owner/name#12"), newest last, so none starts a run twice; null until first looked.</summary>
    [JsonPropertyName("seen")] public List<string>? Seen { get; set; }
    public const int SeenKept = 300;

    /// <summary>trigger: the local day (days since year 1) the count below is for, and how many triggered runs started on it (max_triggered_day).</summary>
    [JsonPropertyName("triggered_day")] public long? TriggeredDay { get; set; }
    [JsonPropertyName("triggered_runs")] public int TriggeredRuns { get; set; }

    public void MarkSeen(string key)
    {
        Seen ??= [];
        if (Seen.Contains(key)) return;
        Seen.Add(key);
        if (Seen.Count > SeenKept) Seen.RemoveRange(0, Seen.Count - SeenKept);
    }
}

internal sealed class AutomationStateFile
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("automations")] public Dictionary<string, AutomationRecord> Automations { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AutomationStateFile))]
internal sealed partial class AutomationJsonContext : JsonSerializerContext;

/// <summary>
/// automations.json next to preferences.json ($XDG_STATE_HOME/erikterm), 0600, written atomically. Every write reads the
/// file again and changes only one automation's record, so two erikterm processes don't undo each other's runs. A
/// slot is claimed with a file created exclusively in automation-claims/, so only one process runs it.
/// </summary>
internal sealed class AutomationStore(string path)
{
    public const string FileName = "automations.json";
    private const long ClaimsKeptMs = 3L * 24 * 3600 * 1000;

    public string Path { get; } = path;

    public static string DefaultPath() => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Notifications.PreferencesStore.DefaultPath())!, FileName);

    /// <summary>The stored state; empty when the file is missing, unreadable, too large or malformed.</summary>
    public AutomationStateFile Load()
    {
        try
        {
            if (!File.Exists(Path) || new FileInfo(Path).Length > 1 << 20) return new AutomationStateFile();
            var file = JsonSerializer.Deserialize(File.ReadAllText(Path), AutomationJsonContext.Default.AutomationStateFile) ?? new AutomationStateFile();
            file.Automations ??= [];
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AutomationStateFile();
        }
    }

    /// <summary>Re-reads the file, puts <paramref name="record"/> in for <paramref name="name"/>, and saves; false (said on stderr) when it can't.</summary>
    public bool Save(string name, AutomationRecord record)
    {
        try
        {
            var file = Load();
            file.Automations[name] = record;
            string? dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) StateFolder.Ensure(dir);
            string temp = Path + ".tmp";
            using (var writer = new StreamWriter(Private(temp, FileMode.Create)))
                writer.Write(JsonSerializer.Serialize(file, AutomationJsonContext.Default.AutomationStateFile));
            File.Move(temp, Path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"erikterm: can't save {Path}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// True for the one process that gets to run <paramref name="name"/>'s slot <paramref name="slot"/> (Unix ms). When the
    /// claim can't be written at all, the run goes ahead: one process is the usual case.
    /// </summary>
    public bool Claim(string name, long slot, long now)
    {
        string? state = System.IO.Path.GetDirectoryName(Path);
        string dir = System.IO.Path.Combine(state ?? ".", "automation-claims");
        try
        {
            if (string.IsNullOrEmpty(state)) StateFolder.Ensure(dir); // a bare file name: no state folder to make first
            else StateFolder.Ensure(state, "automation-claims");
            PruneClaims(dir, now);
            Private(System.IO.Path.Combine(dir, $"{name}-{slot}"), FileMode.CreateNew).Dispose(); // created empty: the file is the claim
            return true;
        }
        catch (IOException) when (File.Exists(System.IO.Path.Combine(dir, $"{name}-{slot}")))
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"erikterm: can't claim the run of {name}: {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// The file opened for writing, created for its owner only (0600): restricting it after it was created would
    /// leave a moment in which others could open it.
    /// </summary>
    private static FileStream Private(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static void PruneClaims(string dir, long now)
    {
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles().Where(f => now - new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() > ClaimsKeptMs))
            file.Delete();
    }
}
