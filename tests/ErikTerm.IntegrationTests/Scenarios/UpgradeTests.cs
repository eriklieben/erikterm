using TUnit.Core.Enums;
using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Restart erikterm (Keep Shells): the process execs its binary again and adopts its own panes (App/Upgrade/). The
/// shell must be the same process afterwards, still attached to the pane, with its output still there.
/// </summary>
[RunOn(OS.Linux | OS.MacOS)]
public class UpgradeTests
{
    [Test]
    public async Task Restart_keeps_a_minimized_command_pane_and_its_program()
    {
        // Arrange: a run the user minimized, and one more next to it
        await using var run = AppRun.Start(new Scenario
        {
            Env = { ["ET"] = Platform.ShPath(AppRun.Executable) },
            Script = """
                wait-file:minimize
                action:ToggleRunPane
                wait-file:go
                action:RestartKeepShells
                """,
        });
        await run.WaitForPanesAsync(p => p.Length == 1);
        await run.TypeAsync("for i in 1 2; do \"$ET\" cli run -- sh -c 'echo up-$$; while [ ! -e stop ]; do sleep 0.2; done; exit 4'; done");
        var running = await run.WaitForPanesAsync(p => p.Length == 3);
        int shown = running.Single(p => p.Int("pane_id") > 1 && !p.Bool("parked")).Int("pane_id");
        string before = await run.WaitForTextAsync("up-", ["--pane-id", shown.ToString()]);
        run.Release("minimize");
        await run.WaitForPanesAsync(p => p.Count(x => x.Bool("parked")) == 2);

        // Act
        run.Release("go");
        await WaitForAsync(() => run.Output.Contains("erikterm: restarted as", StringComparison.Ordinal), run);
        await run.WaitForSocketAsync();
        var after = await run.WaitForPanesAsync(p => p.Length == 3);
        string text = await run.CliAsync("get-text", "--pane-id", shown.ToString());
        File.WriteAllText(Path.Combine(run.Directory, "cwd", "stop"), "");
        var end = await run.CliRawAsync(["wait", "--pane-id", shown.ToString(), "--timeout", "10s"]);

        // Assert: both are pills still, the program is the same one, and its status still arrives
        await Assert.That(after.Count(p => p.Bool("parked"))).IsEqualTo(2);
        await Assert.That(text.Trim()).IsEqualTo(before.Trim());
        await Assert.That(end.Code).IsEqualTo(4);
        await Assert.That(run.Output).Contains("3 panes kept, 0 not");
        await Assert.That(run.ProblemLines).IsEmpty();
    }

    [Test]
    public async Task Restart_keeps_the_shell_its_scrollback_and_the_process()
    {
        // Arrange: a shell that printed its pid and more than a screen of output
        await using var run = AppRun.Start(new Scenario
        {
            Script = """
                wait-file:go
                action:RestartKeepShells
                """,
            // The debug script runs once per launch; the screenshot after a delay is taken by each process, the new one too.
            Env = { ["ERIKTERM_SCREENSHOT"] = "{dir}/restarted.bmp" },
        });
        await run.TypeAsync("echo PID=$$; i=0; while [ $i -lt 60 ]; do i=$((i+1)); echo scroll-$i; done");
        string before = await run.WaitForTextAsync("scroll-60", ["--start-line", "-500"]);
        string shellPid = before.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith("PID=", StringComparison.Ordinal))[4..];
        int erikterm = run.ProcessId;

        // Act
        run.Release("go");
        await WaitForAsync(() => run.Output.Contains("erikterm: restarted as", StringComparison.Ordinal), run);
        File.Delete(run.PathOf("restarted.bmp")); // the first process's, if it got that far
        await run.WaitForSocketAsync();
        await run.TypeAsync("echo AFTER=$$");
        string after = await run.WaitForTextAsync("AFTER=" + shellPid);
        string history = await run.CliAsync("get-text", "--start-line", "-500");

        // Assert
        await Assert.That(after).Contains("AFTER=" + shellPid);
        await Assert.That(run.ProcessId).IsEqualTo(erikterm);
        await Assert.That(run.Output).Contains("1 panes kept, 0 not");
        await Assert.That(history).Contains("PID=" + shellPid);
        await Assert.That(history).Contains("scroll-1\n");
        await Assert.That(history).Contains("scroll-60");
        // Read and deleted by the new process; it sits next to the socket (the run's own directory on Linux, the per-user temp directory on macOS).
        await Assert.That(File.Exists(Path.Combine(Path.GetDirectoryName(run.Socket)!, $"erikterm-{erikterm}.handoff.json"))).IsFalse();
        await Checks.RenderedAsync(run, "restarted.bmp");
        await Assert.That(run.ProblemLines).IsEmpty();
        await Assert.That(run.CrashLogs).IsEmpty();
    }

    [Test]
    [RunOn(OS.Linux)]
    public async Task A_program_still_quitting_at_the_restart_is_collected_afterwards()
    {
        // Arrange: a closed pane's program that needs a few seconds to go
        await using var run = AppRun.Start(new Scenario
        {
            Script = """
                wait-file:go
                action:RestartKeepShells
                """,
        });
        await run.WaitForSocketAsync();
        string pidFile = run.PathOf("quitting.pid");
        string pane = (await run.CliAsync("split-pane", "--", "/bin/sh", "-c",
            $"trap 'trap \"\" HUP; sleep 5; exit 0' HUP; echo $$ > '{pidFile}'; while :; do sleep 0.05; done")).Trim();
        await WaitForAsync(() => File.Exists(pidFile) && File.ReadAllText(pidFile).EndsWith('\n'), run);
        string process = "/proc/" + File.ReadAllText(pidFile).Trim();

        // Act
        await run.CliAsync("kill-pane", "--pane-id", pane);
        run.Release("go");
        await WaitForAsync(() => run.Output.Contains("erikterm: restarted as", StringComparison.Ordinal), run);
        bool quitting = Directory.Exists(process);
        await WaitForAsync(() => !Directory.Exists(process), run); // an exited process stays there until its parent collects it

        // Assert
        await Assert.That(quitting).IsTrue();
        await Assert.That(run.Output).Contains("1 panes kept, 0 not");
        await Assert.That(run.ProblemLines).IsEmpty();
    }

    private static async Task WaitForAsync(Func<bool> condition, AppRun run, int timeoutMs = 30_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"nothing happened within {timeoutMs} ms:\n{run.Output}");
            await Task.Delay(100);
        }
    }
}
