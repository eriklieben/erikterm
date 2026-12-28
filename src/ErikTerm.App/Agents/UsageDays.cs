namespace ErikTerm.App.Agents;

/// <summary>
/// The days of <see cref="UsageSnapshot.Rebuilt"/> while they are put together: what the session files say, with the
/// ledger's knowledge of when it was spent. Claude Code can write a session's cost as late as when it ends, so by the files
/// alone days of work would land on the last one. Money only moves between days here; a session's total stays its file's.
/// </summary>
internal sealed class UsageDays
{
    /// <summary>A session the files have no cost for, and its profile when known.</summary>
    internal sealed record Unfiled(AgentCostSession Session, string? Profile);

    /// <summary>Less than this isn't worth moving (floating-point sums).</summary>
    private const double Tolerance = 1e-6;

    private readonly DateOnly _from, _to;
    private readonly Dictionary<string, AgentCostDay> _days;

    public UsageDays(DateOnly from, DateOnly to, IEnumerable<AgentCostDay> days)
    {
        (_from, _to) = (from, to);
        _days = days.ToDictionary(d => d.Day, StringComparer.Ordinal);
    }

    public List<AgentCostDay> All() => [.. _days.Values.OrderBy(d => d.Day, StringComparer.Ordinal)];

    private bool InRange(string day) =>
        string.CompareOrdinal(day, AgentCostLedger.DayKey(_from)) >= 0 && string.CompareOrdinal(day, AgentCostLedger.DayKey(_to)) <= 0;

    private AgentCostDay Day(string key)
    {
        if (!_days.TryGetValue(key, out var d)) _days[key] = d = new AgentCostDay { Day = key };
        return d;
    }

    // ---- A session with a file ---------------------------------------------------------------

    /// <summary>
    /// Moves what <paramref name="seen"/> spent on a day, and its file (<paramref name="ofFile"/>) only has on a later one, to
    /// the day it was spent. A later day keeps what the session was seen spending on it.
    /// </summary>
    public void Redate(AgentCostSession seen, IReadOnlyList<AgentCostDay> ofFile, string? profile)
    {
        var file = ofFile.Where(d => InRange(d.Day)).OrderBy(d => d.Day, StringComparer.Ordinal).ToList();
        var left = file.ToDictionary(d => d.Day, d => d.CostUsd, StringComparer.Ordinal);
        foreach (var (day, spent) in seen.Spent!.Where(d => InRange(d.Key)).OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            double lacks = spent.CostUsd - left.GetValueOrDefault(day);
            foreach (var later in file.Where(d => string.CompareOrdinal(d.Day, day) > 0))
            {
                if (lacks <= Tolerance) break;
                double move = Math.Min(lacks, left[later.Day] - (seen.Spent!.GetValueOrDefault(later.Day)?.CostUsd ?? 0));
                if (move <= Tolerance) continue;
                Move(seen.Id, later, day, move / later.CostUsd, profile);
                left[later.Day] -= move;
                left[day] = left.GetValueOrDefault(day) + move;
                lacks -= move;
            }
        }
        foreach (var d in file.Where(d => d.CostUsd > 0 && left[d.Day] <= Tolerance)) Leave(seen.Id, d.Day);
    }

    /// <summary>Moves a <paramref name="part"/> (0 to 1) of what the file has on a day to the day <paramref name="to"/>.</summary>
    private void Move(string id, AgentCostDay from, string to, double part, string? profile)
    {
        var models = (from.Models ?? []).ToDictionary(m => m.Key, m => m.Value.CostUsd * part, StringComparer.Ordinal);
        double cost = from.CostUsd * part;
        long duration = (long)(from.DurationMs * part), api = (long)(from.ApiDurationMs * part);
        Add(Day(from.Day), -cost, -duration, -api, models.ToDictionary(m => m.Key, m => -m.Value, StringComparer.Ordinal), profile);
        var day = Day(to);
        Add(day, cost, duration, api, models, profile);
        Join(id, day);
    }

    // ---- A session without one ---------------------------------------------------------------

