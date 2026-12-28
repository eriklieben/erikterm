using System.Runtime.CompilerServices;
using System.Text;
using ErikTerm.App.Cli;
using ErikTerm.App.Host;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>Searching a terminal while output arrives (Ipc/ProgramWaits.cs).</summary>
public class TextScanTests
{
    private static Terminal Term(string text = "", int columns = 20, int rows = 4, int scrollback = 1000)
    {
        var t = new Terminal(columns, rows, scrollback);
        Feed(t, text);
        return t;
    }

    private static void Feed(Terminal t, string text) => t.Feed(Encoding.UTF8.GetBytes(text));

    [Test]
    public async Task Text_already_in_the_scrollback_is_found()
    {
        // Arrange
        var t = Term("ready in 412 ms\r\n" + string.Concat(Enumerable.Repeat("more\r\n", 20)));

        // Act
        string? line = new TextScan("ready in").Next(t);

        // Assert
        await Assert.That(line).IsEqualTo("ready in 412 ms");
    }

    [Test]
    public async Task Text_that_arrives_in_pieces_is_found_even_when_it_scrolled_off_at_once()
    {
        // Arrange
        var t = Term("waiting\r\nrea");
        var scan = new TextScan("ready");
        string? before = scan.Next(t);

        // Act
        Feed(t, "dy\r\n" + string.Concat(Enumerable.Repeat("more\r\n", 50)));
        string? after = scan.Next(t);

        // Assert
        await Assert.That(before).IsNull();
        await Assert.That(after).IsEqualTo("ready");
    }

    [Test]
    public async Task Wrapped_rows_are_one_line_also_when_the_first_is_above_the_screen()
    {
        // Arrange: the text starts in a row that scrolls off before its rest arrives.
        var t = Term("0123456789abcdef serv");
        var scan = new TextScan("server is ready");
        scan.Next(t);

        // Act
        Feed(t, "er is ready\r\n");
        string? line = scan.Next(t);

        // Assert
        await Assert.That(line).IsEqualTo("0123456789abcdef server is ready");
    }

    [Test]
    public async Task The_match_is_literal_and_may_end_in_a_blank()
    {
        // Arrange
        var t = Term("Password: ");

        // Act
        string? prompt = new TextScan("Password: ").Next(t), pattern = new TextScan("Pass.*").Next(t), other = new TextScan("password").Next(t);

        // Assert
        await Assert.That(prompt).IsEqualTo("Password:");
        await Assert.That(pattern).IsNull();
        await Assert.That(other).IsNull();
    }

    [Test]
    public async Task A_resize_does_not_lose_the_place()
    {
        // Arrange
        var t = Term(string.Concat(Enumerable.Repeat("a line of output\r\n", 30)));
        var scan = new TextScan("ready");
        scan.Next(t);

        // Act
        t.Resize(9, 4);
        Feed(t, "now ready\r\n");
        string? line = scan.Next(t);

        // Assert
        await Assert.That(line).IsEqualTo("now ready");
    }
}

/// <summary>`erikterm cli wait` on the instance's side: when it answers and with what (Ipc/ProgramWaits.cs).</summary>
public class ProgramWaitListTests
{
    private const int Pane = 7;

    private readonly EndedPrograms _ended = new();
    private readonly ProgramWaitList _waits = new(new Lock());
    private readonly Terminal _term = new(40, 5, 100);
    private readonly StrongBox<ProgramView?> _live = new(); // null: closed

    private void Check(long now = 0) => _waits.Check(now, _ => _live.Value, _ended.Find);

    private ProgramView View(int program = 1, int? exit = null) => new(program, exit is not null, exit, 4200, _term);

