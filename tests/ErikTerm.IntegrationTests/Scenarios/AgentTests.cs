using TUnit.Core.Enums;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Coding agents in panes (stand-ins reporting with OSC 7501, as Claude Code does): their status on the tabs, the
/// Agents overview, sending to an agent, closing an agent's pane, and recent commands from OSC 133.
/// </summary>
public class AgentTests
{
    [Test]
    [RunOn(OS.Linux)]
    public async Task The_computer_is_kept_awake_while_an_agent_works()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Config = "stay_awake = \"always\"\nwindow_close_confirmation = \"NeverPrompt\"",
            Script = """
                wait-file:done
                close-window
                """,
        });

        // Act
        string agent = (await run.CliAsync("split-pane", "--right", "--", "claude")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", agent, "--state", "working", "--timeout", "20s");
        await Wait.UntilAsync(() => run.Calls.Any(c => c.StartsWith("systemd-inhibit", StringComparison.Ordinal)), "sleep is blocked");

        // Assert: asked once, for sleep only.
        await Assert.That(run.Calls.Count(c => c.StartsWith("systemd-inhibit", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(run.Calls.Single(c => c.StartsWith("systemd-inhibit", StringComparison.Ordinal))).Contains("[--what=sleep]");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task The_agents_overview_lists_the_agents_and_jumps_to_one()
    {
        // Arrange: two agents in splits next to the shell, one waiting for permission.
        await using var run = AppRun.Start(new Scenario
        {
            Config = "window_close_confirmation = \"AlwaysPrompt\"",
            Script = $"""
                wait-file:agents
                {AppRun.FeedFile("agent.vt")}
                sleep:800
                shot:status.bmp
                action:AgentsOverview
                sleep:600
                shot:overview.bmp
                key:down
                key:up
                key:down
                key:enter
                sleep:500
                wait-file:jumped
                action:AgentsOverview
                sleep:400
                type:claude
                key:escape
                action:SendToAgent
                sleep:400
                key:escape
                action:ActivatePaneDirection(Right)
                action:CloseCurrentPane
                sleep:500
                shot:close-agent.bmp
                key:escape
                sleep:300
                wait-file:done
                close-window
                sleep:500
                key:enter
                """,
        });
        string a = (await run.CliAsync("split-pane", "--right", "--", "claude", "--resume")).Trim();
        string b = (await run.CliAsync("split-pane", "--bottom", "--pane-id", a, "--", "codex")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", b, "--state", "working", "--timeout", "20s");
        await run.CliAsync("activate-pane-direction", "Left");
        run.Release("agents");

        // Act / Assert 1: the overview draws over the window and lists the agents.
        var status = await Checks.RenderedAsync(run, "status.bmp");
        var overview = await Checks.RenderedAsync(run, "overview.bmp");
        await Checks.DifferAsync(status, overview, because: "the agents overview");
        string agents = await run.CliAsync("agents", "--format", "json");
        await Assert.That(agents).Contains("\"pane_id\": " + a);
        await Assert.That(agents).Contains("\"pane_id\": " + b);

        // Assert 2: Enter on an entry focuses that agent's pane.
        var panes = await run.WaitForPanesAsync(p => p.Single(x => x.Bool("is_active")).Int("pane_id") != 1);
        run.Release("jumped");

        // Assert 3: closing an agent's pane asks first (Escape keeps it).
        await Checks.RenderedAsync(run, "close-agent.bmp");
        panes = await run.PanesAsync();
        await Assert.That(panes.Length).IsEqualTo(3);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Agent_usage_shows_what_the_status_line_reported_and_keeps_the_day_total()
    {
        // Arrange: a stand-in agent that reports like Claude Code's status line, with its usage windows, then waits.
        long resets = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 2 * 3600;
        string json = "{\"session_id\":\"it-usage-1\",\"model\":{\"display_name\":\"Opus\"},\"cost\":{\"total_cost_usd\":1.84,"
            + "\"total_duration_ms\":600000,\"total_api_duration_ms\":240000},\"context_window\":{\"used_percentage\":38},"
            + $"\"rate_limits\":{{\"five_hour\":{{\"used_percentage\":84,\"resets_at\":{resets}}},"
            + $"\"seven_day\":{{\"used_percentage\":41,\"resets_at\":{resets + 3 * 86400}}}}}}}";
        string agent = "#!/bin/sh\nprintf '\\033]7501;state=working:app=claude-code\\033\\\\'\n"
            + "\"$FAKE_ERIKTERM\" cli statusline <<'EOF'\n" + json + "\nEOF\nexec sleep 600\n";
        await using var run = AppRun.Start(new Scenario
        {
            Config = "window_close_confirmation = \"NeverPrompt\"",
            Env = { ["FAKE_ERIKTERM"] = Platform.ShPath(AppRun.Executable) },
            Fakes = { ["usage-agent"] = agent },
            Script = """
                wait-file:reported
                shot:before.bmp
                action:AgentUsage
                sleep:600
                shot:usage.bmp
                key:escape
                sleep:400
                shot:closed.bmp
                wait-file:done
                close-window
                """,
        });
        string pane = (await run.CliAsync("split-pane", "--right", "--", "usage-agent")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", pane, "--state", "working", "--timeout", "20s");
        for (int i = 0; i < 100 && !(await run.CliAsync("agents", "--format", "json")).Contains("1.84", StringComparison.Ordinal); i++)
            await Task.Delay(200);
        run.Release("reported");

        // Act / Assert 1: the panel draws over the window and Escape closes it.
        var before = await Checks.RenderedAsync(run, "before.bmp");
        var usage = await Checks.RenderedAsync(run, "usage.bmp");
        var closed = await Checks.RenderedAsync(run, "closed.bmp");
        await Checks.DifferAsync(before, usage, because: "the Agent Usage panel");
        await Checks.DifferAsync(usage, closed, because: "Escape closes the panel");
        run.Release("done");
        await Checks.CleanExitAsync(run);

        // Assert 2: quitting saved the session's cost under today.
        string ledger = await File.ReadAllTextAsync(Path.Combine(run.StateDirectory, "agent-usage.json"));
        await Assert.That(ledger).Contains("\"id\":\"it-usage-1\"");
        await Assert.That(ledger).Contains("\"cost_usd\":1.84");
    }

    [Test]
    public async Task Recent_commands_from_shell_marks_run_again_from_the_palette()
    {
        // Arrange: a command with OSC 133 marks (cmdline_url), finished; then the palette's Run again entry. The marks
        // carry the key erikterm gave the pane's shell, as an integration script sends it: without it the command line
        // could be anything a program printed, and is not remembered.
        await using var run = AppRun.Start(new Scenario
        {
            Script = """
                wait-file:ran
                action:ActivateCommandPalette
                type:echo recent-
                sleep:500
                shot:recent.bmp
                key:enter
                sleep:800
                wait-file:done
                close-window
                """,
        });
        string script = run.WriteScript("marks.sh", """
            printf '\033]7;file://localhost%s\033\\' "PWD_HERE"
            printf '\033]133;A\033\\$ \033]133;B\033\\echo recent-$((20+3))\r\n\033]133;C;key=%s;cmdline_url=echo%%20recent-%%24((20%%2B3))\033\\' "$ERIKTERM_MARK_KEY"
            echo recent-$((20+3))
            printf '\033]133;D;0\033\\'
            """.Replace("PWD_HERE", Platform.ShellPwd));

        // Act
        await run.TypeAsync($"sh '{Platform.ShPath(script)}'");
        await run.WaitForTextAsync("recent-23");
        await Task.Delay(500);
        run.Release("ran");
        await Checks.RenderedAsync(run, "recent.bmp");

        // Assert: the palette's entry puts the command line at the prompt (to check before running it); Enter runs it.
        await WaitForCountAsync(run, "echo recent-$((20+3))", 2);
        await run.TypeAsync("");
        string text = await WaitForCountAsync(run, "recent-23", 2);
        await Assert.That(text).DoesNotContain("not found");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    private static async Task<string> WaitForCountAsync(AppRun run, string needle, int count, int timeoutMs = 20_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string text = "";
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            text = await run.CliAsync("get-text");
            int n = 0;
            for (int at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + 1, StringComparison.Ordinal)) n++;
            if (n >= count) return text;
            await Task.Delay(200);
        }
        throw new TimeoutException($"\"{needle}\" never appeared {count} times:\n{text}");
    }
}
