namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Agent Sessions… over made-up Claude Code and Copilot CLI session files (CLAUDE_CONFIG_DIR and COPILOT_HOME point into
/// the run's directory): the list, its details, the filter and the scope draw, and Enter resumes the selected session
/// with the stand-in claude in a new split in the session's folder.
/// </summary>
public class SessionBrowserTests
{
    private const string ClaudeId = "11111111-2222-4333-8444-555555555555";
    private const string OtherId = "99999999-2222-4333-8444-555555555555";
    private const string CopilotId = "aaaaaaaa-2222-4333-8444-555555555555";

    [Test]
    public async Task The_browser_lists_filters_and_resumes_a_session_in_a_split()
    {
        // Arrange: the pane's folder is a repository with one Claude Code session; another folder has one more of each.
        string dir = AppRun.NewDirectory();
        string repo = Path.Combine(dir, "cwd");
        string other = Path.Combine(dir, "elsewhere");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(other);
        WriteClaude(dir, ClaudeId, repo, "Integration session", DateTime.UtcNow.AddMinutes(-5));
        WriteClaude(dir, OtherId, other, "Elsewhere session", DateTime.UtcNow.AddMinutes(-1));
        string copilot = Path.Combine(dir, "copilot", "session-state", CopilotId);
        Directory.CreateDirectory(copilot);
        File.WriteAllText(Path.Combine(copilot, "workspace.yaml"), $"id: {CopilotId}\ncwd: {other}\nclient_name: cli\nlast_client_name: cli\nname: Copilot session\nuser_named: false\nsummary_count: 0\nfork_count: 0\n");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Env = { ["CLAUDE_CONFIG_DIR"] = Path.Combine(dir, "claude"), ["COPILOT_HOME"] = Path.Combine(dir, "copilot") },
            Config = $"default_prog = [{Platform.Toml(Platform.Shell)}, \"-c\", \"stty raw -echo; exec cat > /dev/null\"]\nwindow_close_confirmation = \"NeverPrompt\"",
            Script = """
                sleep:500
                shot:base.bmp
                action:AgentSessions
                sleep:1500
                shot:list.bmp
                key:d
                sleep:400
                shot:details.bmp
                key:escape
                key:/
                type:integr
                sleep:400
                shot:filter.bmp
                key:escape
                key:tab
                sleep:400
                shot:all.bmp
                key:tab
                key:enter
                wait-file:done
                close-window
                """,
        });

        // Act
        var baseline = await Checks.RenderedAsync(run, "base.bmp");
        var list = await Checks.RenderedAsync(run, "list.bmp");
        var details = await Checks.RenderedAsync(run, "details.bmp");
        var filter = await Checks.RenderedAsync(run, "filter.bmp");
        var all = await Checks.RenderedAsync(run, "all.bmp");
        await Wait.UntilAsync(() => run.Calls.Any(c => c.StartsWith("claude", StringComparison.Ordinal)), "the resumed claude started");

        // Assert
        await Checks.DifferAsync(baseline, list, because: "the sessions list");
        await Checks.DifferAsync(list, details, because: "the details");
        await Checks.DifferAsync(details, filter, because: "the filter");
        await Checks.DifferAsync(list, all, because: "every folder");
        await Assert.That(run.Calls).Contains($"claude [--resume] [{ClaudeId}]");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    private static void WriteClaude(string dir, string id, string cwd, string title, DateTime written)
    {
        string folder = Path.Combine(dir, "claude", "projects", "-made-up");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, id + ".jsonl");
        string json = cwd.Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(file,
            "{\"type\":\"user\",\"cwd\":\"" + json + "\",\"timestamp\":\"2026-12-01T09:00:00Z\",\"message\":{\"content\":\"made up\"}}\n" +
            "{\"type\":\"assistant\",\"cwd\":\"" + json + "\",\"requestedModel\":\"made-up-model\",\"message\":{\"model\":\"made-up-model\"}}\n" +
            "{\"type\":\"ai-title\",\"aiTitle\":\"" + title + "\"}\n");
        File.SetLastWriteTimeUtc(file, written);
    }
}
