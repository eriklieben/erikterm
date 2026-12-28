using System.Net.Sockets;
using System.Text.Json;
using ErikTerm.App.Ipc;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Cli;

/// <summary>
/// <c>erikterm cli run</c> and <c>wait</c>. Both exit with the program's own status, so what goes wrong on erikterm's
/// side has statuses of its own (<see cref="RunExit"/>). `run --wait` is a run and then a wait for exactly that program.
/// </summary>
internal static class RunCli
{
    public const string RunCommand = "run", WaitCommand = "wait";

    /// <summary>The instance enforces --timeout; this is for one too busy to answer.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    /// <summary>Where the answers go.</summary>
    internal readonly record struct Streams(TextWriter Out, TextWriter Error);

    public static bool Handles(string? command) => command is RunCommand or WaitCommand;

    /// <summary>Ctrl+C only stops the waiting: the program runs in its pane, not here.</summary>
    public static int Run(CliInvocation inv, string socket, Streams to, Func<string, string?> env)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try { return Run(inv, socket, to, env, stop.Token); }
        finally { Console.CancelKeyPress -= onCancel; }
    }

    internal static int Run(CliInvocation inv, string socket, Streams to, Func<string, string?> env, CancellationToken stop)
    {
        var request = inv.Request;
        if (request.Command == WaitCommand) return Wait(inv, socket, request, to, stop);

        request.SearchPath = env("PATH");
        IpcResponse started;
        try { started = IpcClient.Send(socket, request, cancel: CancellationToken.None); } // a Ctrl+C now counts for the wait, once the pane is known
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException) { return Fail(to, $"{socket}: {ex.Message}"); }
        if (!started.Ok || started.PaneId is not { } pane) return Fail(to, started.Error ?? "failed", started.ExitCode);
        if (inv.Wait) return Wait(inv, socket, new IpcRequest { Command = WaitCommand, PaneId = pane, Program = started.Program, TimeoutMs = request.TimeoutMs }, to, stop);
        to.Out.WriteLine(pane);
        to.Out.Flush();
        return CliExit.Ok;
    }

    private static int Wait(CliInvocation inv, string socket, IpcRequest wait, Streams to, CancellationToken stop)
    {
        var limit = wait.TimeoutMs is { } ms ? TimeSpan.FromMilliseconds(ms) + Grace : Timeout.InfiniteTimeSpan;
        IpcResponse end;
        try { end = IpcClient.Send(socket, wait, limit, stop); }
        catch (OperationCanceledException) { return Fail(to, $"stopped waiting; the program in pane {wait.PaneId} goes on running", RunExit.Interrupted); }
        catch (TimeoutException) { return Fail(to, "timed out waiting for erikterm", RunExit.TimedOut); }
        catch (Exception ex) when (ex is SocketException or IOException) { return Fail(to, $"erikterm quit or restarted while waiting for pane {wait.PaneId}"); }
        if (!end.Ok) return Fail(to, end.Error ?? "failed", end.ExitCode);

        to.Out.WriteLine(inv.Format == "json" ? Json(wait, end) : Text(wait, end));
        to.Out.Flush();
        return end.ExitStatus ?? CliExit.Ok;
    }

    private static int Fail(Streams to, string message, int? status = null)
    {
        to.Error.WriteLine($"erikterm cli: {message}");
        return status ?? RunExit.ErikTermFailed;
    }

    /// <summary>"pane 7 · exit 1 · 48s", or "matched: ready in 412 ms".</summary>
    internal static string Text(IpcRequest wait, IpcResponse end) =>
        end.Matched is { } line ? $"matched: {line}" : $"pane {wait.PaneId} · exit {end.ExitStatus} · {CommandNotice.Duration(end.DurationMs ?? 0)}";

    private static string Json(IpcRequest wait, IpcResponse end) =>
        JsonSerializer.Serialize(new RunResult { PaneId = wait.PaneId ?? 0, ExitStatus = end.ExitStatus, DurationMs = end.DurationMs, Matched = end.Matched },
            IpcJson.Pretty.RunResult);
}
