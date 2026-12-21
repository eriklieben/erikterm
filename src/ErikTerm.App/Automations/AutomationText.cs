using System.Globalization;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Automations;

/// <summary>The words of the Agents list's Automations section: when, and how a run went.</summary>
internal static class AutomationText
{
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

    /// <summary>"today 09:30 · done · $1.20", "yesterday 07:00 · skipped (… isn't a git repository)"; "never run" for none.</summary>
    public static string Last(AutomationRun? run, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (run is null) return "never run";
        string text = When(DateTimeOffset.FromUnixTimeMilliseconds(run.Started), now, zone) + " · " + (run.Cleaned == true ? "nothing to do" : State(run.State));
        if (run.State is AutomationRunState.Failed or AutomationRunState.Skipped or AutomationRunState.Closed && run.Detail is { Length: > 0 } why) text += $" ({why})";
        if (AgentUsage.Cost(run.CostUsd) is { } cost && run.CostUsd > 0) text += " · " + cost;
        return text;
    }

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
}
