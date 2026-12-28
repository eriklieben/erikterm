using TUnit.Core.Enums;
using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// `erikterm cli run` and `wait` as a program in a pane uses them: the shell in the first pane is the caller, so the
/// command panes are its own. What a command printed and its exit status come back in a file.
/// </summary>
public class RunTests
{
    /// <summary>erikterm cli in the panes: $ET.</summary>
    private static Dictionary<string, string> Env => new() { ["ET"] = Platform.ShPath(AppRun.Executable) };

    private const string CloseWindow = "wait-file:done\nclose-window";

    /// <summary>A command typed into a pane; its output and "exit=N" are read from the file it goes to.</summary>
    private sealed class Typed(AppRun run)
    {
        private int _count;

        public async Task<Func<Task<string>>> StartAsync(string command, string? pane = null)
        {
            string file = $"out-{++_count}.txt", path = Path.Combine(run.Directory, "cwd", file);
            string line = $"{{ {command}; echo \"exit=$?\"; }} > {file} 2>&1\r";
            await run.CliAsync(pane is null ? ["send-text", "--no-paste", line] : ["send-text", "--no-paste", "--pane-id", pane, line]);
            return async () =>
            {
                await Wait.UntilAsync(() => ReadShared(path).Contains("exit=", StringComparison.Ordinal), $"{command} never ended", 30_000);
                return ReadShared(path);
            };
        }

        public async Task<string> RunAsync(string command, string? pane = null) => await (await StartAsync(command, pane))();
    }

