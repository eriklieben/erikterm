using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// The offer to teach an agent erikterm's panes: a stand-in Claude Code (a script called claude, so it is the pane's own
/// program) runs with a private CLAUDE_CONFIG_DIR without the skill, so the bar asks, and Install writes it there.
/// </summary>
public class SkillOfferTests
{
    [Test]
    public async Task Claude_code_without_the_skill_gets_the_offer_and_install_writes_it()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in agent is a sh script

        // Arrange
        string dir = AppRun.NewDirectory();
        string claude = Path.Combine(dir, "claude");
        Directory.CreateDirectory(claude);
        string skill = Path.Combine(claude, "skills", "erikterm", "SKILL.md");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Env = { ["CLAUDE_CONFIG_DIR"] = claude },
            // exec -a: macOS names a script after its shell, and the offer is only for an agent it knows by name
            Fakes = { ["claude"] = "#!/usr/bin/env bash\nprintf '\\033]7501;state=idle:app=claude-code\\033\\\\'\nexec -a claude sleep 120\n" },
            Config = "agent_skill_offer = true\ninitial_cols = 150\ninitial_rows = 30",
            Script = """
                wait-file:running
                sleep:2500
                shot:offer.bmp
                wait-file:seen
                infobar:0
                sleep:1500
                shot:installed.bmp
                wait-file:done
                close-window
                """,
        });
        string pane = (await run.CliAsync("split-pane", "--right", "--", "claude")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", pane, "--state", "idle", "--timeout", "20s");
        run.Release("running");

        // Act
        var offer = await Checks.RenderedAsync(run, "offer.bmp");
        bool before = File.Exists(skill);
        run.Release("seen");
        var installed = await Checks.RenderedAsync(run, "installed.bmp");
        run.Release("done");
        await Checks.CleanExitAsync(run);

        // Assert
        await Checks.DifferAsync(offer, installed, because: "the offer bar gave way to the toast");
        await Assert.That(before).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(skill)).StartsWith("---\nname: erikterm\n");
    }
}
