using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Agents;

/// <summary>
/// One status line report of a session's running totals; a null value leaves the stored one as it was.
/// <paramref name="ForkedFrom"/> is the session this one was forked from, whose totals it carries on from.
/// </summary>
internal readonly record struct AgentCostReport(double? CostUsd, long? DurationMs, long? ApiDurationMs, string? ForkedFrom = null);

/// <summary>What one model cost: an estimate in dollars, never the agent's own figure.</summary>
internal sealed class AgentCostModel
{
    [JsonPropertyName("cost_usd")] public double CostUsd { get; set; }
}

/// <summary>What the agents spent on one local day.</summary>
internal sealed class AgentCostDay
{
    /// <summary>yyyy-MM-dd, local time.</summary>
    [JsonPropertyName("day")] public string Day { get; set; } = "";
    [JsonPropertyName("cost_usd")] public double CostUsd { get; set; }
    /// <summary>Wall-clock session time (cost.total_duration_ms).</summary>
    [JsonPropertyName("duration_ms")] public long DurationMs { get; set; }
    /// <summary>Time spent waiting for the model (cost.total_api_duration_ms): how long the agents actually worked.</summary>
    [JsonPropertyName("api_duration_ms")] public long ApiDurationMs { get; set; }
    /// <summary>Sessions that spent something that day.</summary>
    [JsonPropertyName("sessions")] public int Sessions { get; set; }
    /// <summary>
    /// The day's cost per agent and model, keyed "copilot-cli/claude-sonnet-5-5" (<see cref="AgentCostLedger.ModelKey"/>:
    /// GitHub Copilot CLI runs Claude models too), estimates, see <see cref="AgentCostLedger.RecordModels"/>; null, and left
    /// out of the file, when nothing was recorded per model. A file from before this field reads as null.
    /// </summary>
    [JsonPropertyName("models")] public Dictionary<string, AgentCostModel>? Models { get; set; }
}

/// <summary>A session's running totals as last reported, so the next report adds only what is new.</summary>
internal sealed class AgentCostSession
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("cost_usd")] public double CostUsd { get; set; }
    [JsonPropertyName("duration_ms")] public long DurationMs { get; set; }
    [JsonPropertyName("api_duration_ms")] public long ApiDurationMs { get; set; }
    /// <summary>Its running totals per model id as last recorded; null (left out of the file) when none were.</summary>
    [JsonPropertyName("models")] public Dictionary<string, AgentCostModel>? Models { get; set; }
    /// <summary>Cost counted on a day but not yet split over its models (<see cref="AgentCostLedger.RecordModels"/>); left out while 0.</summary>
    [JsonPropertyName("unsplit_usd"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double UnsplitUsd { get; set; }
    /// <summary>The last day it spent something (yyyy-MM-dd), for the day's session count.</summary>
    [JsonPropertyName("day")] public string? Day { get; set; }
    /// <summary>When it last reported, Unix ms.</summary>
    [JsonPropertyName("seen")] public long Seen { get; set; }
}

internal sealed class AgentCostFile
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("days")] public List<AgentCostDay> Days { get; set; } = [];
    [JsonPropertyName("sessions")] public List<AgentCostSession> Sessions { get; set; } = [];
    /// <summary>
    /// Each per-model key's name as its agent shows it ("copilot-cli/gpt-5.4" → "GPT-5.4"), for the days' models; null
    /// (left out) when there are none. A file from before this field reads as null.
    /// </summary>
    [JsonPropertyName("names")] public Dictionary<string, string>? Names { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentCostFile))]
internal sealed partial class AgentCostJsonContext : JsonSerializerContext;

/// <summary>A sum over some days.</summary>
internal readonly record struct AgentCostTotals(double CostUsd, long DurationMs, long ApiDurationMs, int Sessions);

