using System.Globalization;
using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Cli;

/// <summary>
/// <c>erikterm cli rebuild-usage [--days N] [--apply]</c>: works the last days' usage out again from what Claude Code and
/// GitHub Copilot CLI wrote to disk (Agents/UsageRebuild.cs) and shows it against what is saved. With <c>--apply</c> it
/// keeps a copy of <c>agent-usage.json</c> next to it and replaces those days. Needs no running erikterm; one that
/// is running keeps what it adds meanwhile.
/// </summary>
internal static class UsageRebuildCli
{
    /// <param name="paths">Where the files are; null for this machine's.</param>
    /// <param name="zone">Local time; null for this machine's.</param>
    public static int Run(CliInvocation inv, TextWriter stdout, UsagePaths? paths = null, TimeZoneInfo? zone = null, DateTimeOffset? now = null)
    {
        paths ??= UsagePaths.ThisMachine();
        zone ??= TimeZoneInfo.Local;
        var clock = now ?? DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock, zone).DateTime);
        if (AgentCostLedger.LoadStrict(paths.Ledger) is not { } ledger)
        {
            stdout.WriteLine($"{paths.Ledger} can't be read: not changed.");
            return CliExit.Failed;
        }
        var first = today.AddDays(1 - inv.Days);
        var days = new UsageRebuild.Days(zone);
        var scan = UsageRebuild.ReadFiles(paths.ClaudeHome, paths.CopilotHome, first, days, zone);
        if (scan.CoveredFrom is not { } covered)
        {
            stdout.WriteLine($"No Claude Code transcripts in {paths.ClaudeHome} or Copilot CLI logs in {paths.CopilotHome}: nothing to rebuild from.");
            return CliExit.Failed;
        }
        var from = covered > first ? covered : first;
        foreach (var s in ledger.SessionsNotIn(scan.Known, from, today)) days.AddCounted(s);
        var rebuilt = days.Result().Where(d => string.CompareOrdinal(d.Day, AgentCostLedger.DayKey(from)) >= 0).ToList();

        Report(stdout, ledger, rebuilt, scan, from, today);
        if (!inv.Apply)
        {
            stdout.WriteLine("Nothing was changed. Run again with --apply to replace these days (a copy of the file is kept).");
            return CliExit.Ok;
        }
        string backup = Backup(paths.Ledger, clock);
        ledger.ReplaceDays(from, today, rebuilt, days.Names);
        ledger.Write(paths.Ledger, today, clock.ToUnixTimeMilliseconds());
        stdout.WriteLine(backup.Length > 0 ? $"Replaced. The file as it was is kept as {backup}." : "Replaced.");
        return CliExit.Ok;
    }

    /// <summary>Where the files are.</summary>
    public sealed record UsagePaths(string Ledger, string ClaudeHome, string CopilotHome)
    {
        public static UsagePaths ThisMachine() => new(AgentCostLedger.DefaultPath(), AgentSessionFiles.ClaudeHome(), AgentSessionFiles.CopilotHome());
    }

    private static void Report(TextWriter w, AgentCostLedger ledger, List<AgentCostDay> rebuilt, UsageRebuild.Scan scan, DateOnly from, DateOnly today)
    {
        w.WriteLine($"{scan.ClaudeSessions} Claude Code and {scan.CopilotSessions} Copilot CLI sessions read, {AgentCostLedger.DayKey(from)} to {AgentCostLedger.DayKey(today)}.");
        w.WriteLine($"{"day",-11} {"saved",11} {"rebuilt",11} {"sessions",9}");
        double saved = 0, now = 0;
        for (var day = from; day <= today; day = day.AddDays(1))
        {
            var old = ledger.Day(day);
            var d = rebuilt.FirstOrDefault(x => x.Day == AgentCostLedger.DayKey(day));
            if (old.CostUsd == 0 && d is null) continue;
            (saved, now) = (saved + old.CostUsd, now + (d?.CostUsd ?? 0));
            w.WriteLine($"{AgentCostLedger.DayKey(day),-11} {Money(old.CostUsd),11} {Money(d?.CostUsd ?? 0),11} {d?.Sessions ?? 0,9}");
        }
        w.WriteLine($"{"total",-11} {Money(saved),11} {Money(now),11}");
        w.WriteLine("Estimates: a session no transcript is left for keeps what was saved for it, on the day it was last seen.");
    }

    private static string Money(double usd) => "$" + usd.ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>Copies the file to <c>agent-usage.json.&lt;time&gt;.bak</c>; empty when there is none.</summary>
    private static string Backup(string path, DateTimeOffset at)
    {
        if (!File.Exists(path)) return "";
        string copy = $"{path}.{at.ToLocalTime():yyyyMMdd-HHmmss}.bak";
        File.Copy(path, copy, overwrite: true);
        return copy;
    }
}
