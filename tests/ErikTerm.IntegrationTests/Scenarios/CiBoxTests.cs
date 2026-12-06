namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// The corner box's CI part (Ui/CiBox.cs, Ui/AgentCornerBox.cs) on made-up CI states (the debug step cifake:STATE,
/// Integrations/Ci/CiFakes.cs): beside a waiting agent with the edge glow, expanded on both tabs, the send question,
/// alone in a pane without an agent, and as a mark alone in a narrow pane. Nothing is fetched.
/// </summary>
public class CiBoxTests
{
    private static readonly string[] States =
        ["running", "passed", "failed", "nochecks", "merged", "main-running", "main-passed", "main-failed", "noci", "ado", "ado-running", "ado-batched"];

    [Test]
    public async Task The_CI_part_draws_every_state_collapsed_and_expanded_on_both_tabs_with_the_send_question()
    {
        // Arrange: an agent that waits for permission (OSC 7501), its pane glowing at the edges.
        await using var run = AppRun.Start(new Scenario
        {
            Config = "window_close_confirmation = \"NeverPrompt\"\nagent_waiting_glow = \"edge\"",
            Script = $"""
                wait-file:go
                {AppRun.FeedFile("agent.vt")}
                sleep:1200
                shot:agent.bmp
                action:ToggleAgentStatus
                sleep:400
                shot:agent-open.bmp
                action:ToggleAgentStatus
                sleep:300
                cifake:failed
                sleep:500
                shot:failed.bmp
                action:ToggleAgentStatus
                sleep:500
                shot:expanded.bmp
                key:down
                key:j
                key:k
                key:2
                sleep:300
                shot:base-tab.bmp
                key:1
                key:s
                sleep:1000
                shot:send.bmp
                key:enter
                sleep:300
                key:escape
                key:escape
                sleep:300
                cifake:running
                sleep:250
                shot:running.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:running-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:passed
                sleep:250
                shot:passed.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:passed-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:failed
                sleep:250
                shot:failed.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:failed-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:nochecks
                sleep:250
                shot:nochecks.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:nochecks-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:merged
                sleep:250
                shot:merged.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:merged-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:main-running
                sleep:250
                shot:main-running.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:main-running-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:main-passed
                sleep:250
                shot:main-passed.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:main-passed-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:main-failed
                sleep:250
                shot:main-failed.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:main-failed-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:noci
                sleep:250
                shot:noci.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:noci-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:ado
                sleep:250
                shot:ado.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:ado-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:ado-running
                sleep:250
                shot:ado-running.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:ado-running-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                cifake:ado-batched
                sleep:250
                shot:ado-batched.bmp
                action:ToggleAgentStatus
                sleep:250
                shot:ado-batched-open.bmp
                key:right
                sleep:200
                key:escape
                sleep:150
                action:SplitHorizontal
                sleep:600
                cifake:running
                sleep:400
                shot:alone-running.bmp
                cifake:main-failed
                sleep:300
                shot:alone-failed.bmp
                action:ToggleAgentStatus
                sleep:300
                shot:alone-open.bmp
                key:escape
                action:ToggleAgentStatusShown
                sleep:400
                shot:hidden.bmp
                action:ToggleAgentStatusShown
                cifake:off
                sleep:300
                shot:off.bmp
                action:SplitHorizontal
                sleep:400
                action:SplitHorizontal
                sleep:400
                cifake:main-failed
                sleep:300
                shot:dot.bmp
                wait-file:done
                close-window
                """,
        });
        run.Release("go");

        // Act / Assert 1: the CI part joins the agent's box, expands, switches tabs and asks before sending.
        var agent = await Checks.RenderedAsync(run, "agent.bmp");
        var failed = await Checks.RenderedAsync(run, "failed.bmp");
        var expanded = await Checks.RenderedAsync(run, "expanded.bmp");
        var baseTab = await Checks.RenderedAsync(run, "base-tab.bmp");
        var send = await Checks.RenderedAsync(run, "send.bmp");
        var agentOpen = await Checks.RenderedAsync(run, "agent-open.bmp");
        await Checks.DifferAsync(agent, agentOpen, because: "the agent's box expanded, without CI");
        await Checks.DifferAsync(agent, failed, share: 0.0005, because: "the CI part beside the agent's");
        await Checks.DifferAsync(failed, expanded, because: "the expanded box with the PR's checks");
        await Checks.DifferAsync(expanded, baseTab, share: 0.001, because: "the base branch's tab");
        await Checks.DifferAsync(expanded, send, share: 0.001, because: "the send question");

        // Assert 2: each state draws, and its expanded box differs from its collapsed one (its base tab is drawn too).
        foreach (string s in States)
        {
            var collapsed = await Checks.RenderedAsync(run, s + ".bmp");
            var open = await Checks.RenderedAsync(run, s + "-open.bmp");
            await Checks.DifferAsync(collapsed, open, because: s + " expanded");
        }
        await Checks.DifferAsync(Bmp.Load(run.PathOf("running-open.bmp")), Bmp.Load(run.PathOf("main-failed-open.bmp")), share: 0.001,
            because: "an open PR's checks and a failed merge build");

        // Assert 3: alone in a pane without an agent, hidden, and gone after cifake:off.
        var alone = await Checks.RenderedAsync(run, "alone-running.bmp");
        var aloneFailed = await Checks.RenderedAsync(run, "alone-failed.bmp");
        var aloneOpen = await Checks.RenderedAsync(run, "alone-open.bmp");
        await Checks.RenderedAsync(run, "hidden.bmp");
        var off = await Checks.RenderedAsync(run, "off.bmp");
        await Checks.DifferAsync(alone, aloneFailed, share: 0.0003, because: "a running PR and a failed merge build");
        await Checks.DifferAsync(aloneFailed, aloneOpen, because: "the lone CI box expanded");
        await Checks.DifferAsync(aloneFailed, off, share: 0.0003, because: "cifake:off takes the part away");
        var dot = await Checks.RenderedAsync(run, "dot.bmp");
        await Checks.DifferAsync(off, dot, because: "two more splits and a mark alone in the narrow pane");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
