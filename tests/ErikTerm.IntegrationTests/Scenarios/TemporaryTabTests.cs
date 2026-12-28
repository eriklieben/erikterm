using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>A pill opened in a temporary tab: back to a pill when the user leaves it, an ordinary tab once it is kept.</summary>
public class TemporaryTabTests
{
    private static int TabsOf(System.Text.Json.JsonElement[] panes) => panes.Select(p => p.Int("tab_id")).Distinct().Count();

    [Test]
    public async Task A_pill_opens_in_a_tab_that_goes_when_left_and_stays_when_kept()
    {
        // Arrange: two servers of the same pane, the second one a pill
        await using var run = AppRun.Start(new Scenario
        {
            Env = new() { ["ET"] = Platform.ShPath(AppRun.Executable) },
            Config = "initial_cols = 120\ninitial_rows = 24",
            Script = """
                wait-file:pill
                action:ToggleTemporaryTab
                sleep:600
                shot:temporary.bmp
                wait-file:leave
                action:ActivateTab(0)
                sleep:600
                shot:left.bmp
                wait-file:again
                action:ToggleTemporaryTab
                sleep:300
                action:KeepTemporaryTab
                sleep:600
                shot:kept.bmp
                action:ActivateTab(0)
                sleep:600
                shot:home.bmp
                wait-file:done
                close-window
                """,
        });
        int caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id");
        const string Server = "\"$ET\" cli run -- sh -c 'echo server-$0; while [ ! -e stop ]; do sleep 0.2; done'";
        await run.CliAsync("send-text", "--no-paste", "--pane-id", caller.ToString(), $"{Server} 1; {Server} 2\r");
        var started = await run.WaitForPanesAsync(p => p.Length == 3 && p.Any(x => x.Bool("parked")));
        int pill = started.Single(p => p.Bool("parked")).Int("pane_id");

        // Act
        run.Release("pill");
        await run.WaitForFileAsync("temporary.bmp");
        var temporary = await run.PanesAsync();
        run.Release("leave");
        await run.WaitForFileAsync("left.bmp");
        var left = await run.PanesAsync();
        run.Release("again");
        await run.WaitForFileAsync("home.bmp");
        var kept = await run.PanesAsync();

        // Assert
        await Assert.That(TabsOf(temporary)).IsEqualTo(1); // no pane moved: an agent's tmux commands find it where it was
        await Assert.That(temporary.Single(p => p.Bool("is_active")).Int("pane_id")).IsEqualTo(pill);
        await Assert.That(left.Single(p => p.Bool("parked")).Int("pane_id")).IsEqualTo(pill);
        await Assert.That(left.Single(p => p.Bool("is_active")).Int("pane_id")).IsEqualTo(caller);
        await Assert.That(TabsOf(kept)).IsEqualTo(2);
        await Assert.That(kept.Any(p => p.Bool("parked"))).IsFalse();
        await Assert.That(kept.Length).IsEqualTo(3); // the user went away from it, and it is still there
        var shown = await Checks.RenderedAsync(run, "temporary.bmp");
        await Checks.DifferAsync(shown, await Checks.RenderedAsync(run, "left.bmp"), because: "it is a pill again");
        await Checks.DifferAsync(shown, await Checks.RenderedAsync(run, "kept.bmp"), because: "the tab is an ordinary one");
        await File.WriteAllTextAsync(Path.Combine(run.Directory, "cwd", "stop"), "");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_teammate_brings_the_command_and_the_todo_list_it_asked_for()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = new() { ["ET"] = Platform.ShPath(AppRun.Executable) },
            Config = "tmux_agent_panes = \"pills\"\ninitial_cols = 150\ninitial_rows = 34",
            Script = """
                wait-file:team
                sleep:500
                shot:pill.bmp
                action:ToggleTemporaryTab
                sleep:700
                shot:temporary.bmp
                wait-file:back
                action:ActivateTabRelative(-1)
                sleep:600
                shot:back.bmp
                wait-file:done
                close-window
                """,
        });
        string mate = run.WriteScript("mate.sh", """
            printf '# Wheel shadows\n- [x] Find the light\n- [~] Soften the edge\n- [ ] Compare pictures\n' | "$ET" cli todo --right
            "$ET" cli run --bottom -- sh -c 'echo "42 tests passed"; while [ ! -e stop ]; do sleep 0.2; done'
            echo "teammate ready"
            exec sleep 600
            """);
        string script = run.WriteScript("team.sh", $"""
            export CLAUDECODE=1 AI_AGENT=claude-code_2.1.0_test CLAUDE_CODE_ENTRYPOINT=cli
            new=$(tmux split-window -d -t "$TMUX_PANE" -h -l 70% -P -F '#{"{pane_id}"}' -- cat)
            tmux respawn-pane -k -t "$new" -- "sh -c 'exec sh {Platform.ShPath(mate)}' x --agent-id wheels@team --agent-name wheels --team-name team --agent-color blue"
            """);

        // Act
        await run.TypeAsync($"sh '{Platform.ShPath(script)}'");
        var before = await run.WaitForPanesAsync(p => p.Length == 4);
        run.Release("team");
        await run.WaitForFileAsync("temporary.bmp");
        var temporary = await run.PanesAsync();
        run.Release("back");
        await run.WaitForFileAsync("back.bmp");
        var back = await run.PanesAsync();

        // Assert
        await Assert.That(before.Count(p => p.Bool("parked"))).IsEqualTo(3); // all hidden with the teammate
        await Assert.That(temporary.Count(p => p.Bool("parked"))).IsEqualTo(0);
        await Assert.That(back.Count(p => p.Bool("parked"))).IsEqualTo(3);
        await Checks.DifferAsync(await Checks.RenderedAsync(run, "pill.bmp"), await Checks.RenderedAsync(run, "temporary.bmp"), because: "the teammate has the window");
        await File.WriteAllTextAsync(Path.Combine(run.Directory, "cwd", "stop"), "");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
