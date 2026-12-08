using System.Globalization;
using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Usage per model, drawn: a stand-in Claude Code and a stand-in GitHub Copilot CLI report through the status line, with
/// made-up session files under CLAUDE_CONFIG_DIR and COPILOT_HOME in the run's directory (Opus in the main transcript and
/// Haiku in a subagent; five Copilot models and Copilot Fusion's switches). Their expanded boxes list the models (the
/// Copilot one folded to three, then unfolded), Agent Usage's By model groups a seeded month per agent for each period,
/// and Agent Sessions' details show each session's models. Made-up data only.
/// </summary>
public class AgentModelsTests
{
    private const string ClaudeId = "c1a0de00-2222-4333-8444-555555555555";
    private const string CopilotId = "c0b11070-2222-4333-8444-555555555555";

    [Test]
    public async Task The_models_draw_in_the_box_in_agent_usage_and_in_the_session_details()
    {
        // Arrange: a repository folder with one session of each agent, and a month of per-model costs in the ledger.
        string dir = AppRun.NewDirectory();
        string repo = Path.Combine(dir, "cwd");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        WriteClaudeSession(dir, repo);
        WriteCopilotSession(dir, repo);
        WriteLedger(dir);
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = repo,
            Env =
            {
                ["CLAUDE_CONFIG_DIR"] = Path.Combine(dir, "claude"), ["COPILOT_HOME"] = Path.Combine(dir, "copilot"),
                ["FAKE_ERIKTERM"] = Platform.ShPath(AppRun.Executable),
            },
            Fakes = { ["claude-agent"] = Agent("claude-code", ClaudeStatus()), ["copilot-agent"] = Agent("copilot", CopilotStatus()) },
            Config = $"default_prog = [{Platform.Toml(Platform.Shell)}, \"-c\", \"stty raw -echo; exec cat > /dev/null\"]\n"
                + "window_close_confirmation = \"NeverPrompt\"\nagent_status_box = \"Expanded\"\ninitial_cols = 150\ninitial_rows = 40",
            Script = """
                wait-file:reported
                sleep:2500
                shot:boxes.bmp
                boxmore
                sleep:400
                shot:boxes-unfolded.bmp
                boxmore
                sleep:300
                action:AgentUsage
                sleep:600
                shot:usage-month.bmp
                key:tab
                sleep:300
                shot:usage-today.bmp
                key:tab
                sleep:300
                shot:usage-week.bmp
                key:escape
                sleep:400
                action:AgentSessions
                sleep:1500
                key:d
                sleep:1500
                shot:details-first.bmp
                key:escape
                key:down
                key:d
                sleep:1500
                shot:details-second.bmp
                key:escape
                key:escape
                sleep:300
                wait-file:done
                close-window
                """,
        });
        string claude = (await run.CliAsync("split-pane", "--right", "--", "claude-agent")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", claude, "--state", "idle", "--timeout", "20s");
        string copilot = (await run.CliAsync("split-pane", "--bottom", "--pane-id", claude, "--", "copilot-agent")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", copilot, "--state", "idle", "--timeout", "20s");
        for (int i = 0; i < 100; i++)
        {
            string agents = await run.CliAsync("agents", "--format", "json");
            if (agents.Contains(ClaudeId, StringComparison.Ordinal) && agents.Contains(CopilotId, StringComparison.Ordinal)) break;
            await Task.Delay(200);
        }
        run.Release("reported");

        // Act
        var boxes = await Checks.RenderedAsync(run, "boxes.bmp");
        var unfolded = await Checks.RenderedAsync(run, "boxes-unfolded.bmp");
        var month = await Checks.RenderedAsync(run, "usage-month.bmp");
        var today = await Checks.RenderedAsync(run, "usage-today.bmp");
        var week = await Checks.RenderedAsync(run, "usage-week.bmp");
        var first = await Checks.RenderedAsync(run, "details-first.bmp");
        var second = await Checks.RenderedAsync(run, "details-second.bmp");

        // Assert 1: "+2 more" unfolds the Copilot box, Tab changes the period, and each session has its own details.
        await Checks.DifferAsync(boxes, unfolded, share: 0.0005, because: "the Copilot box unfolded to all five models");
        await Checks.DifferAsync(boxes, month, because: "the Agent Usage panel");
        await Checks.DifferAsync(month, today, share: 0.0005, because: "By model for today");
        await Checks.DifferAsync(today, week, share: 0.0005, because: "By model for the last 7 days");
        await Checks.DifferAsync(first, second, share: 0.0005, because: "the other session's details");
        run.Release("done");
        await Checks.CleanExitAsync(run);

        // Assert 2: quitting saved both sessions' models, each under its agent (Copilot's Claude model too).
        string ledger = await File.ReadAllTextAsync(Path.Combine(run.StateDirectory, "agent-usage.json"));
        await Assert.That(ledger).Contains("\"claude-code/claude-opus-5-5\"");
        await Assert.That(ledger).Contains("\"claude-code/claude-haiku-5-5\"");
        await Assert.That(ledger).Contains("\"copilot-cli/claude-sonnet-5-5\"");
        await Assert.That(ledger).Contains("\"copilot-cli/gpt-5.4\"");
        await Assert.That(ledger).Contains("\"copilot-cli/claude-sonnet-5-5\":\"Claude Sonnet 5.5\""); // the names Copilot gave them
    }

    /// <summary>A stand-in agent: reports its state (OSC 7501) and its status line once, then waits.</summary>
    private static string Agent(string app, string status) =>
        $"#!/bin/sh\nprintf '\\033]7501;state=idle:app={app}\\033\\\\'\n"
        + "\"$FAKE_ERIKTERM\" cli statusline <<'EOF'\n" + status + "\nEOF\nexec sleep 600\n";

    private static string ClaudeStatus() =>
        "{\"session_id\":\"" + ClaudeId + "\",\"model\":{\"display_name\":\"Opus 5.5\"},\"cost\":{\"total_cost_usd\":2.4,"
        + "\"total_duration_ms\":600000,\"total_api_duration_ms\":240000},\"context_window\":{\"used_percentage\":38}}";

    private static string CopilotStatus() =>
        "{\"session_id\":\"" + CopilotId + "\",\"model\":{\"id\":\"gpt-5.4\",\"display_name\":\"GPT-5.4\"},"
        + "\"cost\":{\"total_api_duration_ms\":30000,\"total_duration_ms\":61000},\"ai_used\":{\"total_nano_aiu\":95000000000},"
        + "\"context_window\":{\"context_window_size\":200000,\"current_context_tokens\":76000,\"current_context_used_percentage\":38}}";

    /// <summary>Claude Code's transcript (Opus) and one subagent's (Haiku), with the folder and a title for the browser.</summary>
    private static void WriteClaudeSession(string dir, string repo)
    {
        string folder = Path.Combine(dir, "claude", "projects", "-made-up");
        Directory.CreateDirectory(Path.Combine(folder, ClaudeId, "subagents"));
        string cwd = repo.Replace("\\", "\\\\", StringComparison.Ordinal);
        var main = new List<string>
        {
            "{\"type\":\"user\",\"cwd\":\"" + cwd + "\",\"timestamp\":\"2026-12-01T09:00:00Z\",\"message\":{\"content\":\"made up\"}}",
            "{\"type\":\"ai-title\",\"aiTitle\":\"Models in the box\"}",
        };
        for (int i = 0; i < 12; i++) main.Add(Assistant($"msg_main_{i}", "claude-opus-5-5", cwd, 2_000, 900, 4_000, 60_000));
        File.WriteAllText(Path.Combine(folder, ClaudeId + ".jsonl"), string.Join('\n', main) + "\n");
        var sub = Enumerable.Range(0, 5).Select(i => Assistant($"msg_sub_{i}", "claude-haiku-5-5", cwd, 3_000, 700, 1_000, 20_000));
        File.WriteAllText(Path.Combine(folder, ClaudeId, "subagents", "agent-made-up.jsonl"), string.Join('\n', sub) + "\n");
    }

    private static string Assistant(string id, string model, string cwd, int input, int output, int write, int read) =>
        "{\"type\":\"assistant\",\"cwd\":\"" + cwd + "\",\"requestedModel\":\"" + model + "\",\"message\":{\"id\":\"" + id
        + "\",\"model\":\"" + model + "\",\"content\":[{\"type\":\"text\",\"text\":\"made up\"}],\"usage\":{\"input_tokens\":" + input
        + ",\"cache_creation_input_tokens\":" + write + ",\"cache_read_input_tokens\":" + read + ",\"output_tokens\":" + output + "}}}";

    /// <summary>Copilot CLI's events: five models' usage records and Fusion's picks (three switches), and its workspace.</summary>
    private static void WriteCopilotSession(string dir, string repo)
    {
        string folder = Path.Combine(dir, "copilot", "session-state", CopilotId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "workspace.yaml"),
            $"id: {CopilotId}\ncwd: {repo}\nclient_name: cli\nlast_client_name: cli\nname: Copilot models\nuser_named: false\nsummary_count: 0\nfork_count: 0\n");
        var start = DateTime.UtcNow.AddMinutes(-90);
        string At(int minutes) => start.AddMinutes(minutes).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string[] events =
        [
            Fusion("mai-code-2-flash", At(0)),
            UsageRecord("mai-code-2-flash", "MAI Code 2 Flash", 9_000_000_000),
            Fusion("gpt-5.4", At(20)),
            UsageRecord("gpt-5.4", "GPT-5.4", 41_000_000_000),
            UsageRecord("gpt-5.4", "GPT-5.4", 12_000_000_000),
            Fusion("claude-sonnet-5-5", At(45)),
            UsageRecord("claude-sonnet-5-5", "Claude Sonnet 5.5", 18_000_000_000),
            UsageRecord("gpt-6.2-sol", "GPT-6.2 Sol", 11_000_000_000),
            UsageRecord("gemini-3-pro", "Gemini 3 Pro", 4_000_000_000),
            Fusion("gpt-5.4", At(70)),
        ];
        File.WriteAllText(Path.Combine(folder, "events.jsonl"), string.Join('\n', events) + "\n");
    }

    private static string UsageRecord(string model, string display, long nanoAiu) =>
        "{\"type\":\"session.usage_record\",\"data\":{\"usage\":{\"model\":\"" + model + "\",\"modelDisplayName\":\"" + display
        + "\",\"copilotUsage\":{\"totalNanoAiu\":" + nanoAiu + "},\"inputTokens\":12000,\"outputTokens\":900,"
        + "\"cacheReadTokens\":8000,\"cacheWriteTokens\":0}}}";

    private static string Fusion(string model, string at) =>
        "{\"type\":\"session.auto_mode_resolved\",\"data\":{\"chosenModel\":\"" + model + "\"},\"timestamp\":\"" + at + "\"}";

    /// <summary>Per-model costs of both agents today, three days ago and six days ago (a model Copilot ran is a Claude one).</summary>
    private static void WriteLedger(string dir)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        string Day(int ago, double total, string models) =>
            "{\"day\":\"" + today.AddDays(-ago).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\",\"cost_usd\":"
            + total.ToString(CultureInfo.InvariantCulture) + ",\"sessions\":2,\"models\":{" + models + "}}";
        string days = string.Join(',',
            Day(0, 3.2, "\"claude-code/claude-opus-5-5\":{\"cost_usd\":2.1},\"copilot-cli/gpt-5.4\":{\"cost_usd\":0.8},\"copilot-cli/claude-sonnet-5-5\":{\"cost_usd\":0.3}"),
            Day(3, 9.6, "\"claude-code/claude-opus-5-5\":{\"cost_usd\":7.4},\"claude-code/claude-haiku-5-5\":{\"cost_usd\":0.6},"
                + "\"copilot-cli/gpt-5.4\":{\"cost_usd\":1.1},\"copilot-cli/mai-code-2-flash\":{\"cost_usd\":0.5}"),
            Day(6, 5.5, "\"claude-code/claude-opus-5-5\":{\"cost_usd\":4.2},\"claude-code/claude-haiku-5-5\":{\"cost_usd\":0.4},"
                + "\"copilot-cli/claude-sonnet-5-5\":{\"cost_usd\":0.9}"));
        string state = Path.Combine(dir, "state", "erikterm");
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "agent-usage.json"), "{\"version\":1,\"days\":[" + days + "],\"sessions\":[]}");
    }
}
