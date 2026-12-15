using System.Globalization;
using System.Text.Json;

namespace ErikTerm.App.Agents;

/// <summary>What one more stretch of a session spent: the part of its running totals that is new, at a time.</summary>
/// <param name="Models">What each model of it cost, by <see cref="AgentCostLedger.ModelKey"/>; adds up to <paramref name="CostUsd"/> or is empty.</param>
internal sealed record UsageStep(DateTimeOffset At, double CostUsd, long DurationMs, long ApiDurationMs, IReadOnlyDictionary<string, double> Models);

/// <summary>A session's running totals as its transcript records them at a time.</summary>
internal sealed record UsageTotals(DateTimeOffset At, double CostUsd, long DurationMs, long ApiDurationMs, IReadOnlyDictionary<string, double> Models);

/// <summary>
/// Works out what agents spent each day from what their sessions wrote to disk, instead of from what was reported while
/// erikterm ran (the ledger, Agents/AgentCostLedger.cs): for a ledger that counted a session twice, or missed a day.
/// <list type="bullet">
/// <item>Claude Code's transcripts (<c>~/.claude/projects/&lt;folder&gt;/&lt;id&gt;.jsonl</c>) hold <c>cost-state</c> records:
/// the session's running cost, durations and cost per model. The difference between two is what was spent between them,
/// counted on the day of the transcript line before the record (a record has no time of its own). A fork starts from its
/// parent's totals, so what it carried over isn't counted again; a total that fell to near 0 started again.</item>
/// <item>GitHub Copilot CLI's <c>~/.copilot/session-state/&lt;id&gt;/events.jsonl</c> holds a <c>session.usage_record</c> per
/// model call with its nano AIU, each on the day of its time: AI credits as dollars, as Cli/AgentCli.cs's CopilotBilling.</item>
/// </list>
/// The result is an estimate: a transcript is only as complete as the agent keeps it.
/// </summary>
internal static class UsageRebuild
{
    /// <summary>Nano AIU in one AI credit, and what one credit costs (as Cli/AgentCli.cs's CopilotBilling).</summary>
    private const double NanoAiuPerCredit = 1e9, UsdPerCredit = 0.01;
    /// <summary>A total under this share of the last one started again (as the ledger's).</summary>
    private const double RestartBelow = 0.1;

    // ---- Claude Code -------------------------------------------------------------------------

    /// <summary>
    /// The running totals a transcript records for <paramref name="sessionId"/>, in order: one per <c>cost-state</c> record
    /// (one of another session, as a fork's copy of its parent's, is left out), each at the time of the line before it.
    /// </summary>
    public static List<UsageTotals> ReadClaude(IEnumerable<string> lines, string sessionId)
    {
        var totals = new List<UsageTotals>();
        DateTimeOffset? at = null;
        foreach (string line in lines)
        {
            if (!line.Contains("\"type\":\"cost-state\"", StringComparison.Ordinal)) { at = LineTime(line) ?? at; continue; }
            if (at is { } time && ParseCostState(line, sessionId, time) is { } t) totals.Add(t);
        }
        return totals;
    }