    [Test]
    public async Task It_answers_with_the_status_when_the_program_ends()
    {
        // Arrange
        _live.Value = View();
        var reply = _waits.Add(Pane, null, null, null).Task;
        Check();
        bool early = reply.IsCompleted;

        // Act
        _live.Value = View(exit: 3);
        Check();
        var response = await reply;

        // Assert
        await Assert.That(early).IsFalse();
        await Assert.That((response.Ok, response.ExitStatus, response.DurationMs)).IsEqualTo((true, 3, 4200L));
        await Assert.That(_waits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task The_pane_may_close_while_it_waits()
    {
        // Arrange
        _live.Value = View();
        var reply = _waits.Add(Pane, null, null, null).Task;
        Check();

        // Act
        _ended.Add(new EndedProgram(Pane, 1, 130, 10));
        _live.Value = null;
        Check();

        // Assert
        await Assert.That((await reply).ExitStatus).IsEqualTo(130);
    }

    [Test]
    public async Task A_pane_closed_with_its_program_running_has_no_status()
    {
        // Arrange
        _live.Value = View();
        var reply = _waits.Add(Pane, null, null, null).Task;
        Check();

        // Act
        _live.Value = null;
        Check();
        var response = await reply;

        // Assert
        await Assert.That((response.Ok, response.ExitCode)).IsEqualTo((false, RunExit.ErikTermFailed));
    }

    [Test]
    public async Task Waiting_for_one_program_is_not_answered_with_the_next_ones_status()
    {
        // Arrange: another run took the pane before this one's wait arrived.
        _ended.Add(new EndedProgram(Pane, 1, 1, 10));
        _live.Value = View(program: 2);

        // Act
        var reply = _waits.Add(Pane, 1, null, null).Task;
        Check();

        // Assert
        await Assert.That((await reply).ExitStatus).IsEqualTo(1);
    }

    [Test]
    public async Task Text_answers_when_it_appears_and_fails_when_the_program_ends_without_it()
    {
        // Arrange
        _live.Value = View();
        var found = _waits.Add(Pane, null, "ready", null).Task;
        var never = _waits.Add(Pane, null, "steady", null).Task;
        Check();

        // Act
        _term.Feed("now ready"u8);
        Check();
        bool stillWaiting = !never.IsCompleted;
        _live.Value = View(exit: 0);
        Check();

        // Assert
        await Assert.That((await found).Matched).IsEqualTo("now ready");
        await Assert.That(stillWaiting).IsTrue();
        await Assert.That(((await never).Ok, (await never).ExitCode)).IsEqualTo((false, CliExit.Failed));
        await Assert.That((await never).Error!).Contains("exit 0");
    }

    [Test]
    public async Task Text_in_the_last_output_counts_even_when_the_program_ended_with_it()
    {
        // Arrange
        _live.Value = View();
        var reply = _waits.Add(Pane, null, "done", null).Task;
        Check();

        // Act
        _term.Feed("all done"u8);
        _live.Value = null; // ended and closed since the last look
        Check();

        // Assert
        await Assert.That((await reply).Matched).IsEqualTo("all done");
    }

    [Test]
    public async Task The_timeout_has_its_own_status_and_is_all_that_wakes_the_loop()
    {
        // Arrange
        _live.Value = View();
        int idle = _waits.WakeMs(0);
        _waits.Add(Pane, null, null, null);
        int withoutTimeout = _waits.WakeMs(0);
        var reply = _waits.Add(Pane, null, null, 1000).Task;
        int wake = _waits.WakeMs(400);

        // Act
        Check(1000);
        var response = await reply;

        // Assert
        await Assert.That((idle, withoutTimeout, wake)).IsEqualTo((int.MaxValue, int.MaxValue, 600));
        await Assert.That((response.Ok, response.ExitCode)).IsEqualTo((false, RunExit.TimedOut));
        await Assert.That(_waits.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_client_that_hung_up_is_forgotten()
    {
        // Arrange
        _live.Value = View();
        var wait = _waits.Add(Pane, null, null, null);

        // Act
        wait.TrySetCanceled();
        Check();

        // Assert
        await Assert.That(_waits.Count).IsEqualTo(0);
    }
}

/// <summary>Who may wait for what, and read what is left of a closed command pane (Host/ProgramWaiting.cs).</summary>
public class ProgramWaitingTests
{
    private const int Caller = 1, Closed = 7;

    private readonly EndedPrograms _ended = new();
    private readonly List<Pane> _questions = [];
    private readonly StrongBox<Pane?> _live = new();

    private ProgramWaiting Waiting(string mode = "ask") => new(
        new WaitingHost(id => _live.Value is { } p && p.Id == id ? p : null, Read, () => new Settings { RemoteControl = mode }),
        new PaneAccessPolicy(), _ended, new Lock());

    private IpcResponse Read(IpcRequest r, Pane pane, Func<IpcResponse> run)
    {
        _questions.Add(pane);
        return IpcResponse.Failure("refused");
    }

    private void EndedRun()
    {
        var term = new Terminal(40, 3, 100);
        term.Feed("all tests passed"u8);
        _ended.Add(new EndedProgram(Closed, 1, 0, 4200, Run: true, OpenedBy: Caller) { Text = ClosedText.Of(term) });
    }

    private static IpcRequest From(int? caller, string? text = null) => new() { PaneId = Closed, FromPaneId = caller, Text = text };

    [Test]
    public async Task The_caller_still_gets_a_closed_panes_status_and_text()
    {
        // Arrange
        EndedRun();
        var waiting = Waiting();

        // Act
        var status = waiting.Wait(From(Caller));
        var matched = waiting.Wait(From(Caller, "tests"));
        var output = waiting.ClosedText(From(Caller));

        // Assert
        await Assert.That(status.ExitStatus).IsEqualTo(0);
        await Assert.That(matched.Matched).IsEqualTo("all tests passed");
        await Assert.That(output!.Output!).StartsWith("all tests passed\n");
    }

    [Test]
    [Arguments(2)]
    [Arguments(null)]
    public async Task Anyone_else_only_hears_that_it_closed(int? other)
    {
        // Arrange
        EndedRun();
        var waiting = Waiting();

        // Act
        var status = waiting.Wait(From(other));
        var text = waiting.Wait(From(other, "tests"));
        var output = waiting.ClosedText(From(other));

        // Assert
        foreach (var refused in new[] { status, text, output! })
            await Assert.That((refused.Ok, refused.Error, refused.Output, refused.ExitStatus)).IsEqualTo((false, "pane 7 closed", null, null));
    }

    [Test]
    public async Task Full_remote_control_reads_a_closed_pane_like_a_live_one()
    {
        // Arrange
        EndedRun();

        // Act
        var output = Waiting("full").ClosedText(From(null));

        // Assert
        await Assert.That(output!.Ok).IsTrue();
    }

    [Test]
    public async Task An_unknown_pane_is_an_error_of_erikterm_and_get_text_is_left_to_the_windows()
    {
        // Act
        var status = Waiting().Wait(From(Caller));
        var output = Waiting().ClosedText(From(Caller));

        // Assert
        await Assert.That((status.Ok, status.ExitCode)).IsEqualTo((false, RunExit.ErikTermFailed));
        await Assert.That(output).IsNull();
    }

    [Test]
    [RunOn(TUnit.Core.Enums.OS.Linux | TUnit.Core.Enums.OS.MacOS)]
    public async Task Only_a_wait_for_text_goes_through_the_question()
    {
        // Arrange
        using var pane = TestPanes.Spawn(text: "secret");
        _live.Value = pane;
        var waiting = Waiting();

        // Act
        var status = waiting.Wait(new IpcRequest { PaneId = pane.Id, FromPaneId = Caller });
        int askedForStatus = _questions.Count;
        var text = waiting.Wait(new IpcRequest { PaneId = pane.Id, FromPaneId = Caller, Text = "secret" });

        // Assert
        await Assert.That(status.Later).IsNotNull();
        await Assert.That(askedForStatus).IsEqualTo(0);
        await Assert.That(_questions).IsEquivalentTo([pane]);
        await Assert.That((text.Ok, text.ExitCode)).IsEqualTo((false, RunExit.ErikTermFailed));
    }
}

/// <summary>`erikterm cli run` and `wait`: parsing, what they print and the exit status, against a stand-in instance.</summary>
public class RunCliTests
{
    private static IpcRequest Req(params string[] args) => CliParser.Parse(args).Request;

    [Test]
    public async Task Run_carries_the_program_as_given_and_leaves_the_side_open()
    {
        // Act
        var inv = CliParser.Parse(["run", "--wait", "--timeout", "2m", "--new-pane", "--keep", "--", "sh", "-c", "a && b", "--wait"]);
        var r = inv.Request;

        // Assert
        await Assert.That(r.Argv!).IsEquivalentTo(["sh", "-c", "a && b", "--wait"], CollectionOrdering.Matching);
        await Assert.That((inv.Wait, r.NewPane, r.Keep, r.TimeoutMs)).IsEqualTo((true, true, true, 120_000L));
        await Assert.That(r.Direction).IsNull();
        await Assert.That(r.Cwd).IsEqualTo(Directory.GetCurrentDirectory());
    }

    [Test]
    public async Task Run_takes_split_panes_side_and_size()
    {
        // Act
        var r = Req("run", "--left", "--percent", "30", "--cwd", "/tmp", "--", "top");

        // Assert
        await Assert.That((r.Direction, r.Percent, r.Cwd)).IsEqualTo(("Left", 30, Path.GetFullPath("/tmp")));
    }

    [Test]
    [Arguments("needs -- and the program", "run")]
    [Arguments("needs -- and the program", "run", "--")]
    [Arguments("need --wait", "run", "--timeout", "5s", "--", "top")]
    [Arguments("need --wait", "run", "--format", "json", "--", "top")]
    [Arguments("needs --pane-id", "wait")]
    [Arguments("--text", "wait", "--pane-id", "3", "--text", " ")]
    [Arguments("--text", "wait", "--pane-id", "3", "--text", "a\nb")]
    [Arguments("--timeout", "wait", "--pane-id", "3", "--timeout", "soon")]
    public async Task Wrong_arguments_exit_with_erikterms_own_status(string problem, params string[] args)
    {
        // Arrange
        var stderr = new StringWriter();

        // Act
        int exit = CliMain.Run(args, TextReader.Null, new StringWriter(), stderr, _ => null);

        // Assert
        await Assert.That(exit).IsEqualTo(RunExit.ErikTermFailed);
        await Assert.That(stderr.ToString().Replace("'", "")).Contains(problem);
    }

    [Test]
    public async Task Without_an_erikterm_the_status_is_erikterms_own()
    {
        // Act
        int exit = CliMain.Run(["wait", "--pane-id", "3"], TextReader.Null, new StringWriter(), new StringWriter(), k => k == "ERIKTERM_SOCKET" ? "/no/such.sock" : null);

        // Assert
        await Assert.That(exit).IsEqualTo(RunExit.ErikTermFailed);
    }

    private readonly List<IpcRequest> _asked = [];

    private async Task<(int Exit, string Out, string Error)> Cli(Func<IpcRequest, IpcResponse> answer, string[] args, CancellationToken stop = default)
    {
        string dir = Directory.CreateTempSubdirectory("run").FullName, socket = Path.Combine(dir, "s.sock");
        using var server = new IpcServer(socket, r =>
        {
            lock (_asked) _asked.Add(r);
            return Task.FromResult(answer(r));
        });
        server.Start();
        var (o, e) = (new StringWriter(), new StringWriter());
        var inv = CliParser.Parse(args);
        int exit = await Task.Run(() => RunCli.Run(inv, socket, new RunCli.Streams(o, e), k => k == "PATH" ? "/callers/bin" : null, stop), CancellationToken.None);
        Directory.Delete(dir, recursive: true);
        return (exit, o.ToString().ReplaceLineEndings("\n"), e.ToString());
    }

    private static readonly IpcResponse Started = new() { Ok = true, PaneId = 7, Program = 3 };

    [Test]
    public async Task Run_alone_prints_the_pane()
    {
        // Act
        var (exit, output, _) = await Cli(_ => Started, ["run", "--", "pnpm", "dev"]);

        // Assert
        await Assert.That((exit, output)).IsEqualTo((0, "7\n"));
        await Assert.That(_asked.Single().SearchPath).IsEqualTo("/callers/bin");
    }

    [Test]
    public async Task Run_wait_waits_for_that_very_program_and_exits_with_its_status()
    {
        // Act
        var (exit, output, _) = await Cli(r => r.Command == "run" ? Started : new IpcResponse { Ok = true, ExitStatus = 1, DurationMs = 48_000 },
            ["run", "--wait", "--", "dotnet", "test"]);

        // Assert
        await Assert.That((exit, output)).IsEqualTo((1, "pane 7 · exit 1 · 48s\n"));
        await Assert.That((_asked[1].Command, _asked[1].PaneId, _asked[1].Program)).IsEqualTo(("wait", 7, 3));
    }

    [Test]
    public async Task Json_has_the_status_and_the_duration()
    {
        // Act
        var (exit, output, _) = await Cli(_ => new IpcResponse { Ok = true, ExitStatus = 2, DurationMs = 10 }, ["wait", "--pane-id", "7", "--format", "json"]);
        var json = System.Text.Json.JsonDocument.Parse(output).RootElement;

        // Assert
        await Assert.That(exit).IsEqualTo(2);
        await Assert.That((json.GetProperty("pane_id").GetInt32(), json.GetProperty("exit_status").GetInt32(), json.GetProperty("duration_ms").GetInt32())).IsEqualTo((7, 2, 10));
    }

    [Test]
    public async Task Wait_text_prints_the_line_and_exits_0()
    {
        // Act
        var (exit, output, _) = await Cli(_ => new IpcResponse { Ok = true, Matched = "ready in 412 ms" }, ["wait", "--pane-id", "7", "--text", "ready in"]);

        // Assert
        await Assert.That((exit, output)).IsEqualTo((0, "matched: ready in 412 ms\n"));
    }

    [Test]
    [Arguments(null, RunExit.ErikTermFailed)]
    [Arguments(RunExit.TimedOut, RunExit.TimedOut)]
    [Arguments(CliExit.Failed, CliExit.Failed)]
    public async Task A_failure_is_said_on_stderr_and_has_the_instances_status(int? given, int expected)
    {
        // Act
        var (exit, output, error) = await Cli(_ => IpcResponse.Failure("no luck", given), ["wait", "--pane-id", "7"]);

        // Assert
        await Assert.That((exit, output)).IsEqualTo((expected, ""));
        await Assert.That(error).Contains("no luck");
    }

    [Test]
    public async Task Ctrl_C_stops_the_waiting_only()
    {
        // Arrange
        using var stop = new CancellationTokenSource();
        var later = new TaskCompletionSource<IpcResponse>();

        // Act
        var (exit, output, error) = await Cli(r =>
        {
            if (r.Command == "run") return Started;
            stop.CancelAfter(50);
            return new IpcResponse { Ok = true, Later = later };
        }, ["run", "--wait", "--", "make"], stop.Token);

        // Assert
        await Assert.That((exit, output)).IsEqualTo((RunExit.Interrupted, ""));
        await Assert.That(error).Contains("goes on running");
    }
}
