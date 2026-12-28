using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Cli;
using ErikTerm.App.Notifications;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>A session's running totals as an index file keeps them, to carry on where the last read stopped.</summary>
internal sealed class UsageTotalsState
{
    [JsonPropertyName("cost")] public double Cost { get; set; }
    [JsonPropertyName("duration_ms")] public long DurationMs { get; set; }
    [JsonPropertyName("api_duration_ms")] public long ApiDurationMs { get; set; }
    [JsonPropertyName("models")] public Dictionary<string, double> Models { get; set; } = [];
}

/// <summary>
/// What one session file (a Claude Code transcript, a Copilot CLI events file) added up to, and how far it was read: the
/// file only grows, so the next read starts at <see cref="Offset"/>. A file that shrank, or whose first bytes
/// (<see cref="Head"/>) changed, is read again from the start.
/// </summary>
internal sealed class UsageFileEntry
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("agent")] public string Agent { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>Bytes read: up to the end of the last complete line.</summary>
    [JsonPropertyName("offset")] public long Offset { get; set; }
    /// <summary>The file's size and last write time (UTC ticks) when it was read: the same again means nothing new.</summary>
    [JsonPropertyName("length")] public long Length { get; set; }
    [JsonPropertyName("mtime")] public long MtimeTicks { get; set; }
    /// <summary>A hash of the file's first <see cref="HeadLength"/> bytes.</summary>
    [JsonPropertyName("head")] public string Head { get; set; } = "";
    [JsonPropertyName("head_length")] public int HeadLength { get; set; }
    [JsonPropertyName("forked")] public bool Forked { get; set; }
    /// <summary>Claude Code: the time of the last dated line, and the session's last running totals.</summary>
    [JsonPropertyName("at")] public string? At { get; set; }
    [JsonPropertyName("before")] public UsageTotalsState? Before { get; set; }
    /// <summary>What the file spent each day (local time), as the ledger keeps a day; its Sessions is 1 for a day it spent on.</summary>
    [JsonPropertyName("days")] public Dictionary<string, AgentCostDay> Days { get; set; } = [];
}

internal sealed class UsageIndexFile
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    /// <summary>The first day the files held everything: before it, an agent may have cleaned up what was there.</summary>
    [JsonPropertyName("covered_from")] public string? CoveredFrom { get; set; }
    [JsonPropertyName("files")] public List<UsageFileEntry> Files { get; set; } = [];
    [JsonPropertyName("names")] public Dictionary<string, string>? Names { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(UsageIndexFile))]
internal sealed partial class UsageIndexJsonContext : JsonSerializerContext;

/// <summary>Where the agents keep their files (a folder per profile), and where erikterm keeps what it read from them.</summary>
internal sealed record UsagePaths(string Ledger, string Index, IReadOnlyList<string> ClaudeHomes, IReadOnlyList<string> CopilotHomes)
{
    public static UsagePaths ThisMachine() => new(AgentCostLedger.DefaultPath(), UsageIndex.DefaultPath(), AgentSessionFiles.ClaudeHomes(), AgentSessionFiles.CopilotHomes());
}

