using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ErikTerm.App.Ipc;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Cli;

/// <summary>
/// The agent side of <c>erikterm cli</c>: <c>statusline</c> (Claude Code's status line command: forwards model, cost
/// and context use to the pane and prints a line), the hook JSON behind <c>set-agent-status --hook-input</c>, and the
/// <c>agents</c> table.
/// </summary>
internal static class AgentCli
{
    /// <summary>How long statusline waits for erikterm: Claude Code runs it on every update, so it must be quick.</summary>
    public static readonly TimeSpan StatuslineTimeout = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan PassthroughTimeout = TimeSpan.FromSeconds(5);
    private const string ContextWindow = "context_window";
    private const string ModelKey = "model";

    /// <summary>
    /// <c>erikterm cli statusline</c>. Never fails loudly: whatever happens with erikterm, it prints a line and
    /// exits 0 (a broken status line would show up in Claude Code's UI).
    /// </summary>
    public static int Statusline(CliInvocation inv, TextReader stdin, TextWriter stdout, Func<string, string?> env, TimeSpan? timeout = null)
    {
        string json;
        try { json = stdin.ReadToEnd(); }
        catch (IOException) { json = ""; }
        var usage = ParseStatusline(json);
        if (usage is not null)
            usage.Profile = usage.AiCredits is not null
                ? Agents.CopilotAccount.Profile(env("COPILOT_HOME"), env("HOME") ?? env("USERPROFILE"))
                : AgentProfile.FromConfigDir(env("CLAUDE_CONFIG_DIR"), env("HOME") ?? env("USERPROFILE"));

        bool passthrough = inv.Passthrough is { Length: > 0 };
        string? drawn = usage is null ? null : Report(inv, usage, env, askForLine: !passthrough, timeout ?? StatuslineTimeout);
        string line = passthrough ? RunPassthrough(inv.Passthrough!, json) ?? FormatLine(usage) : drawn ?? DrawLine(usage, env);
        stdout.Write(line.EndsWith('\n') ? line : line + "\n");
        stdout.Flush();
        return 0;
    }

