using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Agents;

/// <summary>One status line report of a session's running totals; a null value leaves the stored one as it was.</summary>
internal readonly record struct AgentCostReport(double? CostUsd, long? DurationMs, long? ApiDurationMs, double? PremiumRequests = null);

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
    /// GitHub Copilot CLI's premium requests (cost.total_premium_requests). Left out of the file while 0, so a day without
    /// any is written as before; a file from before this field reads as 0.
    /// </summary>
    [JsonPropertyName("premium_requests"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double PremiumRequests { get; set; }
}

/// <summary>A session's running totals as last reported, so the next report adds only what is new.</summary>
internal sealed class AgentCostSession
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("cost_usd")] public double CostUsd { get; set; }
    [JsonPropertyName("duration_ms")] public long DurationMs { get; set; }
    [JsonPropertyName("api_duration_ms")] public long ApiDurationMs { get; set; }
    /// <summary>Copilot's running premium-request count; left out while 0, like the day's.</summary>
    [JsonPropertyName("premium_requests"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double PremiumRequests { get; set; }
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
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentCostFile))]
internal sealed partial class AgentCostJsonContext : JsonSerializerContext;

/// <summary>A sum over some days; <paramref name="PremiumRequests"/> are Copilot's, counted apart from the cost.</summary>
internal readonly record struct AgentCostTotals(double CostUsd, long DurationMs, long ApiDurationMs, int Sessions, double PremiumRequests = 0);