    /// <summary>What the ledger saw the session spend, on the days it saw it.</summary>
    public void AddDated(Unfiled s)
    {
        foreach (var (day, spent) in (s.Session.Spent ?? []).Where(d => InRange(d.Key)))
            Put(s, day, spent.CostUsd, spent.DurationMs, spent.ApiDurationMs);
    }

    /// <summary>
    /// The rest of the session's total, spent before erikterm kept the days per session: on the latest days up to its first
    /// known one that <paramref name="saved"/> has more for than is accounted for. What fits on none is put on that day too.
    /// </summary>
    public void AddUndated(Unfiled s, Func<DateOnly, double> saved)
    {
        var session = s.Session;
        var spent = session.Spent?.Values.ToList() ?? [];
        double cost = Rest(session.CostUsd - session.CarriedUsd, spent.Sum(d => d.CostUsd));
        // A fork's times include its parent's, which aren't its own.
        double duration = session.CarriedUsd > 0 ? 0 : Rest(session.DurationMs, spent.Sum(d => d.DurationMs));
        double api = session.CarriedUsd > 0 ? 0 : Rest(session.ApiDurationMs, spent.Sum(d => d.ApiDurationMs));
        string until = session.Spent?.Keys.Min(StringComparer.Ordinal) ?? session.Day!;
        if (!InRange(until)) return;
        if (cost <= Tolerance)
        {
            Put(s, until, 0, (long)duration, (long)api);
            return;
        }
        double left = cost;
        for (var day = DateOnly.ParseExact(until, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); day >= _from && left > Tolerance; day = day.AddDays(-1))
        {
            string key = AgentCostLedger.DayKey(day);
            double here = Math.Min(left, saved(day) - (_days.GetValueOrDefault(key)?.CostUsd ?? 0));
            if (here <= Tolerance) continue;
            Put(s, key, here, (long)(duration * here / cost), (long)(api * here / cost));
            left -= here;
        }
        if (left > Tolerance) Put(s, until, left, (long)(duration * left / cost), (long)(api * left / cost));
    }

    private static double Rest(double total, double known) => Math.Max(0, total - known);

    private void Put(Unfiled s, string key, double cost, long duration, long api)
    {
        if (cost <= 0 && duration <= 0 && api <= 0) return;
        var day = Day(key);
        Add(day, cost, duration, api, cost > 0 ? ModelsOf(s.Session, cost) : [], cost > 0 ? s.Profile : null);
        if (cost > 0) Join(s.Session.Id, day);
    }

    /// <summary>A part of the session's cost per model, never more than that part: what isn't split stays without a model.</summary>
    private static Dictionary<string, double> ModelsOf(AgentCostSession s, double cost)
    {
        double sum = s.Models?.Values.Sum(m => m.CostUsd) ?? 0;
        if (sum <= 0) return [];
        double scale = cost / Math.Max(sum, s.CostUsd);
        return s.Models!.ToDictionary(m => m.Key, m => m.Value.CostUsd * scale, StringComparer.Ordinal);
    }

    // ---- A day -------------------------------------------------------------------------------

    private static void Add(AgentCostDay d, double cost, long duration, long api, Dictionary<string, double> models, string? profile)
    {
        d.CostUsd = Math.Max(0, d.CostUsd + cost);
        d.DurationMs = Math.Max(0, d.DurationMs + duration);
        d.ApiDurationMs = Math.Max(0, d.ApiDurationMs + api);
        if (models.Count > 0) d.Models ??= new Dictionary<string, AgentCostModel>(StringComparer.Ordinal);
        foreach (var (key, spent) in models)
        {
            if (!d.Models!.TryGetValue(key, out var mine)) d.Models[key] = mine = new AgentCostModel();
            mine.CostUsd = Math.Max(0, mine.CostUsd + spent);
        }
        if (profile is not null) UsageSnapshot.AddShare(d, profile, cost, api, models);
    }

    /// <summary>The session spent something on the day.</summary>
    private static void Join(string id, AgentCostDay d)
    {
        if ((d.SessionIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(id)) d.Sessions++;
    }

    /// <summary>All the session had on the day went to earlier ones.</summary>
    private void Leave(string id, string day)
    {
        if (_days.TryGetValue(day, out var d) && d.SessionIds?.Remove(id) == true) d.Sessions--;
    }
}
