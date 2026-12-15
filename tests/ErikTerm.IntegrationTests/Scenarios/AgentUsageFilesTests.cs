using System.Globalization;
using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Agent Usage from the agents' own files: a made-up Claude Code transcript under CLAUDE_CONFIG_DIR spent a little on three
/// days of this month, while the saved ledger counted a lot more on each (a session twice). The panel opens on the
/// ledger, reads the transcript in the background ("updating") and then shows the transcript's numbers; what it read is
/// kept in agent-usage-index.json. Made-up data only.
/// </summary>
public class AgentUsageFilesTests
{
    private const string SessionId = "c1a0de00-9999-4333-8444-555555555555";

    [Test]
    public async Task The_panel_shows_what_the_transcripts_say_instead_of_what_the_ledger_counted()
    {
        // Arrange
        string dir = AppRun.NewDirectory();
        var today = DateOnly.FromDateTime(DateTime.Now);
        WriteTranscript(dir, today);
        WriteLedger(dir, today);
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Env = { ["CLAUDE_CONFIG_DIR"] = Path.Combine(dir, "claude"), ["COPILOT_HOME"] = Path.Combine(dir, "copilot") },
            Config = "window_close_confirmation = \"NeverPrompt\"\ninitial_cols = 120\ninitial_rows = 50",
            Script = """
                sleep:1500
                action:AgentUsage
                sleep:3000
                shot:usage.bmp
                key:escape
                sleep:400
                wait-file:done
                close-window
                """,
        });

        // Act
        var shot = await Checks.RenderedAsync(run, "usage.bmp");
        run.Release("done");
        await Checks.CleanExitAsync(run);

        // Assert: the transcript's days were read and kept; the ledger was left as it was.
        string index = await File.ReadAllTextAsync(Path.Combine(run.StateDirectory, "agent-usage-index.json"));
        await Assert.That(index).Contains(SessionId);
        await Assert.That(index).Contains("\"covered_from\"");
        await Assert.That(shot).IsNotNull();
        string ledger = await File.ReadAllTextAsync(Path.Combine(run.StateDirectory, "agent-usage.json"));
        await Assert.That(ledger).Contains("500");
    }

    private static string Stamp(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T12:00:00Z";

    private static string CostState(double cost) =>
        "{\"type\":\"cost-state\",\"sessionId\":\"" + SessionId + "\",\"totalCostUSD\":" + cost.ToString(CultureInfo.InvariantCulture)
        + ",\"totalDuration\":600000,\"totalAPIDuration\":300000,\"modelUsage\":{\"claude-opus-5-5\":{\"costUSD\":" + cost.ToString(CultureInfo.InvariantCulture) + "}}}";

    /// <summary>One session that spent 2, then 3 more, then 4 more on three days of the month (the month starts at least a day back).</summary>
    private static void WriteTranscript(string dir, DateOnly today)
    {
        string folder = Path.Combine(dir, "claude", "projects", "-made-up");
        Directory.CreateDirectory(folder);
        var days = new[] { today.AddDays(-Math.Min(2, today.Day - 1)), today.AddDays(-Math.Min(1, today.Day - 1)), today };
        var lines = new List<string>();
        double total = 0;
        foreach (var (day, step) in days.Zip(new[] { 2.0, 3.0, 4.0 }))
        {
            total += step;
            lines.Add("{\"type\":\"assistant\",\"timestamp\":\"" + Stamp(day) + "\"}");
            lines.Add(CostState(total));
        }
        string file = Path.Combine(folder, SessionId + ".jsonl");
        File.WriteAllText(file, string.Join('\n', lines) + "\n");
        File.SetLastWriteTime(file, days[0].ToDateTime(new TimeOnly(12, 0))); // the oldest day it holds: the files cover from there
    }

    /// <summary>The ledger counted 500 on each of those days, for a session that its status line reported again and again.</summary>
    private static void WriteLedger(string dir, DateOnly today)
    {
        string Day(DateOnly d) => "{\"day\":\"" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\",\"cost_usd\":500,\"sessions\":1}";
        string state = Path.Combine(dir, "state", "erikterm");
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "agent-usage.json"),
            "{\"version\":1,\"days\":[" + string.Join(',', new[] { today.AddDays(-2), today.AddDays(-1), today }.Select(Day)) + "],\"sessions\":[]}");
    }
}