/// <summary>What the index holds, as of one read: nothing in it changes, so it can be used from any thread.</summary>
/// <param name="Known">The ids of the sessions the files have a cost for (a fork that spent nothing of its own included).</param>
/// <param name="CoveredFrom">The first day the files held everything (null: no files at all).</param>
/// <param name="Sessions">What each session's file says it spent on each day.</param>
/// <param name="Profiles">The Claude Code profile ("" the default one) of each of its sessions that has a file, with a cost or not.</param>
internal sealed record UsageSnapshot(IReadOnlyList<AgentCostDay> Days, IReadOnlySet<string> Known, DateOnly? CoveredFrom, IReadOnlyDictionary<string, string> Names,
    IReadOnlyDictionary<string, string> Profiles, IReadOnlyDictionary<string, IReadOnlyList<AgentCostDay>> Sessions, long Version)
{
    /// <summary>
    /// The days from <paramref name="first"/> (or <see cref="CoveredFrom"/>, if later) to <paramref name="last"/> as the files
    /// say, plus what the ledger counted for a session the files have no cost for: its file is gone, or doesn't say yet. An
    /// agent may write a session's cost only when it ends, so what the ledger saw it spend on earlier days goes to those
    /// days (Agents/UsageDays.cs).
    /// </summary>
    public (DateOnly From, List<AgentCostDay> Days) Rebuilt(AgentCostLedger ledger, DateOnly first, DateOnly last)
    {
        var from = CoveredFrom is { } covered && covered > first ? covered : first;
        string key = AgentCostLedger.DayKey(from);
        var days = new UsageDays(from, last, Days.Where(d => string.CompareOrdinal(d.Day, key) >= 0).Select(Copy));
        foreach (var s in ledger.SessionsByDay())
            if (Sessions.TryGetValue(s.Id, out var ofFile)) days.Redate(s, ofFile, Profiles.GetValueOrDefault(s.Id));
        var unknown = ledger.SessionsNotIn(Known, from, last).Select(s => new UsageDays.Unfiled(s, ProfileOf(s, ledger))).ToList();
        foreach (var s in unknown) days.AddDated(s);
        foreach (var s in unknown) days.AddUndated(s, day => ledger.Day(day).CostUsd);
        return (from, days.All());
    }

    /// <summary>The profile a session the ledger recorded was of: its file's folder says, else its status line did; null when neither.</summary>
    private string? ProfileOf(AgentCostSession s, AgentCostLedger ledger)
    {
        if (Profiles.TryGetValue(s.Id, out var ofFile)) return ofFile;
        if (AgentProfile.IsCopilot(s.Profile)) return null; // kept as the status line split the day (AgentCostLedger.KeepSplit)
        return s.Profile ?? (ledger.KnowsProfiles(s.Day!) ? "" : null);
    }

    /// <summary>Adds to the <paramref name="profile"/>'s part of the day.</summary>
    internal static void AddShare(AgentCostDay d, string profile, double cost, long apiDurationMs, IEnumerable<KeyValuePair<string, double>> models)
    {
        d.Profiles ??= new Dictionary<string, AgentCostShare>(StringComparer.Ordinal);
        if (!d.Profiles.TryGetValue(profile, out var share)) d.Profiles[profile] = share = new AgentCostShare();
        share.CostUsd += cost;
        share.ApiDurationMs += apiDurationMs;
        share.Models ??= new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, spent) in models) share.Models[key] = share.Models.GetValueOrDefault(key) + spent;
    }

    internal static AgentCostDay Copy(AgentCostDay d) => new()
    {
        Day = d.Day, CostUsd = d.CostUsd, DurationMs = d.DurationMs, ApiDurationMs = d.ApiDurationMs, Sessions = d.Sessions,
        Models = d.Models?.ToDictionary(m => m.Key, m => new AgentCostModel { CostUsd = m.Value.CostUsd }, StringComparer.Ordinal),
        SessionIds = d.SessionIds is null ? null : new HashSet<string>(d.SessionIds, StringComparer.Ordinal),
        Profiles = AgentCostLedger.CopyShares(d.Profiles),
    };
}

/// <summary>
/// What every session file of Claude Code and Copilot CLI spent each day, kept in <c>agent-usage-index.json</c> next to the
/// ledger. A refresh looks at each file's size and time and reads only what was added since (a full read of a month's
/// transcripts is some gigabytes); what a file added up to stays when the agent cleans the file up. Not thread-safe: one
/// refresh at a time (Agents/UsageIndexService.cs).
/// </summary>
internal sealed class UsageIndex
{
    public const string FileName = "agent-usage-index.json";
    private const long MaxFileBytes = 64L << 20;
    private const int HeadBytes = 4096;

    private readonly Dictionary<string, UsageFileEntry> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private DateOnly? _coveredFrom;
    private long _version;

    /// <summary>Something was read since the last <see cref="Save"/>.</summary>
    public bool Dirty { get; private set; }

    public static string DefaultPath() => Path.Combine(Path.GetDirectoryName(AgentCostLedger.DefaultPath())!, FileName);

    // ---- The file ----------------------------------------------------------------------------