/// <summary>
/// What coding agents spent per day, kept across restarts in <c>$XDG_STATE_HOME/erikterm/agent-usage.json</c> (Windows
/// <c>%LOCALAPPDATA%\erikterm</c>; 0600, written atomically). Claude Code's status line reports a session's running
/// totals, so each session's last totals are kept too and a report adds only the difference to today: a session is never
/// counted twice, one resumed later (same id) carries on, and one whose cost went down (/clear starts at 0 again) counts
/// from there. GitHub Copilot CLI's premium requests are a running count too and are added the same way, as their own
/// total (never dollars); its cost estimated from AI credits goes into the cost like Claude Code's. Bounded: <see cref="KeepDays"/> days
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
    private const long MaxFileBytes = 256 << 10;

    private readonly Dictionary<string, AgentCostDay> _days = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentCostSession> _sessions = new(StringComparer.Ordinal);
    /// <summary>What this process added since the last save: added to the file's days on save.</summary>
    private readonly Dictionary<string, AgentCostDay> _pending = new(StringComparer.Ordinal);

    /// <summary>Something was recorded since the last <see cref="Save"/>.</summary>
    public bool Dirty { get; private set; }
    /// <summary>When the last change was recorded (Environment.TickCount64), for a debounced save.</summary>
    public long ChangedAt { get; private set; }

    public int SessionCount => _sessions.Count;

    public static string DefaultPath() => Path.Combine(Path.GetDirectoryName(PreferencesStore.DefaultPath())!, FileName);

    public static string DayKey(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A status line report: the session's running cost, durations and (Copilot) premium requests. Null values are left
    /// as they were. False when nothing changed (no session id, or the same totals again).
    /// </summary>
    public bool Record(string? sessionId, AgentCostReport report, DateOnly today, long unixMs, long now)
    {
        var (costUsd, durationMs, apiDurationMs, premiumRequests) = report;
        if (!AcceptableId(sessionId)) return false;
        bool known = _sessions.TryGetValue(sessionId!, out var s);
        s ??= new AgentCostSession { Id = sessionId! };
        double cost = Valid(costUsd) ?? s.CostUsd, requests = Valid(premiumRequests) ?? s.PremiumRequests;
        long duration = durationMs is >= 0 ? durationMs.Value : s.DurationMs;
        long api = apiDurationMs is >= 0 ? apiDurationMs.Value : s.ApiDurationMs;

        var delta = new AgentCostDay
        {
            CostUsd = Delta(s.CostUsd, cost), DurationMs = (long)Delta(s.DurationMs, duration), ApiDurationMs = (long)Delta(s.ApiDurationMs, api),
            PremiumRequests = Delta(s.PremiumRequests, requests),
        };
        bool spent = delta.CostUsd > 0 || delta.PremiumRequests > 0;
#pragma warning disable S1244 // Exact change detection: any difference from the stored running total means it was reported anew.
        bool changed = !known || spent || delta.DurationMs != 0 || delta.ApiDurationMs != 0 || cost != s.CostUsd || requests != s.PremiumRequests;
#pragma warning restore S1244
        if (spent || delta.DurationMs > 0 || delta.ApiDurationMs > 0)
        {
            string key = DayKey(today);
            bool newToday = s.Day != key && spent;
            Add(_days, key, delta, newToday);
            Add(_pending, key, delta, newToday);
            if (newToday) s.Day = key;
        }
        (s.CostUsd, s.DurationMs, s.ApiDurationMs, s.PremiumRequests, s.Seen) = (cost, duration, api, requests, unixMs);
        _sessions[s.Id] = s;
        if (changed) { Dirty = true; ChangedAt = now; }
        return changed;
    }

    /// <summary>A running total as reported: finite and not negative, else null.</summary>
    private static double? Valid(double? total) => total is { } v && double.IsFinite(v) && v >= 0 ? v : null;

    /// <summary>What is new since <paramref name="before"/>: the difference, or all of it when the total went down (it started again).</summary>
    private static double Delta(double before, double after) => after >= before ? after - before : after;

    private static bool AcceptableId(string? id) => id is { Length: > 0 and <= MaxIdLength } && !id.Any(char.IsControl);

    /// <summary>Adds <paramref name="delta"/>'s amounts (not its session count) to the day <paramref name="key"/>.</summary>
    private static void Add(Dictionary<string, AgentCostDay> days, string key, AgentCostDay delta, bool newSession)
    {
        if (!days.TryGetValue(key, out var d)) days[key] = d = new AgentCostDay { Day = key };
        d.CostUsd += delta.CostUsd;
        d.DurationMs += delta.DurationMs;
        d.ApiDurationMs += delta.ApiDurationMs;
        d.PremiumRequests += delta.PremiumRequests;
        if (newSession) d.Sessions++;
    }

    /// <summary>
    /// What erikterm recorded for one session (its last reported running totals), or null when it never reported one:
    /// the cost and Copilot's premium requests, for the session browser.
    /// </summary>
    public (double CostUsd, double PremiumRequests)? Session(string id) =>
        _sessions.TryGetValue(id, out var s) ? (s.CostUsd, s.PremiumRequests) : null;

    /// <summary>One day's totals (zero when nothing was recorded).</summary>
    public AgentCostTotals Day(DateOnly day) =>
        _days.TryGetValue(DayKey(day), out var d) ? new AgentCostTotals(d.CostUsd, d.DurationMs, d.ApiDurationMs, d.Sessions, d.PremiumRequests) : default;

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

    /// <summary>The days from <paramref name="first"/> to <paramref name="last"/>, both included, summed.</summary>
    public AgentCostTotals Between(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        AgentCostTotals sum = default;
        foreach (var d in _days.Values.Where(d => string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0))
            sum = new AgentCostTotals(sum.CostUsd + d.CostUsd, sum.DurationMs + d.DurationMs, sum.ApiDurationMs + d.ApiDurationMs, sum.Sessions + d.Sessions,
                sum.PremiumRequests + d.PremiumRequests);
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
    /// The file's days and, per session, whichever report is newer: the file's or this process's. A bad premium-request
    /// count (the field is newer than the file format) reads as 0 rather than losing the day.
    /// </summary>
    private void Take(AgentCostFile file)
    {
        _days.Clear();
        foreach (var d in file.Days ?? [])
            if (d is not null && DateOnly.TryParseExact(d.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && double.IsFinite(d.CostUsd) && d.CostUsd >= 0)
            {
                d.PremiumRequests = Valid(d.PremiumRequests) ?? 0;
                _days[d.Day] = d;
            }
        foreach (var s in file.Sessions ?? [])
            if (s is not null && AcceptableId(s.Id) && double.IsFinite(s.CostUsd) && s.CostUsd >= 0
                && (!_sessions.TryGetValue(s.Id, out var mine) || s.Seen > mine.Seen))
            {
                s.PremiumRequests = Valid(s.PremiumRequests) ?? 0;
                _sessions[s.Id] = s;
            }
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
        Prune(today, unixMs);
        var file = new AgentCostFile
        {
            Days = [.. _days.Values.OrderBy(d => d.Day, StringComparer.Ordinal)],
            Sessions = [.. _sessions.Values.OrderBy(s => s.Seen)],
        };
        PreferencesStore.WriteAtomic(path, JsonSerializer.Serialize(file, AgentCostJsonContext.Default.AgentCostFile));
        Dirty = false;
    }
}