    /// <summary>
    /// Reports the usage to the erikterm the pane runs in, if any; returns the line it drew (with its config and caches)
    /// when <paramref name="askForLine"/>, else null.
    /// </summary>
    private static string? Report(CliInvocation inv, UsageInfo usage, Func<string, string?> env, bool askForLine, TimeSpan timeout)
    {
        if (CliMain.ResolveSocket(inv, env, out bool own) is not { } socket) return null;
        var request = new IpcRequest { Command = "report-usage", PaneId = inv.Request.PaneId, Usage = usage };
        if (askForLine) request.ShellPrompt = new PromptQuery { Shell = "statusline", Cwd = usage.Cwd, Path = env("PATH") };
        if (own && request.PaneId is null && int.TryParse(env(IpcPaths.PaneVariable), out int pane)) request.PaneId = pane;
        if (request.PaneId is null && !own) return null; // never attribute usage to some other window's focused pane
        try { return IpcClient.Send(socket, request, timeout) is { Ok: true } r ? r.Output : null; }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or TimeoutException) { return null; /* usage is best effort: the status line still prints */ }
    }

    /// <summary>The line drawn here (outside erikterm, or an erikterm too old to draw it): the plain line, or with a [statusline] table its preset.</summary>
    internal static string DrawLine(UsageInfo? usage, Func<string, string?> env)
    {
        if (usage is null) return "";
        var settings = Prompt.PromptCli.LoadStatusline(null, env);
        if (!settings.Configured) return FormatLine(usage); // no [statusline] table: the plain line, as always
        var builder = new Prompt.PromptBuilder(new Prompt.LocalGitSource(Prompt.PromptCli.LocalGitTimeoutMs, lines: settings.Segments.Contains("diff")), env);
        return builder.Statusline(usage, settings, env("PATH"));
    }

    /// <summary>The compact default line: "Opus 5.5 · $0.42 · 38% ctx", for Copilot "gpt-5.4 · ~$0.42 · 38% ctx".</summary>
    public static string FormatLine(UsageInfo? u) => u is null ? "" : ToAgentUsage(u).Line();

    /// <summary>A report as the pane keeps it.</summary>
    public static AgentUsage ToAgentUsage(UsageInfo u) =>
        new(u.Model, u.CostUsd, u.ContextPercent, u.ContextTokens, u.ContextSize, u.SessionId, u.AiCredits, u.CostEstimated == true,
            AgentProfile.Clean(u.Profile));

    /// <summary>
    /// Claude Code's statusLine JSON → the fields erikterm shows: <c>model.display_name</c>, <c>cost.total_cost_usd</c>,
    /// <c>context_window.used_percentage</c> (else total_input_tokens / context_window_size), <c>session_id</c>,
    /// <c>workspace.current_dir</c>. GitHub Copilot CLI's status line has the same shape plus its billing (see
    /// <see cref="CopilotBilling"/>). Null when it isn't a JSON object.
    /// </summary>
    public static UsageInfo? ParseStatusline(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var u = new UsageInfo
            {
                Model = Str(Get(root, ModelKey, "display_name")) ?? Str(Get(root, ModelKey, "id")) ?? Str(Get(root, ModelKey)),
                CostUsd = Num(Get(root, "cost", "total_cost_usd")),
                ContextPercent = Num(Get(root, ContextWindow, "used_percentage")) ?? Num(Get(root, ContextWindow, "current_context_used_percentage")),
                ContextTokens = (long?)Num(Get(root, ContextWindow, "total_input_tokens")),
                ContextSize = (long?)Num(Get(root, ContextWindow, "context_window_size")),
                SessionId = Str(Get(root, "session_id")),
                Cwd = Str(Get(root, "workspace", "current_dir")) ?? Str(Get(root, "cwd")),
                DurationMs = (long?)Num(Get(root, "cost", "total_duration_ms")),
                ApiDurationMs = (long?)Num(Get(root, "cost", "total_api_duration_ms")),
                Limits = Limits(root),
                Effort = Effort(root),
            };
            CopilotBilling(root, u);
            u.ForkedFrom = TranscriptFork.ParentOf(Str(Get(root, "transcript_path")), u.SessionId);
            if (Prompt.TranscriptCache.Read(Str(Get(root, "transcript_path"))) is { } cache)
                (u.CacheHitPercent, u.CacheTtlSeconds, u.CacheAt) = (cache.HitPercent, cache.TtlSeconds, cache.At);
            if (u.ContextPercent is null && u.ContextTokens is { } t && u.ContextSize is > 0)
                u.ContextPercent = Math.Round(100.0 * t / u.ContextSize.Value, 1);
            if (u.Model is { Length: > 64 }) u.Model = u.Model[..64];
            return u;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The reasoning effort, where an agent's status line puts it: <c>effort</c> (a string, or an object with <c>level</c>),
    /// <c>model.effort</c> or <c>reasoning_effort</c>. Null when it isn't there.
    /// </summary>
    private static string? Effort(JsonElement root)
    {
        string? effort = Str(Get(root, "effort")) ?? Str(Get(root, "effort", "level")) ?? Str(Get(root, ModelKey, "effort"))
            ?? Str(Get(root, "reasoning_effort")) ?? Str(Get(root, ModelKey, "reasoning_effort"));
        return effort is { Length: <= 24 } ? effort : null;
    }

    /// <summary>Nano AIU in one AI credit, and what one credit costs.</summary>
    private const double NanoAiuPerCredit = 1e9, UsdPerCredit = 0.01;

    /// <summary>
    /// GitHub Copilot CLI's billing, which it reports instead of <c>cost.total_cost_usd</c> and <c>rate_limits</c>:
    /// <c>ai_used.total_nano_aiu</c> (usage-based billing since June 2026). AI credits give an estimated cost when the
    /// payload has none: ASSUMPTION (no official schema says so): one AIU is one AI credit, and one AI credit is $0.01.
    /// Legacy premium-request billing isn't supported: <c>cost.total_premium_requests</c> only tells that the payload is
    /// Copilot's. Leaves a payload without either (Claude Code's) alone.
    /// </summary>
    private static void CopilotBilling(JsonElement root, UsageInfo u)
    {
        if (Get(root, "ai_used") is null && Get(root, "cost", "total_premium_requests") is null) return; // not Copilot
        if (Count(Get(root, "ai_used", "total_nano_aiu")) is { } nano) u.AiCredits = nano / NanoAiuPerCredit;
        if (u.CostUsd is null && u.AiCredits is { } credits) (u.CostUsd, u.CostEstimated) = (credits * UsdPerCredit, true);
        // Copilot's total_input_tokens adds up every call of the session: only current_context_tokens is what the context holds.
        u.ContextTokens = (long?)Count(Get(root, ContextWindow, "current_context_tokens"));
    }

    /// <summary>
    /// <c>rate_limits</c>: <c>five_hour</c>, <c>seven_day</c> (claude.ai plans) and <c>spend_limit</c> (a gateway's),
    /// each with <c>used_percentage</c> (0–100) and <c>resets_at</c> (Unix seconds). Each may be missing; null when none is there.
    /// </summary>
    private static List<LimitInfo>? Limits(JsonElement root)
    {
        if (Get(root, "rate_limits") is not { ValueKind: JsonValueKind.Object } limits) return null;
        List<LimitInfo>? list = null;
        foreach (string kind in (ReadOnlySpan<string>)["five_hour", "seven_day", "spend_limit"])
        {
            if (Get(limits, kind) is not { ValueKind: JsonValueKind.Object } w || Num(Get(w, "used_percentage")) is not { } used) continue;
            double? resets = Num(Get(w, "resets_at"));
            (list ??= []).Add(new LimitInfo
            {
                Kind = kind, UsedPercent = Math.Clamp(used, 0, 1000), ResetsAt = resets is > 0 and < 1e11 ? (long)resets.Value : 0,
                UsedUsd = Num(Get(w, "used_usd")), LimitUsd = Num(Get(w, "limit_usd")),
                Period = Str(Get(w, "period")) is { Length: <= 16 } period ? period : null,
            });
        }
        return list;
    }

    /// <summary>
    /// A Claude Code hook's stdin JSON → a short message: Notification's <c>message</c>, PreToolUse's
    /// "Running Bash", UserPromptSubmit's prompt (first line, clipped). Null when there's nothing useful.
    /// </summary>
    public static string? HookMessage(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? text = Str(Get(root, "message"))
                ?? (Str(Get(root, "tool_name")) is { } tool ? "Running " + tool : null)
                ?? Str(Get(root, "prompt"));
            if (text is null) return null;
            text = text.ReplaceLineEndings(" ").Trim();
            if (text.Length > 160) return text[..159] + "…";
            return text.Length == 0 ? null : text;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Kind of wait a hook's Notification describes (Claude Code's notification_type).</summary>
    public static string? HookKind(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Str(Get(doc.RootElement, "notification_type")) switch
            {
                "permission_prompt" or "worker_permission_prompt" => "permission",
                "elicitation_dialog" or "agent_needs_input" or "elicitation_url_dialog" => "question",
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Runs the user's own status line command with the same stdin, through the shell the agents use: /bin/sh, and on
    /// Windows cmd.exe (as GitHub Copilot CLI does). Both ways are UTF-8, so a prompt theme's glyphs come through.
    /// </summary>
    private static string? RunPassthrough(string command, string stdin)
    {
        try
        {
            using var p = Process.Start(PassthroughStart(command, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("ComSpec")));
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            p.StandardInput.Write(stdin);
            p.StandardInput.Close();
            if (!output.Wait(PassthroughTimeout)) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* it exited on its own */ } return null; }
            return output.Result.TrimEnd('\r', '\n');
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// How <see cref="RunPassthrough"/> starts the command: <c>/bin/sh -c CMD</c>, on Windows <c>%ComSpec% /d /s /c "CMD"</c>
    /// (the command line as typed: /s strips the outer quotes and leaves the command's own quoting alone).
    /// </summary>
    public static ProcessStartInfo PassthroughStart(string command, bool windows, string? comSpec)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        string cmd = comSpec is { Length: > 0 } c ? c : "cmd.exe";
        var psi = new ProcessStartInfo(windows ? cmd : "/bin/sh")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = false, UseShellExecute = false,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8,
        };
        if (windows) psi.Arguments = $"/d /s /c \"{command}\"";
        else
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
        }
        return psi;
    }

    /// <summary>The <c>agents</c> table: PANE TAB AGENT STATE FOR COST CTX MESSAGE.</summary>
    public static string FormatAgents(IReadOnlyList<AgentInfo> agents)
    {
        if (agents.Count == 0) return "no coding agents running\n";
        string[] header = ["PANEID", "TAB", "AGENT", "STATE", "FOR", "COST", "CTX", "MESSAGE"];
        var rows = new List<string[]> { header };
        foreach (var a in agents)
            rows.Add([a.PaneId.ToString(CultureInfo.InvariantCulture), (a.TabIndex + 1).ToString(CultureInfo.InvariantCulture), a.Name,
                AgentStateText.Describe(AgentStateText.Parse(a.State) ?? AgentState.None, a.Kind), Duration(a.SecondsInState),
                a.Usage is { } u ? AgentUsage.Amount(u.CostUsd, u.CostEstimated == true) ?? "" : "", a.Usage?.ContextPercent is { } c ? $"{Math.Round(c):0}%" : "", a.Message ?? ""]);
        var sb = new StringBuilder();
        CliTable.Append(sb, rows, rightAligned: 2);
        double total = agents.Sum(a => a.Usage?.CostUsd ?? 0);
        if (total > 0) sb.Append("total ").Append(AgentUsage.Cost(total)).Append('\n');
        return sb.ToString();
    }

    /// <summary>"42s", "3m", "2h 5m".</summary>
    public static string Duration(int seconds) => seconds switch
    {
        < 60 => $"{Math.Max(0, seconds)}s",
        < 3600 => $"{seconds / 60}m",
        _ => $"{seconds / 3600}h {seconds / 60 % 60}m",
    };

    private static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (var p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var next)) return null;
            e = next;
        }
        return e;
    }

    private static string? Str(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s && s.GetString() is { Length: > 0 } v ? v : null;

    /// <summary>A number that can't be negative (a count or a running total), or null.</summary>
    private static double? Count(JsonElement? e) => Num(e) is { } n && n >= 0 ? n : null;

    private static double? Num(JsonElement? e) => e is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
}
