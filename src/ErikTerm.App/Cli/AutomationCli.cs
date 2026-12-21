using System.Globalization;
using System.Text;
using System.Text.Json;
using ErikTerm.App.Automations;
using ErikTerm.App.Ipc;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Cli;

/// <summary><c>erikterm cli automation</c>: the list as a table, and <c>log</c>, which reads automation-runs.jsonl itself.</summary>
internal static class AutomationCli
{
    public static string FormatList(IReadOnlyList<AutomationInfo> automations)
    {
        if (automations.Count == 0) return "no automations ([[automation]] in the config)\n";
        var rows = new List<string[]> { new[] { "NAME", "SCHEDULE", "NEXT", "LAST", "MISSED" } };
        foreach (var a in automations)
            rows.Add([a.Running ? a.Name + " (running)" : a.Name, a.Schedule, a.Next, a.Last, a.Missed]);
        var sb = new StringBuilder();
        CliTable.Append(sb, rows, rightAligned: 0);
        return sb.ToString();
    }

    /// <summary>automation log [NAME]: the newest runs first, one line each (--full: with prompt and output), or the entries as JSON.</summary>
    public static int Log(CliInvocation inv, TextWriter stdout, string path)
    {
        var entries = new AutomationLog(path).Read(inv.Request.AutomationName, inv.Limit ?? 20);
        if (inv.Format == "json")
        {
            stdout.Write(JsonSerializer.Serialize(entries, AutomationLogListJsonContext.Default.ListAutomationLogEntry) + "\n");
            return CliExit.Ok;
        }
        stdout.Write(FormatLog(entries, inv.Full, TimeZoneInfo.Local));
        stdout.Flush();
        return CliExit.Ok;
    }

    /// <summary>"Sat Dec 19 14:00  telemetry-check  done  $0.12  14m  nothing changed: …", and with <paramref name="full"/> the prompt and output under it.</summary>
    public static string FormatLog(IReadOnlyList<AutomationLogEntry> entries, bool full, TimeZoneInfo zone)
    {
        if (entries.Count == 0) return "no runs logged yet\n";
        var sb = new StringBuilder();
        var rows = new List<string[]> { new[] { "STARTED", "AUTOMATION", "RESULT", "COST", "TOOK", "DETAIL" } };
        foreach (var e in entries)
        {
            var row = LogRow(e, zone);
            if (!full) { rows.Add(row); continue; }
            CliTable.Append(sb, [rows[0], row], rightAligned: 0);
            AppendDetails(sb, e);
        }
        if (!full) CliTable.Append(sb, rows, rightAligned: 0);
        return sb.ToString();
    }

    private static string[] LogRow(AutomationLogEntry e, TimeZoneInfo zone)
    {
        var started = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(e.Started), zone);
        string took = e.Ended > e.Started && e.State != AutomationRunState.Skipped ? AgentCli.Duration((int)((e.Ended - e.Started) / 1000)) : "";
        string cost = e.CostUsd is > 0 ? AgentUsage.Cost(e.CostUsd.Value) ?? "" : "";
        return [started.ToString("ddd MMM d HH:mm", CultureInfo.InvariantCulture), e.Automation, Result(e), cost, took, e.Detail ?? ""];
    }

    /// <summary>--full: a run's branch, prompt and output, under its row.</summary>
    private static void AppendDetails(StringBuilder sb, AutomationLogEntry e)
    {
        if (e.Branch is { } branch && e.Cleaned != true) sb.Append("  branch  ").Append(branch).Append('\n');
        if (e.Prompt is { } prompt) sb.Append("  prompt  ").Append(prompt.ReplaceLineEndings(" ")).Append('\n');
        if (e.Output is { } output)
        {
            sb.Append("  output\n");
            foreach (var line in output.Split('\n')) sb.Append("    ").Append(line.TrimEnd()).Append('\n');
        }
        sb.Append('\n');
    }

    /// <summary>How a run went, in a word or two.</summary>
    public static string Result(AutomationLogEntry e) => e.State switch
    {
        _ when e.Cleaned == true => "nothing to do",
        AutomationRunState.Done when e.Waited == true => "done, waited",
        AutomationRunState.Done => "done",
        AutomationRunState.Exited => "agent exited",
        AutomationRunState.Closed => "tab closed",
        AutomationRunState.Skipped => "skipped",
        AutomationRunState.Failed when e.Reason == "budget" => "stopped",
        AutomationRunState.Failed => "failed",
        _ => e.State.ToString().ToLowerInvariant(),
    };
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<AutomationLogEntry>))]
internal sealed partial class AutomationLogListJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