/// <summary>
/// What coding agents spent per day, kept across restarts in <c>$XDG_STATE_HOME/erikterm/agent-usage.json</c> (Windows
/// <c>%LOCALAPPDATA%\erikterm</c>; 0600, written atomically). Claude Code's status line reports a session's running
/// totals, so each session's last totals are kept too and a report adds only the difference to today: a session is never
/// counted twice and one resumed later (same id) carries on. A forked session starts with its parent's totals, which are
/// not new. A total that fell to near 0 started again and all of it is new; one that went down less (a resume that restores
/// an older total) adds nothing and counts from there. GitHub Copilot CLI's cost estimated from AI credits goes into the cost like Claude Code's (its legacy
/// premium requests aren't kept; a file that has them loads without them). Per model, each day also keeps the estimated
/// cost of every agent's models (<see cref="RecordModels"/>, from the agents' own files): the cost counted for a session,
/// split over its models. Bounded: <see cref="KeepDays"/> days
/// (13 months, for this month and last month's totals), and sessions not seen for <see cref="SessionKeepDays"/> days or past
/// <see cref="MaxSessions"/> dropped, the oldest first; only daily records are kept, so the file stays small.
/// Saving merges with the file, so two erikterm processes add up instead of overwriting each other. Main thread only.
/// </summary>
internal sealed class AgentCostLedger
{
    public const string FileName = "agent-usage.json";
    /// <summary>Days kept: 13 months and a bit, so last month is whole on any day of this one.</summary>
    public const int KeepDays = 400;
    /// <summary>A session's last totals are kept this long: enough to resume it without counting it twice.</summary>
    public const int SessionKeepDays = 35;
    public const int MaxSessions = 400, MaxIdLength = 128;
    /// <summary>Models kept per day and per session (the most expensive), and the longest model id kept.</summary>
    public const int MaxModels = 16, MaxModelIdLength = 96, MaxNames = 128;
    private const long MaxFileBytes = 1 << 20;

    private readonly Dictionary<string, AgentCostDay> _days = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentCostSession> _sessions = new(StringComparer.Ordinal);
    /// <summary>What this process added since the last save: added to the file's days on save.</summary>
    private readonly Dictionary<string, AgentCostDay> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <summary>Something was recorded since the last <see cref="Save"/>.</summary>
    public bool Dirty { get; private set; }
    /// <summary>When the last change was recorded (Environment.TickCount64), for a debounced save.</summary>
    public long ChangedAt { get; private set; }

    public int SessionCount => _sessions.Count;

    public static string DefaultPath() => Path.Combine(Path.GetDirectoryName(PreferencesStore.DefaultPath())!, FileName);

