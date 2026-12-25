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

    [Test]
    public async Task The_review_erikterm_opens_sends_its_comments_unasked_and_one_started_in_a_pane_is_asked_about()
    {
        // On Windows the review erikterm opens runs under the pane's cmd.exe (a GUI-subsystem program needs cmd's
        // console), so there this also covers that the program cmd started is taken for the review. The two pictures
        // are for reading a failed run: what the review offered to send to, and the question on the bar.
        // Arrange: a stand-in agent in the worktree that keeps what is typed into it. The script opens the review with
        // Compare with main, comments on a line and sends; then it starts `erikterm review` by hand in the shell's pane
        // and does the same, which puts the question in the window's bar. It presses Allow only when told to.
        string dir = AppRun.NewDirectory();
        var (_, worktree) = GitRepo.WithReviewWorktree(Path.Combine(dir, "reviewrepo"));
        string got = Path.Combine(dir, "agent-got.txt");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = worktree,
            Config = "remote_control = \"ask\"",
            Env = { ["AGENT_GOT"] = Platform.ShPath(got), ["FAKE_ERIKTERM"] = Platform.ShPath(AppRun.Executable) },
            Fakes = { ["claude"] = "#!/bin/sh\nprintf '\\033]7501;state=idle:app=claude-code\\033\\\\'\nexec cat >> \"$AGENT_GOT\"\n" },
            Script = """
                wait-file:agent
                action:CompareWithMain
                wait-file:opened
                sleep:2500
                type:a
                sleep:600
                type:first-note
                key:enter
                sleep:600
                type:s
                sleep:2500
                shot:own-review-sends.bmp
                key:enter
                wait-file:first
                type:q
                sleep:1000
                action:ActivatePaneDirection(Left)
                sleep:400
                type:"$FAKE_ERIKTERM" review
                key:enter
                sleep:4000
                type:a
                sleep:600
                type:second-note
                key:enter
                sleep:600
                type:s
                sleep:2500
                key:enter
                sleep:1500
                shot:hand-started-review-asked.bmp
                wait-file:allow
                infobar:0
                sleep:1000
                infobar:0
                sleep:2000
                infobar:0
                wait-file:done
                close-window
                """,
        });
        string agent = (await run.CliAsync("split-pane", "--right", "--cwd", worktree, "--", "claude")).Trim();
        await run.CliAsync("wait-for-state", "--pane-id", agent, "--state", "idle", "--timeout", "20s");
        run.Release("agent");
        await run.WaitForPanesAsync(p => p.Tabs() == 2, timeoutMs: 60_000);
        run.Release("opened");

        // Act 1: the review erikterm opened sends. Nobody presses a button here, so a question would never be answered.
        await Wait.UntilAsync(() => ReadShared(got).Contains("first-note", StringComparison.Ordinal), "the review's comment never reached the agent", 60_000);
        run.Release("first");

        // Act 2: the review started by hand sends: the comment waits for the answer, and arrives once it is Allow.
        await Task.Delay(25_000); // the script's steps up to its send, with room: the question is up, nobody has answered
        string waiting = ReadShared(got);
        run.Release("allow");
        await Wait.UntilAsync(() => ReadShared(got).Contains("second-note", StringComparison.Ordinal), "the allowed comment never reached the agent", 60_000);

        // Assert
        await Assert.That(waiting).Contains("first-note");
        await Assert.That(waiting).DoesNotContain("second-note");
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
