using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Agents;

/// <summary>
/// One status line report of a session's running totals; a null value leaves the stored one as it was.
/// <paramref name="ForkedFrom"/> is the session this one was forked from, whose totals it carries on from.
/// <paramref name="Terminal"/> is the pane it came from: two panes can have the same session open, each with its own totals.
/// </summary>
internal readonly record struct AgentCostReport(double? CostUsd, long? DurationMs, long? ApiDurationMs, string? ForkedFrom = null, long? Terminal = null);

/// <summary>A session's running totals, as one report has them.</summary>
internal readonly record struct AgentRunningTotals(double CostUsd, long DurationMs, long ApiDurationMs);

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
    /// <summary>Which sessions those were, for a day read from the agents' files (Agents/UsageIndex.cs); null: not known. Never saved.</summary>
    [JsonIgnore] public HashSet<string>? SessionIds { get; set; }
    /// <summary>
    /// The day's cost per agent and model, keyed "copilot-cli/claude-sonnet-5-5" (<see cref="AgentCostLedger.ModelKey"/>:
    /// GitHub Copilot CLI runs Claude models too), estimates, see <see cref="AgentCostLedger.RecordModels"/>; null, and left
    /// out of the file, when nothing was recorded per model. A file from before this field reads as null.
    /// </summary>
    [JsonPropertyName("models")] public Dictionary<string, AgentCostModel>? Models { get; set; }
    /// <summary>
    /// The day's amounts per profile (a Claude Code CLAUDE_CONFIG_DIR, "" the default one; a Copilot CLI account). Missing
    /// in a day recorded before profiles were kept: that day has only its total. An older erikterm ignores it.
    /// </summary>
    [JsonPropertyName("profiles")] public Dictionary<string, AgentCostShare>? Profiles { get; set; }
    /// <summary>
    /// The day's amounts per [[automation]] (by name), from the agents in tabs a scheduled run opened, with each one's
    /// sessions that spent that day (its runs). Missing when no automation spent anything; an older erikterm ignores it.
    /// </summary>
    [JsonPropertyName("automations")] public Dictionary<string, AgentCostShare>? Automations { get; set; }
}

