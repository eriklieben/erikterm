using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// remote_control = "ask" (WindowFeatures/WindowPaneAccess.cs): `erikterm cli` from outside erikterm typing into a pane
/// waits while the window's bar asks; Allow lets the text through, Deny refuses it and the CLI fails. Reading the pane
/// from outside asks as well.
/// </summary>
public class RemoteControlTests
{
    /// <summary>Well past the script's presses after the first one (1 s + 2 s), with room for wait-file's polling.</summary>
    private const int PhaseMs = 7000;

    [Test]
    public async Task Typing_into_a_pane_from_outside_waits_for_the_user_and_deny_refuses_it()
    {
        // Arrange: the script presses the bar's buttons a few times, since the CLI's request arrives when it arrives;
        // a press with no question up does nothing. From outside erikterm there's no "Always": Allow, Deny.
        await using var run = AppRun.Start(new Scenario
        {
            Config = "remote_control = \"ask\"",
            Script = """
                wait-file:asked
                sleep:1000
                infobar:0
                sleep:1000
                infobar:0
                sleep:2000
                infobar:0
                wait-file:deny
                sleep:1000
                infobar:1
                sleep:1000
                infobar:1
                sleep:2000
                infobar:1
                wait-file:check
                sleep:1000
                infobar:0
                sleep:1000
                infobar:0
                sleep:2000
                infobar:0
                wait-file:done
                close-window
                """,
        });
        await run.WaitForPanesAsync(p => p.Length == 1);

        // Act: Allow, then Deny.
        var allowed = run.CliAsync("send-text", "--no-paste", "echo allowed-$((6*7))\r");
        run.Release("asked");
        await allowed; // (reading it back now would ask as well: the one read at the end checks both)
        await Task.Delay(PhaseMs); // the script's last presses of this phase are over before the next question
        var denied = run.CliAsync("send-text", "--no-paste", "echo denied-$((6*7))\r");
        run.Release("deny");
        string? refusal = null;
        try { await denied; }
        catch (InvalidOperationException ex) { refusal = ex.Message; }
        await Task.Delay(PhaseMs);
        var reading = run.CliAsync("get-text"); // reading from outside asks too: the script allows it
        run.Release("check");
        string text = await reading;
        run.Release("done");

        // Assert
        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).Contains("refused");
        await Assert.That(text).Contains("allowed-42");
        await Assert.That(text).DoesNotContain("denied-42");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_program_drives_the_panes_it_opened_without_being_asked()
    {
        // Arrange: tmux in a pane splits it, types into the split and reads it back, all through the control socket,
        // which knows the caller by its process (the pane's session), not by what it says. Nothing here calls
        // `erikterm cli` from outside (that would ask): the script types the command, the result comes back in a file.
        await using var run = AppRun.Start(new Scenario
        {
            Config = "remote_control = \"ask\"",
            Script = """
                wait-file:ready
                type:sh ./drive.sh > out.txt 2>&1
                key:enter
                wait-file:done
                close-window
                """,
        });
        File.WriteAllText(Path.Combine(run.Directory, "cwd", "drive.sh"), """
            new=$(tmux split-window -h -P -F '#{pane_id}' -- sh)
            tmux send-keys -t "$new" 'echo from-the-split' Enter
            sleep 1
            tmux capture-pane -p -t "$new" | grep -c from-the-split | sed 's/^/captured: /'
            echo drive-done
            """.Replace("\r\n", "\n"));
        string output = Path.Combine(run.Directory, "cwd", "out.txt");

        // Act
        run.Release("ready");
        await Wait.UntilAsync(() => ReadShared(output).Contains("drive-done", StringComparison.Ordinal), "the script never finished", 30_000);
        string text = ReadShared(output);

        // Assert: typed and read without a question (one echo line, one output line).
        await Assert.That(text).Contains("captured: 2");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    /// <summary>
    /// The file's text while the shell may still have it open for writing ("" while it doesn't exist): on Windows a plain
    /// File.ReadAllText refuses a file another process writes to, so open it sharing reads and writes.
    /// </summary>
    private static string ReadShared(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException)
        {
            return "";
        }
    }
}