    private static string ReadShared(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd().ReplaceLineEndings("\n");
        }
        catch (FileNotFoundException) { return ""; }
    }

    [Test]
    public async Task A_failed_run_gives_its_status_stays_and_is_used_again_while_the_caller_keeps_the_focus()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario { Env = Env, Script = "wait-file:failed\nshot:failed.bmp\n" + CloseWindow });
        var caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0];
        var typed = new Typed(run);

        // Act
        string first = await typed.RunAsync("\"$ET\" cli run --wait -- sh -c 'echo first-output; exit 3'");
        var afterFirst = await run.PanesAsync();
        string pane = afterFirst.Single(p => p.Int("pane_id") != caller.Int("pane_id")).Int("pane_id").ToString();
        string text = await run.CliAsync("get-text", "--pane-id", pane);
        run.Release("failed");
        await Checks.RenderedAsync(run, "failed.bmp");
        string again = await typed.RunAsync("\"$ET\" cli wait --pane-id " + pane);
        string second = await typed.RunAsync("\"$ET\" cli run --wait -- sh -c 'echo second-output; exit 4'");
        string secondText = await run.CliAsync("get-text", "--pane-id", pane, "--start-line", "-500");
        string another = await typed.RunAsync("\"$ET\" cli run --new-pane --wait -- sh -c 'exit 5'");
        var panes = await run.PanesAsync();

        // Assert
        await Assert.That(first).StartsWith($"pane {pane} · exit 3 · ");
        await Assert.That(first).EndsWith("exit=3\n");
        await Assert.That(text).Contains("first-output");
        await Assert.That(again).EndsWith("exit=3\n");
        await Assert.That(second).StartsWith($"pane {pane} · exit 4 · ");
        await Assert.That(secondText).Contains("second-output").And.DoesNotContain("first-output");
        await Assert.That(another).EndsWith("exit=5\n");
        await Assert.That(panes.Length).IsEqualTo(3);
        await Assert.That(panes.Single(p => p.Bool("is_active")).Int("pane_id")).IsEqualTo(caller.Int("pane_id"));
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_successful_run_closes_by_itself_and_its_status_and_output_can_still_be_read()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Script = "wait-file:closed\naction:ReopenClosedPane\nsleep:500\nwait-file:reopen-checked\n" + CloseWindow,
        });
        var before = (await run.WaitForPanesAsync(p => p.Length == 1))[0];
        var typed = new Typed(run);

        // Act
        string ran = await typed.RunAsync("\"$ET\" cli run --wait -- sh -c 'echo all-passed'");
        var counting = await run.PanesAsync();
        string pane = counting.Single(p => p.Int("pane_id") != before.Int("pane_id")).Int("pane_id").ToString();
        var after = await run.WaitForPanesAsync(p => p.Length == 1);
        string status = await typed.RunAsync("\"$ET\" cli wait --pane-id " + pane);
        string output = await typed.RunAsync("\"$ET\" cli get-text --pane-id " + pane);
        string found = await typed.RunAsync($"\"$ET\" cli wait --pane-id {pane} --text all-");
        run.Release("closed");
        await Task.Delay(1500);
        var reopened = await run.PanesAsync();

        // Assert
        await Assert.That(ran).EndsWith("exit=0\n");
        await Assert.That(after[0].Int("pane_id")).IsEqualTo(before.Int("pane_id"));
        await Assert.That((after[0].Cols(), after[0].Rows())).IsEqualTo((before.Cols(), before.Rows()));
        await Assert.That(status).StartsWith($"pane {pane} · exit 0 · ").And.EndsWith("exit=0\n");
        await Assert.That(output).Contains("all-passed");
        await Assert.That(found).IsEqualTo("matched: all-passed\nexit=0\n");
        await Assert.That(reopened.Length).IsEqualTo(1); // a command pane isn't a pane to reopen
        run.Release("reopen-checked");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task With_a_time_for_failures_a_failed_run_closes_too_and_can_still_be_read()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario { Env = Env, Config = "run_close_failed_after = 2", Script = CloseWindow });
        var caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0];
        var typed = new Typed(run);

        // Act
        string ran = await typed.RunAsync("\"$ET\" cli run --wait -- sh -c 'echo went-wrong; exit 3'");
        string pane = (await run.PanesAsync()).Single(p => p.Int("pane_id") != caller.Int("pane_id")).Int("pane_id").ToString();
        var after = await run.WaitForPanesAsync(p => p.Length == 1);
        string output = await typed.RunAsync("\"$ET\" cli get-text --pane-id " + pane);

        // Assert
        await Assert.That(ran).EndsWith("exit=3\n");
        await Assert.That(after[0].Int("pane_id")).IsEqualTo(caller.Int("pane_id"));
        await Assert.That(output).Contains("went-wrong");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task The_countdown_waits_for_the_user_and_K_or_keep_makes_a_pane_stay()
    {
        // Arrange: the script moves into the first run's pane, which must outlive its five seconds, and keeps it.
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Script = "wait-file:ran\naction:ActivatePaneDirection(Right)\nsleep:6500\nshot:focused.bmp\nkey:k\nsleep:300\naction:ActivatePaneDirection(Left)\nshot:kept.bmp\n" + CloseWindow,
        });
        var caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0];
        var typed = new Typed(run);

        // Act
        await typed.RunAsync("\"$ET\" cli run --wait --right -- sh -c 'echo one'");
        run.Release("ran");
        await run.WaitForFileAsync("kept.bmp");
        string callerId = caller.Int("pane_id").ToString();
        string withKeep = await typed.RunAsync("\"$ET\" cli run --keep --wait -- sh -c 'echo two'", callerId);
        await Task.Delay(6500);
        var panes = await run.PanesAsync();

        // Assert
        await Assert.That(withKeep).EndsWith("exit=0\n");
        await Assert.That(panes.Length).IsEqualTo(3); // the caller, the one kept with K (not used again) and the one with --keep
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Waiting_for_text_a_timeout_and_a_program_that_goes_on()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario { Env = Env, Script = CloseWindow });
        await run.WaitForPanesAsync(p => p.Length == 1);
        var typed = new Typed(run);

        // Act: the program ends when the file is there.
        string started = await typed.RunAsync("\"$ET\" cli run -- sh -c 'sleep 1; echo ready in 412 ms; while [ ! -e stop ]; do sleep 0.2; done; exit 7'");
        string pane = started.Split('\n')[0];
        string ready = await typed.RunAsync($"\"$ET\" cli wait --pane-id {pane} --text 'ready in' --timeout 30s");
        string timedOut = await typed.RunAsync($"\"$ET\" cli wait --pane-id {pane} --timeout 1s");
        var second = await typed.RunAsync("\"$ET\" cli run --wait --timeout 1s -- sh -c 'while [ ! -e stop ]; do sleep 0.2; done'");
        var never = await typed.StartAsync($"\"$ET\" cli wait --pane-id {pane} --text never-printed");
        File.WriteAllText(Path.Combine(run.Directory, "cwd", "stop"), "");
        string withoutText = await never();
        string end = await typed.RunAsync($"\"$ET\" cli wait --pane-id {pane}");
        string unknown = await typed.RunAsync("\"$ET\" cli wait --pane-id 999");
        string missing = await typed.RunAsync("\"$ET\" cli run --wait -- no-such-program-here");

        // Assert
        await Assert.That(started).EndsWith("\nexit=0\n");
        await Assert.That(ready).IsEqualTo("matched: ready in 412 ms\nexit=0\n");
        await Assert.That(timedOut).Contains("timed out").And.EndsWith("exit=124\n");
        await Assert.That(second).Contains("goes on running").And.EndsWith("exit=124\n");
        await Assert.That(withoutText).Contains("ended (exit 7) without showing").And.EndsWith("exit=1\n");
        await Assert.That(end).EndsWith("exit=7\n");
        await Assert.That(unknown).EndsWith("exit=125\n");
        await Assert.That(missing).EndsWith("exit=125\n");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Another_panes_text_needs_permission_and_what_a_closed_run_left_is_only_its_callers()
    {
        // Arrange: two shells and "ask". The second one's requests about the first one's panes go through the bar, where
        // the script presses Deny (the third button, after Allow and Always). The commands are typed by the script:
        // from outside they would ask as well.
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Config = "remote_control = \"ask\"",
            Script = """
                wait-file:ready
                type:sh ./first.sh > first.txt 2>&1
                key:enter
                wait-file:first
                action:SplitVertical
                sleep:800
                type:sh ./second.sh > second.txt 2>&1
                key:enter
                sleep:2500
                infobar:2
                sleep:1000
                infobar:2
                sleep:2000
                infobar:2
                wait-file:done
                close-window
                """,
        });
        string cwd = Path.Combine(run.Directory, "cwd");
        File.WriteAllText(Path.Combine(cwd, "first.sh"), """
            "$ET" cli run --wait -- sh -c 'echo first-secret'; echo "ran=$?"
            sleep 7
            "$ET" cli get-text --pane-id 2 | grep -c first-secret | sed 's/^/own: /'
            echo typed-secret
            echo first-done
            """.Replace("\r\n", "\n"));
        File.WriteAllText(Path.Combine(cwd, "second.sh"), """
            "$ET" cli get-text --pane-id 2; echo "text=$?"
            "$ET" cli wait --pane-id 2; echo "status=$?"
            "$ET" cli wait --pane-id 1 --text secret; echo "asked=$?"
            echo second-done
            """.Replace("\r\n", "\n"));

        // Act
        run.Release("ready");
        await Wait.UntilAsync(() => ReadShared(Path.Combine(cwd, "first.txt")).Contains("first-done", StringComparison.Ordinal), "the first script never finished", 40_000);
        run.Release("first");
        await Wait.UntilAsync(() => ReadShared(Path.Combine(cwd, "second.txt")).Contains("second-done", StringComparison.Ordinal), "the second script never finished", 40_000);
        string first = ReadShared(Path.Combine(cwd, "first.txt")), second = ReadShared(Path.Combine(cwd, "second.txt"));

        // Assert
        await Assert.That(first).Contains("ran=0").And.Contains("own: 1");
        await Assert.That(second).Contains("pane 2 closed\ntext=1").And.Contains("pane 2 closed\nstatus=125");
        await Assert.That(second).Contains("refused").And.Contains("asked=125").And.DoesNotContain("secret\n");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_command_pane_is_not_saved_with_the_session()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env, Restore = true, Config = "restore_session = true\nrestore_scrollback_lines = 100",
            Script = "wait-file:split\naction:SplitHorizontal\n" + CloseWindow,
        });
        await run.WaitForPanesAsync(p => p.Length == 1);
        await new Typed(run).RunAsync("\"$ET\" cli run --wait -- sh -c 'echo run-$((40+2)); exit 1'");
        await run.WaitForPanesAsync(p => p.Length == 2);

        // Act: a command pane alone is no change to the session, an ordinary split is; it is saved ~2 s later (Session/SessionKeeper.cs).
        run.Release("split");
        await run.WaitForPanesAsync(p => p.Length == 3);
        await run.WaitForFileAsync(AppRun.SessionFileOf(run.Directory));
        string session = File.ReadAllText(AppRun.SessionFileOf(run.Directory));

        // Assert
        await Assert.That(session).Contains("tabs").And.DoesNotContain("run-42");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(session, "\"cwd\"")).IsEqualTo(2);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_failed_run_goes_when_its_callers_pane_closes()
    {
        // Arrange: a second shell makes the run, so a pane is left when it closes.
        await using var run = AppRun.Start(new Scenario { Env = Env, Script = "action:SplitHorizontal\nsleep:500\n" + CloseWindow });
        var shells = await run.WaitForPanesAsync(p => p.Length == 2);
        string caller = shells.Single(p => p.Bool("is_active")).Int("pane_id").ToString();
        int other = shells.Single(p => !p.Bool("is_active")).Int("pane_id");
        await new Typed(run).RunAsync("\"$ET\" cli run --wait -- sh -c 'exit 1'", caller);

        // Act
        await run.CliAsync("kill-pane", "--pane-id", caller);
        var left = await run.WaitForPanesAsync(p => p.Length == 1);

        // Assert
        await Assert.That(left[0].Int("pane_id")).IsEqualTo(other);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Runs_next_to_one_that_still_runs_are_pills_that_open_and_minimize()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Script = """
                wait-file:pills
                shot:pills.bmp
                pillclick:3
                sleep:600
                shot:opened.bmp
                wait-file:opened
                key:m
                sleep:600
                wait-file:move
                action:SplitHorizontal
                sleep:500
                action:ActivatePaneDirection(Left)
                action:MovePaneToNewTab
                sleep:500
                """ + "\n" + CloseWindow,
        });
        var caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id");
        var typed = new Typed(run);

        // Act: a server, and three more at once from the same pane; the last fails.
        const string Loop = "'echo started-$0; while [ ! -e stop ]; do sleep 0.2; done'";
        await typed.RunAsync($"\"$ET\" cli run -- sh -c {Loop} 1; \"$ET\" cli run -- sh -c {Loop} 2; \"$ET\" cli run -- sh -c {Loop} 3");
        string failed = await typed.RunAsync("\"$ET\" cli run --wait -- sh -c 'echo cols=$(stty size); exit 6'");
        var panes = await run.PanesAsync();
        int last = panes.Max(p => p.Int("pane_id"));
        string text = await run.CliAsync("get-text", "--pane-id", last.ToString());
        string waited = await typed.RunAsync($"\"$ET\" cli wait --pane-id {last - 1} --text started-3");
        run.Release("pills");
        var pills = await Checks.RenderedAsync(run, "pills.bmp");
        var opened = await Checks.RenderedAsync(run, "opened.bmp");
        var whileOpen = await run.PanesAsync();
        run.Release("opened");
        var minimized = await run.WaitForPanesAsync(p => p.Count(x => x.Bool("parked")) == 4);
        string next = await typed.RunAsync("\"$ET\" cli run --wait -- sh -c 'exit 0'");
        var afterNext = await run.PanesAsync();
        run.Release("move"); // the caller leaves a second shell behind and takes its pills along
        var moved = await run.WaitForPanesAsync(p => p.Any(x => x.Int("tab_index") == 1));

        // Assert: one on screen and three pills; the caller gets the same answers as from a pane on screen.
        await Assert.That(panes.Select(p => p.Bool("parked"))).IsEquivalentTo([false, false, true, true, true]);
        await Assert.That(failed).Contains($"pane {last} · exit 6 · ").And.EndsWith("exit=6\n");
        await Assert.That(text).Matches(@"cols=\d\d+ \d\d+");
        await Assert.That(waited).Contains("started-3").And.EndsWith("exit=0\n");
        // The failed one opens in place of the first, with the focus; M gives that back to the caller.
        await Checks.DifferAsync(pills, opened, because: "the pill opened as a split");
        await Assert.That(whileOpen.Single(p => p.Bool("is_active")).Int("pane_id")).IsEqualTo(last);
        await Assert.That(whileOpen.Count(p => p.Bool("parked"))).IsEqualTo(3);
        await Assert.That(minimized.Single(p => p.Bool("is_active")).Int("pane_id")).IsEqualTo(caller);
        // Its next run uses that pane, which stays a pill as the user left it.
        await Assert.That(next).StartsWith($"pane {last} · exit 0 · ");
        await Assert.That(afterNext.Single(p => p.Int("pane_id") == last).Bool("parked")).IsTrue();
        int[] pillIds = [.. moved.Where(p => p.Bool("parked")).Select(p => p.Int("pane_id"))];
        await Assert.That(pillIds).Contains(last - 1).And.Contains(last - 2).And.Contains(last - 3);
        await Assert.That(moved.Where(p => p.Int("tab_index") == 1).Select(p => p.Int("pane_id"))).IsEquivalentTo([caller, .. pillIds]);
        File.WriteAllText(Path.Combine(run.Directory, "cwd", "stop"), "");
        await run.WaitForPanesAsync(p => p.Length == 2); // all succeeded, so the pills go
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task A_parked_teammates_run_stays_hidden_with_it()
    {
        // Arrange: a teammate as Claude Code opens one (TmuxTests), which runs something that fails.
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Config = "tmux_agent_panes = \"pills\"",
            Script = "wait-file:open\naction:ToggleAgentPane(1)\nsleep:600\nshot:open.bmp\n" + CloseWindow,
        });
        string mate = run.WriteScript("mate.sh", "\"$ET\" cli run --wait -- sh -c 'exit 7' > mate.txt 2>&1\nexec sleep 600");
        string team = run.WriteScript("team.sh", $$"""
            export CLAUDECODE=1 AI_AGENT=claude-code_2.1.0_test CLAUDE_CODE_ENTRYPOINT=cli
            new=$(tmux split-window -d -t "$TMUX_PANE" -h -l 70% -P -F '#{pane_id}' -- cat)
            tmux respawn-pane -k -t "$new" -- "sh '{{Platform.ShPath(mate)}}' --agent-id alpha@team --agent-name alpha --team-name team"
            """);

        // Act
        await run.TypeAsync($"sh '{Platform.ShPath(team)}'");
        var hidden = await run.WaitForPanesAsync(p => p.Length == 3 && p.Count(x => x.Bool("parked")) == 2);
        await Wait.UntilAsync(() => ReadShared(Path.Combine(run.Directory, "cwd", "mate.txt")).Contains("exit 7", StringComparison.Ordinal), "the run never ended", 30_000);
        run.Release("open");
        await Checks.RenderedAsync(run, "open.bmp");
        var open = await run.PanesAsync();

        // Assert: only the lead on screen; then the teammate too, and its run is a pill still.
        await Assert.That(hidden.Count(p => !p.Bool("parked"))).IsEqualTo(1);
        await Assert.That(open.Count(p => p.Bool("parked"))).IsEqualTo(1);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task A_restart_that_keeps_the_shells_ends_the_wait_with_erikterms_own_status()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario { Env = Env, Script = "wait-file:go\naction:RestartKeepShells" });
        await run.WaitForPanesAsync(p => p.Length == 1);
        var waiting = await new Typed(run).StartAsync("\"$ET\" cli run --wait -- sh -c 'while [ ! -e stop ]; do sleep 0.2; done; exit 9'");
        await run.WaitForPanesAsync(p => p.Length == 2);

        // Act
        await Task.Delay(500);
        run.Release("go");
        string cut = await waiting();
        await Wait.UntilAsync(() => run.Output.Contains("erikterm: restarted as", StringComparison.Ordinal), "erikterm never restarted", 30_000);
        await run.WaitForSocketAsync();
        var after = await run.WaitForPanesAsync(p => p.Length == 2);
        string pane = after.Max(p => p.Int("pane_id")).ToString();
        var end = run.CliRawAsync(["wait", "--pane-id", pane]);
        File.WriteAllText(Path.Combine(run.Directory, "cwd", "stop"), "");

        // Assert
        await Assert.That(cut).Contains("quit or restarted").And.EndsWith("exit=125\n");
        await Assert.That((await end).Code).IsEqualTo(9);
        await Assert.That(run.CrashLogs).IsEmpty();
        await Assert.That(run.ProblemLines).IsEmpty();
    }
}