/// <summary>One profile's or automation's part of a day.</summary>
internal sealed class AgentCostShare
{
    /// <summary>An automation's sessions that spent something that day (its runs); not kept for profiles.</summary>
    [JsonPropertyName("sessions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Sessions { get; set; }
    [JsonPropertyName("cost_usd")] public double CostUsd { get; set; }
    [JsonPropertyName("api_duration_ms"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long ApiDurationMs { get; set; }
    /// <summary>What the profile spent per model, for a day read from the agents' files (Agents/UsageIndex.cs); null: not known. Never saved.</summary>
    [JsonIgnore] public Dictionary<string, double>? Models { get; set; }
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
    /// <summary>What it spent on each day (yyyy-MM-dd) since erikterm keeps that; null (left out of the file) when nothing was.</summary>
    [JsonPropertyName("spent")] public Dictionary<string, AgentCostSpent>? Spent { get; set; }
    /// <summary>The cost a fork carried over from its parent, which it didn't spend itself; left out while 0.</summary>
    [JsonPropertyName("carried_usd"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double CarriedUsd { get; set; }
    /// <summary>When it last reported, Unix ms.</summary>
    [JsonPropertyName("seen")] public long Seen { get; set; }
    /// <summary>The Claude Code profile it last reported from; null: the default one.</summary>
    [JsonPropertyName("profile")] public string? Profile { get; set; }
    /// <summary>The [[automation]] whose run's tab it reported from; null: none.</summary>
    [JsonPropertyName("automation")] public string? Automation { get; set; }
}

/// <summary>What a session spent on one day.</summary>
internal sealed class AgentCostSpent
{
    [JsonPropertyName("cost_usd")] public double CostUsd { get; set; }
    [JsonPropertyName("duration_ms")] public long DurationMs { get; set; }
    [JsonPropertyName("api_duration_ms")] public long ApiDurationMs { get; set; }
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

/// <summary>One automation's amounts over some days; Sessions is its runs that spent something (summed per day).</summary>
internal sealed record AgentAutomationTotals(string Name, AgentCostTotals Totals);

/// <summary>A sum over some days.</summary>
internal readonly record struct AgentCostTotals(double CostUsd, long DurationMs, long ApiDurationMs, int Sessions);

/// <summary>One profile's part of some days (null: the default profile); <paramref name="Totals"/> has no durations or sessions but the API time.</summary>
internal readonly record struct AgentProfileTotals(string? Profile, AgentCostTotals Totals);

/// <summary>
/// What coding agents spent per day, kept across restarts in <c>$XDG_STATE_HOME/erikterm/agent-usage.json</c> (Windows
/// <c>%LOCALAPPDATA%\erikterm</c>; 0600, written atomically). Claude Code's status line reports a session's running
/// totals, so each session's last totals are kept too and a report adds only the difference to today: a session is never
/// counted twice and one resumed later (same id) carries on. A forked session starts with its parent's totals, which are
/// not new. A session open in two panes has a total in each, so each pane's is measured against its own last one. A total that fell to near 0 started again and all of it is new; one that went down less (a resume that restores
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
    /// <summary>What each pane last reported for a session, since erikterm started, and the session's highest totals.</summary>
    private readonly Dictionary<string, (AgentRunningTotals Highest, Dictionary<long, AgentRunningTotals> Panes)> _panes = new(StringComparer.Ordinal);

    /// <summary>Something was recorded since the last <see cref="Save"/>.</summary>
    public bool Dirty { get; private set; }
    /// <summary>When the last change was recorded (Environment.TickCount64), for a debounced save.</summary>
    public long ChangedAt { get; private set; }

    public int SessionCount => _sessions.Count;

    public static string DefaultPath() => Path.Combine(Path.GetDirectoryName(PreferencesStore.DefaultPath())!, FileName);

    public static string DayKey(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A status line report: the session's running cost and durations, from <paramref name="profile"/> (null: the default
    /// one). Null values are left as they were. False when nothing changed (no session id, or the same totals again).
    /// </summary>
    public bool Record(string? sessionId, AgentCostReport report, DateOnly today, long unixMs, long now, string? profile = null, string? automation = null)
    {
        automation = CleanAutomation(automation);
        var (costUsd, durationMs, apiDurationMs, forkedFrom, terminal) = report;
        if (!AcceptableId(sessionId)) return false;
        bool known = _sessions.TryGetValue(sessionId!, out var s);
        s ??= NewSession(sessionId!, forkedFrom, report);
        double cost = Valid(costUsd) ?? s.CostUsd;
        long duration = durationMs is >= 0 ? durationMs.Value : s.DurationMs;
        long api = apiDurationMs is >= 0 ? apiDurationMs.Value : s.ApiDurationMs;

        var delta = Since(s, terminal, new(cost, duration, api));
        bool spent = delta.CostUsd > 0;
#pragma warning disable S1244 // Exact change detection: any difference from the stored running total means it was reported anew.
        bool changed = !known || spent || delta.DurationMs != 0 || delta.ApiDurationMs != 0 || cost != s.CostUsd;
#pragma warning restore S1244
        if (spent || delta.DurationMs > 0 || delta.ApiDurationMs > 0)
        {
            string key = DayKey(today);
            bool newToday = s.Day != key && spent;
            Share(delta, profile, automation, newToday);
            Add(_days, key, delta, newToday);
            Add(_pending, key, delta, newToday);
            if (newToday) s.Day = key;
            Spend(s, key, delta);
        }
        changed |= known && (!string.Equals(s.Profile, profile, StringComparison.Ordinal) || !string.Equals(s.Automation, automation, StringComparison.Ordinal));
        (s.CostUsd, s.DurationMs, s.ApiDurationMs, s.Seen, s.Profile, s.Automation) = (cost, duration, api, unixMs, profile, automation);
        s.UnsplitUsd += delta.CostUsd;
        _sessions[s.Id] = s;
        if (changed) { Dirty = true; ChangedAt = now; }
        return changed;
    }

    /// <summary>Remembers on which day the session spent it.</summary>
    private static void Spend(AgentCostSession s, string day, AgentCostDay delta)
    {
        s.Spent ??= new(StringComparer.Ordinal);
        if (!s.Spent.TryGetValue(day, out var spent)) s.Spent[day] = spent = new AgentCostSpent();
        spent.CostUsd += delta.CostUsd;
        spent.DurationMs += delta.DurationMs;
        spent.ApiDurationMs += delta.ApiDurationMs;
    }

    /// <summary>Puts what was spent under its profile and, for an automation's run, its automation.</summary>
    private static void Share(AgentCostDay delta, string? profile, string? automation, bool newToday)
    {
        delta.Profiles = new(StringComparer.Ordinal)
        {
            [profile ?? ""] = new AgentCostShare { CostUsd = delta.CostUsd, ApiDurationMs = delta.ApiDurationMs },
        };
        if (automation is null) return;
        delta.Automations = new(StringComparer.Ordinal)
        {
            [automation] = new AgentCostShare { CostUsd = delta.CostUsd, ApiDurationMs = delta.ApiDurationMs, Sessions = newToday ? 1 : 0 },
        };
    }

    /// <summary>
    /// What <paramref name="now"/> adds to the session. Without a <paramref name="terminal"/>, what is new since its last
    /// report. A session open in two panes reports two totals in turn, so a pane is measured against its own last report
    /// (<see cref="Base"/>), and one not heard from yet against the highest any reported: going from one pane's total to the
    /// other's spends nothing.
    /// </summary>
    private AgentCostDay Since(AgentCostSession s, long? terminal, AgentRunningTotals now)
    {
        var last = new AgentRunningTotals(s.CostUsd, s.DurationMs, s.ApiDurationMs);
        var from = last;
        if (terminal is { } pane)
        {
            var (highest, panes) = _panes.TryGetValue(s.Id, out var seen) ? seen : (last, []);
            from = !panes.TryGetValue(pane, out var own) ? highest : new(Base(own.CostUsd, last.CostUsd, now.CostUsd),
                (long)Base(own.DurationMs, last.DurationMs, now.DurationMs), (long)Base(own.ApiDurationMs, last.ApiDurationMs, now.ApiDurationMs));
            panes[pane] = now;
            _panes[s.Id] = (new(Highest(highest.CostUsd, now.CostUsd), (long)Highest(highest.DurationMs, now.DurationMs),
                (long)Highest(highest.ApiDurationMs, now.ApiDurationMs)), panes);
        }
        return new AgentCostDay
        {
            CostUsd = Delta(from.CostUsd, now.CostUsd), DurationMs = (long)Delta(from.DurationMs, now.DurationMs),
            ApiDurationMs = (long)Delta(from.ApiDurationMs, now.ApiDurationMs),
        };
    }

    /// <summary>A pane's own last total, or the session's <paramref name="last"/> one when the pane has caught up with it (it went on elsewhere and came back).</summary>
    private static double Base(double own, double last, double now) => own < last && last <= now ? last : own;

    /// <summary>The highest total so far; one that started again (<see cref="Delta"/>) starts this again too.</summary>
    private static double Highest(double highest, double now) => now < highest * RestartBelow ? now : Math.Max(highest, now);

    /// <summary>
    /// What a session not seen before starts from: nothing, or for a fork of a known session what it carried over from it
    /// (the parent's totals, as far as this first report reaches them).
    /// </summary>
    private AgentCostSession NewSession(string id, string? forkedFrom, AgentCostReport report)
    {
        var s = new AgentCostSession { Id = id };
        if (forkedFrom is null || !_sessions.TryGetValue(forkedFrom, out var parent)) return s;
        s.CostUsd = s.CarriedUsd = Math.Min(parent.CostUsd, Valid(report.CostUsd) ?? 0);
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

    /// <summary>Longest automation name kept; a longer one (or one with control characters) isn't split out.</summary>
    public const int MaxAutomationLength = 80;

    private static string? CleanAutomation(string? name) =>
        name is { Length: > 0 and <= MaxAutomationLength } && !name.Any(char.IsControl) ? name : null;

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
        if (delta.Profiles is { Count: > 0 } profiles) d.Profiles = Merge(d.Profiles, profiles);
        if (delta.Automations is { Count: > 0 } automations) d.Automations = Merge(d.Automations, automations);
    }

    private static Dictionary<string, AgentCostShare> Merge(Dictionary<string, AgentCostShare>? into, Dictionary<string, AgentCostShare> shares)
    {
        into ??= new(StringComparer.Ordinal);
        foreach (var (key, share) in shares)
        {
            if (!into.TryGetValue(key, out var mine)) into[key] = mine = new AgentCostShare();
            mine.CostUsd += share.CostUsd;
            mine.ApiDurationMs += share.ApiDurationMs;
            mine.Sessions += share.Sessions;
        }
        return into;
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

    /// <summary>
    /// The cost per profile ("" the default one) and model (<see cref="ModelKey"/>) from <paramref name="first"/> to
    /// <paramref name="last"/>, both included, as far as the days know it.
    /// </summary>
    public Dictionary<string, Dictionary<string, double>> ModelsByProfile(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        var shares = _days.Values.Where(d => d.Profiles is not null && string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0)
            .SelectMany(d => d.Profiles!).Where(p => p.Value.Models is not null);
        return shares.GroupBy(p => p.Key, StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => g.SelectMany(p => p.Value.Models!).GroupBy(m => m.Key, StringComparer.Ordinal).ToDictionary(m => m.Key, m => m.Sum(x => x.Value), StringComparer.Ordinal),
            StringComparer.Ordinal);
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

    /// <summary>
    /// How many sessions spent something from <paramref name="first"/> to <paramref name="last"/>, both included, one that
    /// did on several days once; null when a day only has its number of sessions, not which they were.
    /// </summary>
    public int? SessionsBetween(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        var days = _days.Values.Where(d => d.Sessions > 0 && string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0)
            .Select(d => d.SessionIds).ToList();
        return days.Contains(null) ? null : days.SelectMany(ids => ids!).Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>
    /// The days from <paramref name="first"/> to <paramref name="last"/> per profile, the default one first; days recorded
    /// before profiles were kept are in none of them (the difference from <see cref="Between"/>).
    /// </summary>
    public List<AgentProfileTotals> ByProfile(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        var sums = new Dictionary<string, AgentCostTotals>(StringComparer.Ordinal);
        foreach (var d in _days.Values.Where(d => d.Profiles is not null && string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0))
            foreach (var (profile, share) in d.Profiles!)
            {
                var t = sums.GetValueOrDefault(profile);
                sums[profile] = t with { CostUsd = t.CostUsd + share.CostUsd, ApiDurationMs = t.ApiDurationMs + share.ApiDurationMs };
            }
        var list = sums.Select(kv => new AgentProfileTotals(kv.Key.Length == 0 ? null : kv.Key, kv.Value)).ToList();
        list.Sort((a, b) => ErikTerm.Ui.AgentStatus.AgentProfile.Compare(a.Profile, b.Profile));
        return list;
    }

    /// <summary>
    /// The days from <paramref name="first"/> to <paramref name="last"/> per automation, most spent first. Sessions is the
    /// runs that spent something, summed per day (a run over midnight counts on both days).
    /// </summary>
    public List<AgentAutomationTotals> ByAutomation(DateOnly first, DateOnly last)
    {
        string from = DayKey(first), to = DayKey(last);
        var sums = new Dictionary<string, AgentCostTotals>(StringComparer.Ordinal);
        foreach (var d in _days.Values.Where(d => d.Automations is not null && string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0))
            foreach (var (name, share) in d.Automations!)
            {
                var t = sums.GetValueOrDefault(name);
                sums[name] = t with
                {
                    CostUsd = t.CostUsd + share.CostUsd, ApiDurationMs = t.ApiDurationMs + share.ApiDurationMs,
                    Sessions = t.Sessions + share.Sessions,
                };
            }
        return sums.Select(kv => new AgentAutomationTotals(kv.Key, kv.Value))
            .OrderByDescending(a => a.Totals.CostUsd).ThenBy(a => a.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Every profile the kept days and sessions name (null: the default one), for Agent Usage Settings.</summary>
    public HashSet<string?> KnownProfiles()
    {
        var ofDays = _days.Values.Where(d => d.Profiles is not null).SelectMany(d => d.Profiles!.Keys).Select(key => key.Length == 0 ? null : key);
        return ofDays.Concat(_sessions.Values.Select(s => s.Profile)).ToHashSet();
    }

    /// <summary>Drops days older than <see cref="KeepDays"/>, sessions not seen for <see cref="SessionKeepDays"/>, and the oldest sessions past <see cref="MaxSessions"/>.</summary>
    public void Prune(DateOnly today, long unixMs)
    {
        string oldest = DayKey(today.AddDays(-(KeepDays - 1)));
        foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) _days.Remove(key);
        foreach (var spent in _sessions.Values.Select(s => s.Spent).OfType<Dictionary<string, AgentCostSpent>>())
            foreach (var key in spent.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) spent.Remove(key);
        long cutoff = unixMs - SessionKeepDays * 86_400_000L;
        var stale = _sessions.Values.Where(s => s.Seen < cutoff).Select(s => s.Id)
            .Concat(_sessions.Values.OrderByDescending(s => s.Seen).Skip(MaxSessions).Select(s => s.Id)).ToList();
        foreach (var id in stale)
        {
            _sessions.Remove(id);
            _panes.Remove(id);
        }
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
                d.Profiles = CleanShares(d.Profiles);
                d.Automations = CleanShares(d.Automations, automations: true);
                _days[d.Day] = d;
            }
        foreach (var s in file.Sessions ?? [])
            if (s is not null && AcceptableId(s.Id) && double.IsFinite(s.CostUsd) && s.CostUsd >= 0
                && (!_sessions.TryGetValue(s.Id, out var mine) || s.Seen > mine.Seen))
            {
                s.Models = CleanModels(s.Models);
                s.UnsplitUsd = Valid(s.UnsplitUsd) ?? 0;
                s.CarriedUsd = Valid(s.CarriedUsd) ?? 0;
                s.Spent = CleanSpent(s.Spent);
                s.Profile = ErikTerm.Ui.AgentStatus.AgentProfile.Clean(s.Profile);
                s.Automation = CleanAutomation(s.Automation);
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

    /// <summary>A session's days as read from the file: the sound ones, or null when none is left.</summary>
    private static Dictionary<string, AgentCostSpent>? CleanSpent(Dictionary<string, AgentCostSpent>? spent)
    {
        var clean = (spent ?? []).Where(d => d.Value is { DurationMs: >= 0, ApiDurationMs: >= 0 } && Valid(d.Value.CostUsd) is not null
                && DateOnly.TryParseExact(d.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);
        return clean.Count > 0 ? clean : null;
    }

    /// <summary>A day's profile shares as read from the file: the sound ones (bad amounts read as 0), or null when none is left.</summary>
    private static Dictionary<string, AgentCostShare>? CleanShares(Dictionary<string, AgentCostShare>? shares, bool automations = false)
    {
        if (shares is null) return null;
        var clean = new Dictionary<string, AgentCostShare>(StringComparer.Ordinal);
        foreach (var (profile, share) in shares)
        {
            bool bad = automations ? CleanAutomation(profile) is null : profile.Length > 0 && ErikTerm.Ui.AgentStatus.AgentProfile.Clean(profile) is null;
            if (share is null || bad) continue;
            share.Sessions = automations ? Math.Max(0, share.Sessions) : 0;
            share.CostUsd = Valid(share.CostUsd) ?? 0;
            share.ApiDurationMs = Math.Max(0, share.ApiDurationMs);
            clean[profile] = share;
        }
        return clean.Count == 0 ? null : clean;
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
    /// What the files don't say (which automation or Copilot account spent what) stays as the status line recorded it.
    /// </summary>
    public void ReplaceDays(DateOnly first, DateOnly last, IEnumerable<AgentCostDay> rebuilt, IReadOnlyDictionary<string, string> names)
    {
        string from = DayKey(first), to = DayKey(last);
        var before = new Dictionary<string, AgentCostDay>(StringComparer.Ordinal);
        foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, from) >= 0 && string.CompareOrdinal(k, to) <= 0).ToList())
        {
            before[key] = _days[key];
            _days.Remove(key);
        }
        foreach (var d in rebuilt)
            if (string.CompareOrdinal(d.Day, from) >= 0 && string.CompareOrdinal(d.Day, to) <= 0 && double.IsFinite(d.CostUsd) && d.CostUsd >= 0)
            {
                d.Models = CleanModels(d.Models);
                if (before.TryGetValue(d.Day, out var old)) KeepSplit(d, old);
                _days[d.Day] = d;
            }
        foreach (var (key, name) in names)
            if (AcceptableModel(key) && AcceptableName(name) && !_names.ContainsKey(key) && _names.Count < MaxNames) _names[key] = name;
        Dirty = true;
    }

    /// <summary>
    /// What a rebuilt day can't know from the files: the automations' and Copilot accounts' parts the status line recorded,
    /// and the Claude Code profiles' when no file said which profile it was.
    /// </summary>
    private static void KeepSplit(AgentCostDay rebuilt, AgentCostDay old)
    {
        if (rebuilt.Profiles is null) rebuilt.Profiles = old.Profiles;
        else
            foreach (var (profile, share) in (old.Profiles ?? []).Where(p => ErikTerm.Ui.AgentStatus.AgentProfile.IsCopilot(p.Key)))
                rebuilt.Profiles.TryAdd(profile, share);
        rebuilt.Automations ??= old.Automations;
    }

    /// <summary>The shares, copied so a change to one doesn't reach the other.</summary>
    public static Dictionary<string, AgentCostShare>? CopyShares(Dictionary<string, AgentCostShare>? shares) =>
        shares?.ToDictionary(p => p.Key, p => new AgentCostShare
        {
            CostUsd = p.Value.CostUsd, ApiDurationMs = p.Value.ApiDurationMs, Sessions = p.Value.Sessions,
            Models = p.Value.Models is { } models ? new Dictionary<string, double>(models, StringComparer.Ordinal) : null,
        }, StringComparer.Ordinal);

    /// <summary>The status line said that day which profile each session was of, so a session without one was the default's.</summary>
    public bool KnowsProfiles(string day) => _days.TryGetValue(day, out var d) && d.Profiles is not null;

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
                Profiles = CopyShares(d.Profiles), Automations = CopyShares(d.Automations), SessionIds = d.SessionIds,
            };
        foreach (var (key, name) in _names) copy._names[key] = name;
        copy.ReplaceDays(first, last, rebuilt, names);
        return copy;
    }

    /// <summary>The sessions whose spending is known per day.</summary>
    public IEnumerable<AgentCostSession> SessionsByDay() => _sessions.Values.Where(s => s.Spent is not null);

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
