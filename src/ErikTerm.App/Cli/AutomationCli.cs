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
    public const string Command = "automation";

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

    /// <summary>automation digest: the last 24 hours as automation_digest's notification says them.</summary>
    public static int Digest(TextWriter stdout, string path)
    {
        long since = DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeMilliseconds();
        var entries = new AutomationLog(path).Read(limit: 2000).Where(e => e.Ended >= since).ToList();
        stdout.Write(entries.Count == 0 ? "no automation runs in the last 24 hours\n" : AutomationText.Digest(entries) + "\n");
        return CliExit.Ok;
    }

    /// <summary>automation diagram NAME: the automation in the config file as Mermaid text.</summary>
    public static int Diagram(string name, TextWriter stdout, TextWriter stderr, string configPath)
    {
        var loaded = Config.SettingsLoader.Load(configPath);
        if (loaded.Settings.Automations.FirstOrDefault(a => a.Name == name) is { } automation)
        {
            stdout.Write(AutomationDiagram.Mermaid(automation));
            stdout.Flush();
            return CliExit.Ok;
        }
        // A mistake in the file is the likelier reason that it isn't there.
        foreach (string problem in loaded.Diagnostics) stderr.WriteLine(problem);
        stderr.WriteLine($"erikterm cli: no automation named '{name}' in {configPath}");
        return CliExit.Failed;
    }

    /// <summary>
    /// What with-env starts: <paramref name="program"/> (found for argv[0]) as ToolRunner starts a tool, so on Windows an
    /// npm-installed agent's .cmd shim runs its node.exe and script with the arguments as they are; with
    /// <paramref name="env"/> set.
    /// </summary>
    internal static System.Diagnostics.ProcessStartInfo WithEnvStartInfo(string program, IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string> env, string? pathVar, bool windows)
    {
        var psi = Integrations.ToolRunner.StartInfo(program, argv, pathVar, windows);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        return psi;
    }

    /// <summary>
    /// with-env NAME=value… -- PROGRAM ARGS…: runs the program with the variables set, in this console, and exits with its
    /// exit code. A worktree launch on Windows starts an automation's agent this way to give it its profile.
    /// </summary>
    public static int WithEnv(CliInvocation inv, TextWriter stderr)
    {
        var argv = inv.Request.Argv!;
        string program = Integrations.ToolRunner.ProgramPath(argv[0]) ?? argv[0];
        var psi = WithEnvStartInfo(program, argv, inv.Request.AgentEnvironment ?? [], Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows());
        try
        {
            using var process = System.Diagnostics.Process.Start(psi);
            if (process is null) { stderr.WriteLine($"erikterm cli: couldn't start {argv[0]}"); return 127; }
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            stderr.WriteLine($"erikterm cli: couldn't start {argv[0]}: {ex.Message}");
            return 127;
        }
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
    public static string Result(AutomationLogEntry e) => e.Published switch
    {
        null => AutomationText.Result(e.State, e.Cleaned, e.Waited, e.Reason),
        var published when AutomationText.IsPullRequest(published) => "opened a PR",
        _ => "pushed",
    };
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<AutomationLogEntry>))]
internal sealed partial class AutomationLogListJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
