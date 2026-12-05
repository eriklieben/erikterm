using System.Globalization;

namespace ErikTerm.Ui.AgentStatus;

/// <summary>
/// One usage window an agent reported (Claude Code's statusLine <c>rate_limits</c>): how much of it is used and when it
/// resets. <see cref="Kind"/> is "five_hour", "seven_day" or "spend_limit".
/// </summary>
public sealed record UsageLimit(string Kind, double UsedPercent, long ResetsAt, double? UsedUsd = null, double? LimitUsd = null, string? Period = null)
{
    /// <summary>"5-hour", "7-day", "Monthly spend" …</summary>
    public string Label => Kind switch
    {
        "five_hour" => "5-hour",
        "seven_day" => "7-day",
        "spend_limit" => Period is { Length: > 0 } p ? char.ToUpperInvariant(p[0]) + p[1..] + " spend" : "Spend",
        _ => Kind,
    };

    /// <summary>The order the panel lists windows in: the shortest first.</summary>
    public int Order => Kind switch { "five_hour" => 0, "seven_day" => 1, "spend_limit" => 2, _ => 3 };

    /// <summary>The window has reset (Claude Code drops it then too); a window without a reset time never expires here.</summary>
    public bool Expired(long unixSeconds) => ResetsAt > 0 && unixSeconds >= ResetsAt;

    /// <summary>"82%", or "$314 of $500" when the spend is known.</summary>
    public string Amount() => UsedUsd is { } used && LimitUsd is { } limit and > 0
        ? $"{AgentUsage.Cost(used)} of {AgentUsage.Cost(limit)}"
        : Math.Round(UsedPercent).ToString("0", CultureInfo.InvariantCulture) + "%";

    /// <summary>"resets in 2h 14m" within a day, else "resets Tue 09:00" (local time); "" when unknown.</summary>
    public string ResetText(DateTimeOffset now)
    {
        if (ResetsAt <= 0) return "";
        var at = DateTimeOffset.FromUnixTimeSeconds(ResetsAt).ToOffset(now.Offset);
        var left = at - now;
        if (left <= TimeSpan.Zero) return "resets now";
        if (left < TimeSpan.FromDays(1)) return "resets in " + Duration(left);
        return "resets " + at.ToString(left < TimeSpan.FromDays(6) ? "ddd HH:mm" : "MMM d", CultureInfo.InvariantCulture);
    }

    /// <summary>"2h 14m", "14m", "45s".</summary>
    public static string Duration(TimeSpan t)
    {
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes}m";
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : $"{Math.Max(0, (int)t.TotalSeconds)}s";
    }
}

/// <summary>A window crossed one of <see cref="UsageLimitWatch.Thresholds"/>.</summary>
public readonly record struct UsageLimitWarning(UsageLimit Limit, int Threshold);

/// <summary>
/// The latest usage windows the agents reported (they are the account's, so the newest report wins) and the warnings
/// when one fills up: once per window and threshold. Crossing 95% straight away warns once, at 95; a window that resets
/// (a later reset time) can warn again. Kept in memory only: after a restart a full window warns once more.
/// </summary>
public sealed class UsageLimitWatch
{
    /// <summary>Warn at these percentages.</summary>
    public static readonly int[] Thresholds = [80, 95];
    /// <summary>A reset time this much later is a new window, not the same one reported again with a little jitter.</summary>
    private const long NewWindowSeconds = 600;

    private readonly Dictionary<string, UsageLimit> _current = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (long ResetsAt, int Warned)> _warned = new(StringComparer.Ordinal);

    /// <summary>The windows that haven't reset, shortest first.</summary>
    public List<UsageLimit> Current(long unixSeconds) =>
        [.. _current.Values.Where(l => !l.Expired(unixSeconds)).OrderBy(l => l.Order)];

    /// <summary>Takes a report's windows; returns the warnings it set off (most of the time none).</summary>
    public List<UsageLimitWarning> Update(IEnumerable<UsageLimit> limits, long unixSeconds)
    {
        var warnings = new List<UsageLimitWarning>();
        foreach (var l in limits)
        {
            if (l.Expired(unixSeconds)) continue;
            _current[l.Kind] = l;
            int threshold = 0;
            foreach (int t in Thresholds) if (l.UsedPercent >= t) threshold = t;
            if (_warned.TryGetValue(l.Kind, out var w) && l.ResetsAt > w.ResetsAt + NewWindowSeconds) w = (l.ResetsAt, 0); // a new window
            else if (!_warned.ContainsKey(l.Kind)) w = (l.ResetsAt, 0);
            if (threshold > w.Warned)
            {
                warnings.Add(new UsageLimitWarning(l, threshold));
                w.Warned = threshold;
            }
            _warned[l.Kind] = (Math.Max(w.ResetsAt, l.ResetsAt), w.Warned);
        }
        return warnings;
    }
}