    public static string DayKey(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A status line report: the session's running cost and durations. Null values are left as they were. False when nothing changed (no session id, or the same totals again).
    /// </summary>
    public bool Record(string? sessionId, AgentCostReport report, DateOnly today, long unixMs, long now)
    {
        var (costUsd, durationMs, apiDurationMs, forkedFrom) = report;
        if (!AcceptableId(sessionId)) return false;
        bool known = _sessions.TryGetValue(sessionId!, out var s);
        s ??= NewSession(sessionId!, forkedFrom, report);
        double cost = Valid(costUsd) ?? s.CostUsd;
        long duration = durationMs is >= 0 ? durationMs.Value : s.DurationMs;
        long api = apiDurationMs is >= 0 ? apiDurationMs.Value : s.ApiDurationMs;

        var delta = new AgentCostDay
        {
            CostUsd = Delta(s.CostUsd, cost), DurationMs = (long)Delta(s.DurationMs, duration), ApiDurationMs = (long)Delta(s.ApiDurationMs, api),
        };
        bool spent = delta.CostUsd > 0;
#pragma warning disable S1244 // Exact change detection: any difference from the stored running total means it was reported anew.
        bool changed = !known || spent || delta.DurationMs != 0 || delta.ApiDurationMs != 0 || cost != s.CostUsd;
#pragma warning restore S1244
        if (spent || delta.DurationMs > 0 || delta.ApiDurationMs > 0)
        {
            string key = DayKey(today);
            bool newToday = s.Day != key && spent;
            Add(_days, key, delta, newToday);
            Add(_pending, key, delta, newToday);
            if (newToday) s.Day = key;
        }
        (s.CostUsd, s.DurationMs, s.ApiDurationMs, s.Seen) = (cost, duration, api, unixMs);
        s.UnsplitUsd += delta.CostUsd;
        _sessions[s.Id] = s;
        if (changed) { Dirty = true; ChangedAt = now; }
        return changed;
    }

    /// <summary>
    /// What a session not seen before starts from: nothing, or for a fork of a known session what it carried over from it
    /// (the parent's totals, as far as this first report reaches them).
    /// </summary>
    private AgentCostSession NewSession(string id, string? forkedFrom, AgentCostReport report)
    {
        var s = new AgentCostSession { Id = id };
        if (forkedFrom is null || !_sessions.TryGetValue(forkedFrom, out var parent)) return s;
        s.CostUsd = Math.Min(parent.CostUsd, Valid(report.CostUsd) ?? 0);
        s.DurationMs = Math.Clamp(report.DurationMs ?? 0, 0, Math.Max(0, parent.DurationMs));
        s.ApiDurationMs = Math.Clamp(report.ApiDurationMs ?? 0, 0, Math.Max(0, parent.ApiDurationMs));
        double share = parent.CostUsd > 0 ? s.CostUsd / parent.CostUsd : 0;
        s.Models = parent.Models?.ToDictionary(m => m.Key, m => new AgentCostModel { CostUsd = m.Value.CostUsd * share }, StringComparer.Ordinal);
        return s;
    }

    /// <summary>
    /// A session's running totals per model (<see cref="ModelCosts.Of"/>, from the files of <paramref name="agent"/>, an id
    /// as Agents/AgentSessionFiles.cs has them). What <see cref="Record"/> counted for the session and hasn't been split yet
    /// goes to today's totals per agent and model (<see cref="ModelKey"/>), in proportion to what each model grew by since
    /// last time (to their totals when none did). So the models never add up to more than the days do: a session's earlier
    /// history, or a total that moves about, adds nothing. At most <see cref="MaxModels"/> models. False when nothing was added.
    /// </summary>
    public bool RecordModels(string? sessionId, string agent, IReadOnlyList<ModelCost> costs, DateOnly today, long now)
    {
        if (!AcceptableId(sessionId) || !_sessions.TryGetValue(sessionId!, out var s)) return false;
        bool named = RememberNames(agent, costs);
        var after = ModelTotals(agent, costs);
        var weights = Weights(s.Models, after);
        double sum = weights.Values.Sum();
        if (after.Count > 0) s.Models = after;
        if (s.UnsplitUsd <= Tolerance || sum <= Tolerance)
        {
            if (named) { Dirty = true; ChangedAt = now; }
            return false;
        }
        var split = weights.Where(w => w.Value > 0)
            .ToDictionary(w => w.Key, w => new AgentCostModel { CostUsd = s.UnsplitUsd * w.Value / sum }, StringComparer.Ordinal);
        s.UnsplitUsd = 0;
        string key = DayKey(today);
        var day = new AgentCostDay { Models = split };
        Add(_days, key, day, false);
        Add(_pending, key, day, false);
        Dirty = true;
        ChangedAt = now;
        return true;
    }

    /// <summary>What each model grew by from <paramref name="before"/>; their totals when none grew.</summary>
    private static Dictionary<string, double> Weights(Dictionary<string, AgentCostModel>? before, Dictionary<string, AgentCostModel> after)
    {
        var grown = after.ToDictionary(m => m.Key, m => Math.Max(0, m.Value.CostUsd - (before?.GetValueOrDefault(m.Key)?.CostUsd ?? 0)), StringComparer.Ordinal);
        return grown.Values.Sum() > Tolerance ? grown : after.ToDictionary(m => m.Key, m => m.Value.CostUsd, StringComparer.Ordinal);
    }

    /// <summary>Amounts closer to 0 than this are nothing (floating-point sums).</summary>
    private const double Tolerance = 1e-9;

    /// <summary>The models worth keeping, by <see cref="ModelKey"/>: a usable id, something spent, the <see cref="MaxModels"/> most expensive.</summary>
    private static Dictionary<string, AgentCostModel> ModelTotals(string agent, IReadOnlyList<ModelCost> costs)
    {
        var models = new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
        foreach (var c in costs.OrderByDescending(c => c.CostUsd ?? 0))
        {
            double cost = Valid(c.CostUsd) ?? 0;
            string key = ModelKey(agent, c.Model);
            if (models.Count >= MaxModels || !AcceptableModel(key) || cost <= 0) continue;
            if (models.TryGetValue(key, out var m)) m.CostUsd += cost;
            else models[key] = new AgentCostModel { CostUsd = cost };
        }
        return models;
    }

    /// <summary>Keeps each model's name as its agent shows it (<see cref="ModelName"/>); true when one is new or changed.</summary>
    private bool RememberNames(string agent, IReadOnlyList<ModelCost> costs)
    {
        bool changed = false;
        foreach (var c in costs)
        {
            string key = ModelKey(agent, c.Model);
            if (!AcceptableModel(key) || !AcceptableName(c.Name) || _names.GetValueOrDefault(key) == c.Name) continue;
            if (!_names.ContainsKey(key) && _names.Count >= MaxNames) continue;
            _names[key] = c.Name;
            changed = true;
        }
        return changed;
    }

    private static bool AcceptableName(string? name) => name is { Length: > 0 and <= MaxModelIdLength } && !name.Any(char.IsControl);

    /// <summary>A per-model key's name as its agent shows it ("GPT-5.4", "Claude Sonnet 5.5"), or null when none was recorded.</summary>
    public string? ModelName(string key) => _names.GetValueOrDefault(key);

    /// <summary>A model's key in the file: the agent's id and the model's, "copilot-cli/claude-sonnet-5-5".</summary>
    public static string ModelKey(string agent, string model) => agent + "/" + model;

    /// <summary>A key's agent and model (<see cref="ModelKey"/>); null for one that isn't "agent/model".</summary>
    public static (string Agent, string Model)? SplitKey(string key)
    {
        int slash = key.IndexOf('/');
        return slash > 0 && slash < key.Length - 1 ? (key[..slash], key[(slash + 1)..]) : null;
    }

    private static bool AcceptableModel(string? key) =>
        key is { Length: > 0 and <= MaxModelIdLength } && !key.Any(char.IsControl) && SplitKey(key) is not null;

    /// <summary>A file's per-model amounts that make sense (a usable id, finite, not negative); null when none do.</summary>
    private static Dictionary<string, AgentCostModel>? CleanModels(Dictionary<string, AgentCostModel>? models)
    {
        if (models is null) return null;
        var clean = new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
        foreach (var (id, m) in models)
            if (clean.Count < MaxModels && AcceptableModel(id) && m is not null && Valid(m.CostUsd) is not null)
                clean[id] = m;
        return clean.Count > 0 ? clean : null;
    }

    /// <summary>A running total as reported: finite and not negative, else null.</summary>
    private static double? Valid(double? total) => total is { } v && double.IsFinite(v) && v >= 0 ? v : null;

    /// <summary>
    /// What is new since <paramref name="before"/>: the difference. A total that fell to near 0 started again, so all of it
    /// is new; one that went down less is an older total restored, already counted.
    /// </summary>
    private static double Delta(double before, double after)
    {
        if (after >= before) return after - before;
        return after < before * RestartBelow ? after : 0;
    }

    /// <summary>A total under this share of the last one started again.</summary>
    private const double RestartBelow = 0.1;

    private static bool AcceptableId(string? id) => id is { Length: > 0 and <= MaxIdLength } && !id.Any(char.IsControl);

    /// <summary>Adds <paramref name="delta"/>'s amounts (not its session count) to the day <paramref name="key"/>.</summary>
    private static void Add(Dictionary<string, AgentCostDay> days, string key, AgentCostDay delta, bool newSession)
    {
        if (!days.TryGetValue(key, out var d)) days[key] = d = new AgentCostDay { Day = key };
        d.CostUsd += delta.CostUsd;
        d.DurationMs += delta.DurationMs;
        d.ApiDurationMs += delta.ApiDurationMs;
        if (newSession) d.Sessions++;
        if (delta.Models is { } models) AddModels(d, models);
    }

    private static void AddModels(AgentCostDay d, Dictionary<string, AgentCostModel> models)
    {
        d.Models ??= new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
        foreach (var (id, m) in models)
        {
            if (!d.Models.TryGetValue(id, out var day))
            {
                if (d.Models.Count >= MaxModels) continue;
                d.Models[id] = day = new AgentCostModel();
            }
            day.CostUsd += m.CostUsd;
        }
    }

    /// <summary>
    /// What erikterm recorded one session costing (its last reported running total), or null when it never reported one;
    /// for the session browser.
    /// </summary>
    public double? Session(string id) => _sessions.TryGetValue(id, out var s) ? s.CostUsd : null;

    /// <summary>One day's totals (zero when nothing was recorded).</summary>
    public AgentCostTotals Day(DateOnly day) =>
        _days.TryGetValue(DayKey(day), out var d) ? new AgentCostTotals(d.CostUsd, d.DurationMs, d.ApiDurationMs, d.Sessions) : default;

    /// <summary>The <paramref name="count"/> days up to and including <paramref name="today"/>, summed.</summary>
    public AgentCostTotals LastDays(DateOnly today, int count) => Between(today.AddDays(1 - count), today);

    /// <summary>The calendar month of <paramref name="today"/> (local time), from its first day up to and including today.</summary>
    public AgentCostTotals MonthToDate(DateOnly today) => Between(new DateOnly(today.Year, today.Month, 1), today);

    /// <summary>The whole calendar month before the one <paramref name="today"/> is in.</summary>
    public AgentCostTotals LastMonth(DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return Between(first.AddMonths(-1), first.AddDays(-1));
    }

    /// <summary>The cost per agent and model (<see cref="ModelKey"/>) over the days from <paramref name="first"/> to <paramref name="last"/>, both included.</summary>
    public Dictionary<string, double> ModelsBetween(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        var sum = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var d in _days.Values.Where(d => d.Models is not null && string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0))
            foreach (var (id, m) in d.Models!) sum[id] = sum.GetValueOrDefault(id) + m.CostUsd;
        return sum;
    }

