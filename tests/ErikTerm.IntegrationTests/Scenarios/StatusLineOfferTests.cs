using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// The offer to set up erikterm's status line: a stand-in Claude Code (OSC 7501 only) runs with a private
/// CLAUDE_CONFIG_DIR whose settings.json has a status line of its own, so the bar asks; Set Up wraps that one with
/// --passthrough and keeps a backup. Made-up settings only, in the run's directory.
/// </summary>
public class StatusLineOfferTests
{
    private const string Theirs = "oh-my-posh print primary --config \"/made/up/my theme.omp.json\"";

    [Test]
    public async Task Claude_code_without_erikterms_status_line_gets_the_offer_and_set_up_wraps_its_own()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in agent is a sh script

        // Arrange: Claude Code's settings with another status line and a setting of its own.
        string dir = AppRun.NewDirectory();
        string claude = Path.Combine(dir, "claude");
        Directory.CreateDirectory(claude);
        string settings = Path.Combine(claude, "settings.json");
        string original = "{\n  \"model\": \"opus\",\n  \"statusLine\": {\n    \"type\": \"command\",\n    \"command\": \""
            + Theirs.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"\n  }\n}\n";
        await File.WriteAllTextAsync(settings, original);
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Env = { ["CLAUDE_CONFIG_DIR"] = claude },
            Fakes = { ["claude-agent"] = "#!/bin/sh\nprintf '\\033]7501;state=idle:app=claude-code\\033\\\\'\nexec sleep 600\n" },
            Config = "agent_statusline_offer = true\ninitial_cols = 120\ninitial_rows = 30",
            Script = """
                wait-file:running
                sleep:2000
                shot:offer.bmp
                infobar:0
                sleep:1500
                shot:set-up.bmp
                wait-file:done
                close-window
                """,
        });
        string pane = (await run.CliAsync("split-pane", "--right", "--", "claude-agent")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", pane, "--state", "idle", "--timeout", "20s");
        run.Release("running");

        // Act
        var offer = await Checks.RenderedAsync(run, "offer.bmp");
        var setUp = await Checks.RenderedAsync(run, "set-up.bmp");
        run.Release("done");
        await Checks.CleanExitAsync(run);
        string written = await File.ReadAllTextAsync(settings);

        // Assert: the bar went away when Set Up was pressed, and the settings now wrap the status line that was there.
        await Checks.DifferAsync(offer, setUp, because: "the offer bar gave way to the set-up toast");
        await Assert.That(written).Contains(" cli statusline --passthrough '" + Theirs.Replace("\"", "\\\"", StringComparison.Ordinal) + "'");
        await Assert.That(written).Contains("\"model\": \"opus\"");
        await Assert.That(await File.ReadAllTextAsync(settings + ".erikterm-backup")).IsEqualTo(original);
    }
}