    /// <summary>The saved index; an empty one when the file is missing, too large or malformed (it is read again from the files).</summary>
    public static UsageIndex Load(string path)
    {
        var index = new UsageIndex();
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes) return index;
            var file = JsonSerializer.Deserialize(File.ReadAllText(path), UsageIndexJsonContext.Default.UsageIndexFile);
            if (file is { Version: 1 }) index.Take(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* read the files again */ }
        return index;
    }

    private void Take(UsageIndexFile file)
    {
        foreach (var e in file.Files ?? [])
            if (e is not null && e.Path.Length > 0 && e.Id.Length > 0 && e.Offset >= 0 && e.Days is not null) _files[e.Path] = e;
        foreach (var (key, name) in file.Names ?? []) _names[key] = name;
        if (DateOnly.TryParseExact(file.CoveredFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var covered)) _coveredFrom = covered;
        _version++;
    }

    public void Save(string path)
    {
        var file = new UsageIndexFile
        {
            CoveredFrom = _coveredFrom is { } c ? AgentCostLedger.DayKey(c) : null,
            Files = [.. _files.Values.OrderBy(e => e.Path, StringComparer.Ordinal)],
            Names = _names.Count > 0 ? new Dictionary<string, string>(_names, StringComparer.Ordinal) : null,
        };
        PreferencesStore.WriteAtomic(path, JsonSerializer.Serialize(file, UsageIndexJsonContext.Default.UsageIndexFile));
        Dirty = false;
    }

    // ---- Refreshing --------------------------------------------------------------------------

    /// <summary>
    /// Reads what the session files hold that is new: every file written since <paramref name="since"/> that the index doesn't
    /// have, and what was added to those it has. Claude Code's top-level <c>projects/*/*.jsonl</c> (a subagent's own files are
    /// in its parent's folder, and its cost is in the parent's totals) and Copilot CLI's <c>session-state/*/events.jsonl</c>.
    /// Every profile's folder is read. Days are in <paramref name="zone"/>. True when the index changed.
    /// </summary>
    public bool Refresh(UsagePaths paths, DateOnly since, TimeZoneInfo zone, CancellationToken cancel = default)
    {
        var sinceTime = since.ToDateTime(TimeOnly.MinValue);
        var oldest = DateTime.MaxValue;
        bool changed = false;
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, id, agent) in Candidates(paths, aliases))
        {
            cancel.ThrowIfCancellationRequested();
            var written = File.GetLastWriteTime(path);
            if (written < oldest) oldest = written;
            if (AgentResume.IsSessionId(id)) changed |= Update(path, id, agent, written, sinceTime, zone);
        }
        changed |= Cover(oldest, since, zone);
        changed |= DropAliases(aliases);
        changed |= Forget(since.AddDays(-AgentCostLedger.KeepDays));
        if (changed) { Dirty = true; _version++; }
        return changed;
    }

    /// <summary>Drops what files that are gone spent before <paramref name="cutoff"/>, the days the ledger no longer keeps.</summary>
    private bool Forget(DateOnly cutoff)
    {
        string oldest = AgentCostLedger.DayKey(cutoff);
        var gone = _files.Values.Where(e => !File.Exists(e.Path) && e.Days.Keys.All(k => string.CompareOrdinal(k, oldest) < 0)).Select(e => e.Path).ToList();
        foreach (string path in gone) _files.Remove(path);
        return gone.Count > 0;
    }

    /// <summary>Drops what was read through a folder that is now only another name for one that is read itself.</summary>
    private bool DropAliases(HashSet<string> aliases)
    {
        var twice = aliases.Count == 0 ? [] : _files.Keys.Where(path => aliases.Contains(Path.GetDirectoryName(path) ?? "")).ToList();
        foreach (string path in twice) _files.Remove(path);
        return twice.Count > 0;
    }

    private static IEnumerable<(string Path, string Id, string Agent)> Candidates(UsagePaths paths, HashSet<string> aliases)
    {
        foreach (string p in paths.ClaudeHomes.SelectMany(home => Files(Path.Combine(home, "projects"), "*.jsonl", aliases)))
            yield return (p, Path.GetFileNameWithoutExtension(p), AgentSessionFiles.ClaudeAgent);
        foreach (string p in paths.CopilotHomes.SelectMany(home => Files(Path.Combine(home, "session-state"), "events.jsonl", aliases)))
            yield return (p, Path.GetFileName(Path.GetDirectoryName(p)) ?? "", AgentSessionFiles.CopilotAgent);
    }

    private static List<string> Files(string root, string files, HashSet<string> aliases)
    {
        try
        {
            var folders = AgentSessionFiles.SessionFolders(root, out var others);
            aliases.UnionWith(others.Select(d => d.FullName));
            return folders.SelectMany(d => Directory.EnumerateFiles(d.FullName, files)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The first day the files hold everything: not before the oldest file, nor before the day the index was asked to read from.</summary>
    private bool Cover(DateTime oldest, DateOnly since, TimeZoneInfo zone)
    {
        if (oldest == DateTime.MaxValue) return false;
        var oldestDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(oldest), zone).DateTime);
        var covered = oldestDay > since ? oldestDay : since;
        if (_coveredFrom is { } known && known <= covered) return false;
        _coveredFrom = covered;
        return true;
    }

    private bool Update(string path, string id, string agent, DateTime written, DateTime since, TimeZoneInfo zone)
    {
        long length;
        try { length = new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        _files.TryGetValue(path, out var entry);
        if (entry is not null && entry.Length == length && entry.MtimeTicks == written.ToUniversalTime().Ticks) return false;
        if (entry is not null && !Continues(path, entry, length)) { _files.Remove(path); entry = null; }
        if (entry is null && written < since) return false;
        entry ??= new UsageFileEntry { Path = path, Agent = agent, Id = id, Forked = agent == AgentSessionFiles.ClaudeAgent && TranscriptFork.ParentOf(path, id) is not null };
        try { Read(entry, written, zone); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        _files[path] = entry;
        return true;
    }

    /// <summary>The file only grew since it was read up to the entry's offset: not shorter, the same start.</summary>
    private static bool Continues(string path, UsageFileEntry entry, long length)
    {
        if (length < entry.Offset) return false;
        if (entry.HeadLength == 0) return entry.Offset == 0;
        try { return Head(path, entry.HeadLength) == entry.Head; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Read(UsageFileEntry entry, DateTime written, TimeZoneInfo zone)
    {
        long mtime = written.ToUniversalTime().Ticks;
        void Spend(UsageStep step) => Add(entry, step, zone);
        long end, length;
        if (entry.Agent == AgentSessionFiles.ClaudeAgent)
        {
            var reader = new UsageRebuild.ClaudeReader(entry.Id, entry.Forked, ParseTime(entry.At), ToTotals(entry.Before));
            end = UsageRebuild.ReadLines(entry.Path, entry.Offset, line => reader.Line(line, Spend), out length);
            entry.At = reader.Time?.ToString("o", CultureInfo.InvariantCulture);
            entry.Before = FromTotals(reader.Before);
        }
        else
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            end = UsageRebuild.ReadLines(entry.Path, entry.Offset, line => { if (UsageRebuild.CopilotLine(line, names) is { } step) Spend(step); }, out length);
            foreach (var (key, name) in names) _names[key] = name;
        }
        (entry.Offset, entry.Length, entry.MtimeTicks) = (end, length, mtime);
        entry.HeadLength = (int)Math.Min(end, HeadBytes);
        entry.Head = entry.HeadLength > 0 ? Head(entry.Path, entry.HeadLength) : "";
    }

    private static void Add(UsageFileEntry entry, UsageStep step, TimeZoneInfo zone)
    {
        string key = AgentCostLedger.DayKey(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(step.At, zone).DateTime));
        if (!entry.Days.TryGetValue(key, out var day)) entry.Days[key] = day = new AgentCostDay { Day = key };
        day.CostUsd += step.CostUsd;
        day.DurationMs += step.DurationMs;
        day.ApiDurationMs += step.ApiDurationMs;
        if (step.CostUsd > 0) day.Sessions = 1;
        if (step.Models.Count == 0) return;
        day.Models ??= new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
        foreach (var (id, cost) in step.Models)
        {
            if (!day.Models.TryGetValue(id, out var m)) day.Models[id] = m = new AgentCostModel();
            m.CostUsd += cost;
        }
    }

    private static DateTimeOffset? ParseTime(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;

    private static UsageTotals? ToTotals(UsageTotalsState? s) =>
        s is null ? null : new UsageTotals(DateTimeOffset.MinValue, s.Cost, s.DurationMs, s.ApiDurationMs, s.Models);

    private static UsageTotalsState? FromTotals(UsageTotals? t) =>
        t is null ? null : new UsageTotalsState { Cost = t.CostUsd, DurationMs = t.DurationMs, ApiDurationMs = t.ApiDurationMs, Models = new Dictionary<string, double>(t.Models, StringComparer.Ordinal) };

    /// <summary>A hash of a file's first bytes (FNV-1a): only to tell a file that was replaced from one that grew.</summary>
    private static string Head(string path, int count)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[count];
        int got = f.ReadAtLeast(bytes, count, throwOnEndOfStream: false);
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < got; i++) hash = (hash ^ bytes[i]) * 1099511628211UL;
        return got.ToString(CultureInfo.InvariantCulture) + ":" + hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    // ---- What it holds -----------------------------------------------------------------------

    /// <summary>
    /// One file per session, the one read furthest: a session's file moves with its project's folder, and what was read
    /// under the old name stays (a file that is gone keeps what it added up to).
    /// </summary>
    private IEnumerable<UsageFileEntry> OnePerSession() => _files.Values.GroupBy(e => (e.Agent, e.Id))
        .Select(same => same.OrderByDescending(e => e.Offset).ThenByDescending(e => e.MtimeTicks).ThenBy(e => e.Path, StringComparer.Ordinal).First());

    /// <summary>Each day's totals over every session, which sessions have anything, and the models' names.</summary>
    public UsageSnapshot Snapshot()
    {
        var days = new Dictionary<string, AgentCostDay>(StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        var profiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var sessions = new Dictionary<string, IReadOnlyList<AgentCostDay>>(StringComparer.Ordinal);
        foreach (var e in OnePerSession())
        {
            string? profile = ProfileOf(e);
            if (profile is not null) profiles[e.Id] = profile;
            if (e.Days.Count > 0 || e.Before is not null) known.Add(e.Id); // a fork with nothing of its own yet still has its file
            if (e.Days.Count > 0) sessions[e.Id] = [.. e.Days.Values.Select(UsageSnapshot.Copy)];
            foreach (var (key, d) in e.Days) Sum(days, key, d, e.Id, profile);
        }
        return new UsageSnapshot([.. days.Values.OrderBy(d => d.Day, StringComparer.Ordinal)], known, _coveredFrom, new Dictionary<string, string>(_names, StringComparer.Ordinal),
            profiles, sessions, _version);
    }

    /// <summary>
    /// The profile of a Claude Code transcript, from the folder it is in (<c>HOME/projects/FOLDER/ID.jsonl</c>); "" the
    /// default one. Null for Copilot CLI: its folder doesn't say which account a session was of.
    /// </summary>
    private static string? ProfileOf(UsageFileEntry e)
    {
        if (e.Agent != AgentSessionFiles.ClaudeAgent) return null;
        string? home = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(e.Path)));
        return AgentProfile.FromConfigDir(home, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "";
    }

    private static void Sum(Dictionary<string, AgentCostDay> days, string key, AgentCostDay d, string session, string? profile)
    {
        if (!days.TryGetValue(key, out var sum)) days[key] = sum = new AgentCostDay { Day = key };
        sum.CostUsd += d.CostUsd;
        sum.DurationMs += d.DurationMs;
        sum.ApiDurationMs += d.ApiDurationMs;
        sum.Sessions += d.Sessions;
        if (d.Sessions > 0) (sum.SessionIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(session);
        if (profile is not null && d.CostUsd > 0)
            UsageSnapshot.AddShare(sum, profile, d.CostUsd, d.ApiDurationMs, (d.Models ?? []).Select(m => KeyValuePair.Create(m.Key, m.Value.CostUsd)));
        if (d.Models is null) return;
        sum.Models ??= new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
        foreach (var (id, m) in d.Models)
        {
            if (!sum.Models.TryGetValue(id, out var s)) sum.Models[id] = s = new AgentCostModel();
            s.CostUsd += m.CostUsd;
        }
    }
}