    /// <summary>The days from <paramref name="first"/> to <paramref name="last"/>, both included, summed.</summary>
    public AgentCostTotals Between(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        AgentCostTotals sum = default;
        foreach (var d in _days.Values.Where(d => string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0))
            sum = new AgentCostTotals(sum.CostUsd + d.CostUsd, sum.DurationMs + d.DurationMs, sum.ApiDurationMs + d.ApiDurationMs, sum.Sessions + d.Sessions);
        return sum;
    }

    /// <summary>Drops days older than <see cref="KeepDays"/>, sessions not seen for <see cref="SessionKeepDays"/>, and the oldest sessions past <see cref="MaxSessions"/>.</summary>
    public void Prune(DateOnly today, long unixMs)
    {
        string oldest = DayKey(today.AddDays(-(KeepDays - 1)));
        foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) _days.Remove(key);
        long cutoff = unixMs - SessionKeepDays * 86_400_000L;
        var stale = _sessions.Values.Where(s => s.Seen < cutoff).Select(s => s.Id)
            .Concat(_sessions.Values.OrderByDescending(s => s.Seen).Skip(MaxSessions).Select(s => s.Id)).ToList();
        foreach (var id in stale) _sessions.Remove(id);
    }

    /// <summary>The file's days and sessions; an empty ledger when it is missing, too large or malformed.</summary>
    public static AgentCostLedger Load(string path)
    {
        var ledger = new AgentCostLedger();
        if (Read(path) is { } file) ledger.Take(file);
        return ledger;
    }

    private static AgentCostFile? Read(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes) return null;
            return JsonSerializer.Deserialize(File.ReadAllText(path), AgentCostJsonContext.Default.AgentCostFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The file's days and, per session, whichever report is newer: the file's or this process's. Bad per-model amounts
    /// are dropped; fields this version doesn't know (an older version's premium_requests) are skipped.
    /// </summary>
    private void Take(AgentCostFile file)
    {
        _days.Clear();
        foreach (var d in file.Days ?? [])
            if (d is not null && DateOnly.TryParseExact(d.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && double.IsFinite(d.CostUsd) && d.CostUsd >= 0)
            {
                d.Models = CleanModels(d.Models);
                _days[d.Day] = d;
            }
        foreach (var s in file.Sessions ?? [])
            if (s is not null && AcceptableId(s.Id) && double.IsFinite(s.CostUsd) && s.CostUsd >= 0
                && (!_sessions.TryGetValue(s.Id, out var mine) || s.Seen > mine.Seen))
            {
                s.Models = CleanModels(s.Models);
                s.UnsplitUsd = Valid(s.UnsplitUsd) ?? 0;
                _sessions[s.Id] = s;
            }
        foreach (var (key, name) in file.Names ?? [])
            if (AcceptableModel(key) && AcceptableName(name) && !_names.ContainsKey(key) && _names.Count < MaxNames) _names[key] = name;
    }

    /// <summary>Forgets the names of models no kept day has any more.</summary>
    private void PruneNames()
    {
        var used = _days.Values.Where(d => d.Models is not null).SelectMany(d => d.Models!.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var key in _names.Keys.Where(k => !used.Contains(k)).ToList()) _names.Remove(key);
    }

    /// <summary>
    /// Writes the ledger: the file's days (another erikterm process may have added to them) plus what this process
    /// recorded since the last save, pruned; 0600, atomically. The ledger then holds what was written.
    /// </summary>
    public void Save(string path, DateOnly today, long unixMs)
    {
        if (Read(path) is { } onDisk) Take(onDisk);
        else _days.Clear();
        foreach (var p in _pending.Values) Add(_days, p.Day, p, false);
        foreach (var p in _pending.Values) _days[p.Day].Sessions += p.Sessions;
        _pending.Clear();
        Write(path, today, unixMs);
    }

    /// <summary>
    /// The ledger as <see cref="Load"/> read it, or null when the file is there but can't be read (too large, malformed):
    /// writing over it would lose it. A missing file is an empty ledger.
    /// </summary>
    public static AgentCostLedger? LoadStrict(string path)
    {
        var ledger = new AgentCostLedger();
        if (!File.Exists(path)) return ledger;
        if (Read(path) is not { } file) return null;
        ledger.Take(file);
        return ledger;
    }

    /// <summary>
    /// Puts <paramref name="rebuilt"/> in place of every day from <paramref name="first"/> to <paramref name="last"/>, both
    /// included (a day not in it is gone), and remembers <paramref name="names"/> of models it doesn't know yet. Sessions
    /// stay as they are: they hold the running totals new reports are measured against. Days outside the range stay too.
    /// </summary>
    public void ReplaceDays(DateOnly first, DateOnly last, IEnumerable<AgentCostDay> rebuilt, IReadOnlyDictionary<string, string> names)
    {
        string from = DayKey(first), to = DayKey(last);
        foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, from) >= 0 && string.CompareOrdinal(k, to) <= 0).ToList()) _days.Remove(key);
        foreach (var d in rebuilt)
            if (string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0 && double.IsFinite(d.CostUsd) && d.CostUsd >= 0)
            {
                d.Models = CleanModels(d.Models);
                _days[d.Day] = d;
            }
        foreach (var (key, name) in names)
            if (AcceptableModel(key) && AcceptableName(name) && !_names.ContainsKey(key) && _names.Count < MaxNames) _names[key] = name;
        Dirty = true;
    }

    /// <summary>
    /// A copy of the ledger's days and names (no sessions) with <see cref="ReplaceDays"/> done: what the Agent Usage panel
    /// shows, while the ledger itself goes on recording what the status line reports.
    /// </summary>
    public AgentCostLedger WithDays(DateOnly first, DateOnly last, IEnumerable<AgentCostDay> rebuilt, IReadOnlyDictionary<string, string> names)
    {
        var copy = new AgentCostLedger();
        foreach (var (key, d) in _days)
            copy._days[key] = new AgentCostDay
            {
                Day = d.Day, CostUsd = d.CostUsd, DurationMs = d.DurationMs, ApiDurationMs = d.ApiDurationMs, Sessions = d.Sessions,
                Models = d.Models?.ToDictionary(m => m.Key, m => new AgentCostModel { CostUsd = m.Value.CostUsd }, StringComparer.Ordinal),
            };
        foreach (var (key, name) in _names) copy._names[key] = name;
        copy.ReplaceDays(first, last, rebuilt, names);
        return copy;
    }

    /// <summary>The sessions last counted on a day from <paramref name="first"/> to <paramref name="last"/> that aren't in <paramref name="known"/>.</summary>
    public IEnumerable<AgentCostSession> SessionsNotIn(IReadOnlySet<string> known, DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        return _sessions.Values.Where(s => s.Day is { } d && string.CompareOrdinal(d, from) >= 0 && string.CompareOrdinal(d, to) <= 0 && !known.Contains(s.Id));
    }

    /// <summary>Prunes and writes what the ledger holds (0600, atomically), as it is.</summary>
    public void Write(string path, DateOnly today, long unixMs)
    {
        Prune(today, unixMs);
        PruneNames();
        var file = new AgentCostFile
        {
            Days = [.. _days.Values.OrderBy(d => d.Day, StringComparer.Ordinal)],
            Sessions = [.. _sessions.Values.OrderBy(s => s.Seen)],
            Names = _names.Count > 0 ? new Dictionary<string, string>(_names.OrderBy(n => n.Key, StringComparer.Ordinal), StringComparer.Ordinal) : null,
        };
        PreferencesStore.WriteAtomic(path, JsonSerializer.Serialize(file, AgentCostJsonContext.Default.AgentCostFile));
        Dirty = false;
    }
}