    /// <summary>The first <c>"timestamp":"…"</c> of a line, which is the record's own for the lines this reads.</summary>
    private static DateTimeOffset? LineTime(string line)
    {
        const string Key = "\"timestamp\":\"";
        int i = line.IndexOf(Key, StringComparison.Ordinal);
        if (i < 0) return null;
        int start = i + Key.Length, end = line.IndexOf('"', start);
        return end > start && DateTimeOffset.TryParse(line.AsSpan(start, end - start), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    }

    private static UsageTotals? ParseCostState(string line, string sessionId, DateTimeOffset at)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "sessionId") != sessionId || Number(root, "totalCostUSD") is not { } cost || cost < 0) return null;
            var models = new Dictionary<string, double>(StringComparer.Ordinal);
            if (root.TryGetProperty("modelUsage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                foreach (var m in usage.EnumerateObject())
                    if (m.Value.ValueKind == JsonValueKind.Object && Number(m.Value, "costUSD") is { } c and > 0)
                        models[AgentCostLedger.ModelKey(AgentSessionFiles.ClaudeAgent, m.Name)] = c;
            return new UsageTotals(at, cost, (long)(Number(root, "totalDuration") ?? 0), (long)(Number(root, "totalAPIDuration") ?? 0), models);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// What a session spent between its running totals. <paramref name="forked"/>: it started from a parent's totals, which
    /// its first record already holds. A total that went down by less than nine tenths is an older one restored: nothing new.
    /// </summary>
    public static List<UsageStep> StepsOf(IReadOnlyList<UsageTotals> totals, bool forked)
    {
        var steps = new List<UsageStep>();
        if (totals.Count == 0) return steps;
        var before = forked ? totals[0] : new UsageTotals(totals[0].At, 0, 0, 0, new Dictionary<string, double>());
        foreach (var now in totals)
        {
            bool restart = now.CostUsd < before.CostUsd && now.CostUsd < before.CostUsd * RestartBelow;
            var from = restart ? new UsageTotals(now.At, 0, 0, 0, new Dictionary<string, double>()) : before;
            double cost = Math.Max(0, now.CostUsd - from.CostUsd);
            long duration = Math.Max(0, now.DurationMs - from.DurationMs), api = Math.Max(0, now.ApiDurationMs - from.ApiDurationMs);
            if (cost > 0 || duration > 0 || api > 0) steps.Add(new UsageStep(now.At, cost, duration, api, ModelSteps(now, from, cost)));
            before = now;
        }
        return steps;
    }

    /// <summary>What each model grew by, scaled to add up to <paramref name="cost"/> (none when they grew by nothing).</summary>
    private static Dictionary<string, double> ModelSteps(UsageTotals now, UsageTotals from, double cost)
    {
        var grown = now.Models.ToDictionary(m => m.Key, m => Math.Max(0, m.Value - from.Models.GetValueOrDefault(m.Key)), StringComparer.Ordinal);
        double sum = grown.Values.Sum();
        if (cost <= 0 || sum <= 0) return [];
        return grown.Where(m => m.Value > 0).ToDictionary(m => m.Key, m => m.Value * cost / sum, StringComparer.Ordinal);
    }

    // ---- GitHub Copilot CLI ------------------------------------------------------------------

    /// <summary>The model calls of a Copilot CLI events file, each a step at its time; the models' names go to <paramref name="names"/>.</summary>
    public static List<UsageStep> ReadCopilot(IEnumerable<string> lines, IDictionary<string, string> names)
    {
        var steps = new List<UsageStep>();
        foreach (string line in lines)
            if (line.Contains("\"session.usage_record\"", StringComparison.Ordinal) && ParseCall(line, names) is { } step) steps.Add(step);
        return steps;
    }

    private static UsageStep? ParseCall(string line, IDictionary<string, string> names)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "session.usage_record" || Text(root, "timestamp") is not { } stamp
                || !DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                || !root.TryGetProperty("data", out var data) || !data.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
            double cost = Math.Max(0, Number(usage.TryGetProperty("copilotUsage", out var cu) && cu.ValueKind == JsonValueKind.Object ? cu : default, "totalNanoAiu") ?? 0)
                / NanoAiuPerCredit * UsdPerCredit;
            long api = (long)Math.Max(0, Number(usage, "duration") ?? 0);
            string? model = Text(usage, "model");
            var models = new Dictionary<string, double>(StringComparer.Ordinal);
            if (model is { Length: > 0 })
            {
                string key = AgentCostLedger.ModelKey(AgentSessionFiles.CopilotAgent, model);
                if (cost > 0) models[key] = cost;
                if (Text(usage, "modelDisplayName") is { Length: > 0 } display) names[key] = display;
            }
            return new UsageStep(at, cost, 0, api, models);
        }
        catch (JsonException) { return null; }
    }

    // ---- Days --------------------------------------------------------------------------------

    /// <summary>The days steps add up to; what the ledger keeps for each.</summary>
    public sealed class Days(TimeZoneInfo zone)
    {
        private readonly SortedDictionary<string, AgentCostDay> _days = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _sessions = new(StringComparer.Ordinal);

        /// <summary>The models' names, as their agent shows them.</summary>
        public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>Adds a session's steps that fall on a day from <paramref name="first"/> on, on that day in local time.</summary>
        public void Add(string sessionId, IEnumerable<UsageStep> steps, DateOnly first)
        {
            foreach (var step in steps)
            {
                var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(step.At, zone).DateTime);
                if (date < first) continue;
                string key = AgentCostLedger.DayKey(date);
                if (!_days.TryGetValue(key, out var day)) _days[key] = day = new AgentCostDay { Day = key };
                day.CostUsd += step.CostUsd;
                day.DurationMs += step.DurationMs;
                day.ApiDurationMs += step.ApiDurationMs;
                AddModels(day, step.Models);
                if (step.CostUsd > 0 && AgentSessions(key).Add(sessionId)) day.Sessions++;
            }
        }

        /// <summary>A session the ledger counted on a day that no transcript has any more: its last running total, on that day.</summary>
        public void AddCounted(AgentCostSession session)
        {
            if (session.Day is not { } key) return;
            if (!_days.TryGetValue(key, out var day)) _days[key] = day = new AgentCostDay { Day = key };
            day.CostUsd += session.CostUsd;
            day.DurationMs += session.DurationMs;
            day.ApiDurationMs += session.ApiDurationMs;
            if (session.CostUsd > 0 && AgentSessions(key).Add(session.Id)) day.Sessions++;
        }

        public IReadOnlyList<AgentCostDay> Result() => [.. _days.Values];

        private HashSet<string> AgentSessions(string key)
        {
            if (!_sessions.TryGetValue(key, out var set)) _sessions[key] = set = new HashSet<string>(StringComparer.Ordinal);
            return set;
        }

        private static void AddModels(AgentCostDay day, IReadOnlyDictionary<string, double> models)
        {
            if (models.Count == 0) return;
            day.Models ??= new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
            foreach (var (id, cost) in models)
            {
                if (!day.Models.TryGetValue(id, out var m)) day.Models[id] = m = new AgentCostModel();
                m.CostUsd += cost;
            }
        }
    }

    // ---- Files -------------------------------------------------------------------------------

    /// <summary>What was found on disk.</summary>
    /// <param name="Known">The ids of the sessions a transcript or events file has anything for.</param>
    /// <param name="CoveredFrom">The day of the oldest file: before it, files may have been cleaned up, and there is nothing to go by.</param>
    public sealed record Scan(HashSet<string> Known, DateOnly? CoveredFrom, int ClaudeSessions, int CopilotSessions);

    /// <summary>
    /// Reads every session file modified since <paramref name="first"/> (less a day) into <paramref name="days"/>. Claude
    /// Code's top-level <c>projects/*/*.jsonl</c> (a subagent's own files are in its parent's folder, and its cost is in
    /// the parent's totals) and Copilot CLI's <c>session-state/*/events.jsonl</c>.
    /// </summary>
    public static Scan ReadFiles(string claudeHome, string copilotHome, DateOnly first, Days days, TimeZoneInfo zone)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        var oldest = new Oldest();
        var since = first.ToDateTime(TimeOnly.MinValue).AddDays(-1);
        int claude = 0, copilot = 0;
        foreach (var (path, id) in Recent(Path.Combine(claudeHome, "projects"), "*.jsonl", p => Path.GetFileNameWithoutExtension(p), since, oldest))
            if (ReadClaudeFile(path, id, first, days) && known.Add(id)) claude++;
        foreach (var (path, id) in Recent(Path.Combine(copilotHome, "session-state"), "events.jsonl", p => Path.GetFileName(Path.GetDirectoryName(p)) ?? "", since, oldest))
        {
            var steps = ReadCopilot(Lines(path), days.Names);
            if (steps.Count == 0) continue;
            days.Add(id, steps, first);
            if (known.Add(id)) copilot++;
        }
        var covered = oldest.At == DateTime.MaxValue ? (DateOnly?)null : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(oldest.At), zone).DateTime);
        return new Scan(known, covered, claude, copilot);
    }

    private sealed class Oldest { public DateTime At = DateTime.MaxValue; }

    /// <summary>The session files under <paramref name="root"/> (one folder down) written since <paramref name="since"/> that are named for a session; the oldest file's time of all goes to <paramref name="oldest"/>.</summary>
    private static List<(string Path, string Id)> Recent(string root, string files, Func<string, string> idOf, DateTime since, Oldest oldest)
    {
        var found = new List<(string, string)>();
        foreach (string path in Files(root, "*", files))
        {
            var written = File.GetLastWriteTime(path);
            if (written < oldest.At) oldest.At = written;
            string id = idOf(path);
            if (written >= since && AgentResume.IsSessionId(id)) found.Add((path, id));
        }
        return found;
    }

    private static bool ReadClaudeFile(string path, string id, DateOnly first, Days days)
    {
        var totals = ReadClaude(Lines(path), id);
        if (totals.Count == 0) return false;
        days.Add(id, StepsOf(totals, forked: Cli.TranscriptFork.ParentOf(path, id) is not null), first);
        return true;
    }

    private static IEnumerable<string> Files(string root, string folders, string files)
    {
        try
        {
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root, folders).SelectMany(d => Directory.EnumerateFiles(d, files)).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> Lines(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(f);
        while (r.ReadLine() is { } line) yield return line;
    }

    // ---- Reading values ----------------------------------------------------------------------

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
}
