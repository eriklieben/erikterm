using System.Globalization;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Automations;

/// <summary>The words of the Agents list's Automations section: when, and how a run went.</summary>
internal static class AutomationText
{
    public const string NeverRun = "never run";

    /// <summary>"today 09:30", "tomorrow 09:30", "Mon 09:30" within a week, else "12 Jan 09:30"; "never" for none.</summary>
    public static string Next(DateTimeOffset? next, DateTimeOffset now, TimeZoneInfo zone) => next is { } at ? When(at, now, zone) : "never";

    /// <summary>A time near <paramref name="now"/>, in its own words: today, yesterday, tomorrow, a weekday within a week, else the date.</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        int days = (local.Date - TimeZoneInfo.ConvertTime(now, zone).DateTime.Date).Days;
        string time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return days switch
        {
            0 => "today " + time,
            1 => "tomorrow " + time,
            -1 => "yesterday " + time,
            > 1 and < 7 or < -1 and > -7 => local.ToString("ddd", CultureInfo.InvariantCulture) + " " + time,
            _ => local.ToString("d MMM", CultureInfo.InvariantCulture) + " " + time,
        };
    }

    /// <summary>"today 09:30 · done · $1.20", "yesterday 07:00 · skipped (… isn't a git repository)"; <see cref="NeverRun"/> for none.</summary>
    public static string Last(AutomationRun? run, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (run is null) return NeverRun;
        string text = When(DateTimeOffset.FromUnixTimeMilliseconds(run.Started), now, zone) + " · "
            + Outcome(run);
        if (run.State is AutomationRunState.Failed or AutomationRunState.Skipped or AutomationRunState.Closed && run.Detail is { Length: > 0 } why) text += $" ({why})";
        if (AgentUsage.Cost(run.CostUsd) is { } cost && run.CostUsd > 0) text += " · " + cost;
        return text;
    }

    private static string Outcome(AutomationRun run)
    {
        if (run.Published is { } published) return PublishedAs(published);
        return run.Cleaned == true ? "nothing to do" : State(run.State);
    }

    /// <summary>What a run published is a pull request's address, or the branch it pushed.</summary>
    public static bool IsPullRequest(string published) => published.StartsWith("http", StringComparison.Ordinal);

    private static string PublishedAs(string published) => IsPullRequest(published) ? "opened a pull request" : "pushed";

    public static string State(AutomationRunState state) => state switch
    {
        AutomationRunState.Starting => "starting",
        AutomationRunState.Working => "running",
        AutomationRunState.Waiting => "waiting for you",
        AutomationRunState.Done => "done",
        AutomationRunState.Exited => "agent exited",
        AutomationRunState.Closed => "closed",
        AutomationRunState.Failed => "failed",
        _ => "skipped",
    };

    /// <summary>How a run went, in a word or two: "nothing to do", "done, waited", "agent exited", "stopped", ….</summary>
    public static string Result(AutomationRunState state, bool? cleaned, bool? waited, string? reason) => state switch
    {
        _ when cleaned == true => "nothing to do",
        AutomationRunState.Done when waited == true => "done, waited",
        AutomationRunState.Done => "done",
        AutomationRunState.Exited => "agent exited",
        AutomationRunState.Closed => "tab closed",
        AutomationRunState.Skipped => "skipped",
        AutomationRunState.Failed when reason == "budget" => "stopped",
        AutomationRunState.Failed => "failed",
        _ => State(state),
    };

    /// <summary>
    /// automation_digest's text: "5 runs: 3 nothing to do, 1 opened a pull request, 1 done · 2 skipped · $0.84", then a
    /// line for each run that needs a look (a pull request, a failure).
    /// </summary>
    public static string Digest(IReadOnlyList<AutomationLogEntry> entries)
    {
        var ran = entries.Where(e => e.State != AutomationRunState.Skipped).ToList();
        int skipped = entries.Count - ran.Count;
        var kinds = ran.GroupBy(e => e.Published is { } p ? PublishedAs(p) : Result(e.State, e.Cleaned, e.Waited, e.Reason))
            .OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}");
        var parts = new List<string>();
        if (ran.Count > 0) parts.Add($"{ErikTerm.Ui.Counted.Of(ran.Count, "run", "runs")}: {string.Join(", ", kinds)}");
        if (skipped > 0) parts.Add($"{skipped} skipped");
        double cost = ran.Sum(e => e.CostUsd ?? 0);
        if (cost > 0) parts.Add(AgentUsage.Cost(cost) ?? "");
        var text = new System.Text.StringBuilder(string.Join(" · ", parts));
        foreach (var e in ran.Where(e => e.Published is not null || e.State is AutomationRunState.Failed or AutomationRunState.Waiting).Take(5))
            text.Append('\n').Append(e.Automation).Append(": ").Append(e.Published is { } url && IsPullRequest(url) ? url : e.Detail ?? Result(e.State, e.Cleaned, e.Waited, e.Reason));
        return text.ToString();
    }
}
