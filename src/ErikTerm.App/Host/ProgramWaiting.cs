using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.App.Host;

/// <summary>What <see cref="ProgramWaiting"/> needs of the process.</summary>
/// <param name="LivePane">An open pane by id, in any window.</param>
/// <param name="Reading">Runs a request that reads a pane, after remote_control's question when it needs one (WindowFeatures/WindowPaneAccess.cs).</param>
internal sealed record WaitingHost(Func<int, Pane?> LivePane, Func<IpcRequest, Pane, Func<IpcResponse>, IpcResponse> Reading, Func<Settings> Settings);

/// <summary>
/// `erikterm cli wait`, and `get-text` of a command pane that closed. Waiting for a program's end is free, like
/// wait-for-state; waiting for a text reads the pane, so remote_control's rules for reading apply. What is left of a
/// command pane that closed is only for callers that could read the live pane without a question: there is no pane
/// left to ask about.
/// </summary>
internal sealed class ProgramWaiting(WaitingHost host, PaneAccessPolicy policy, EndedPrograms ended, Lock gate)
{
    private readonly ProgramWaitList _waits = new(gate);

    private static long Now => Environment.TickCount64;

    /// <summary>Never blocks: the reply is sent when <see cref="Check"/> settles the wait.</summary>
    public IpcResponse Wait(IpcRequest r)
    {
        if (r.PaneId is not { } id) return IpcResponse.Failure("'wait' needs --pane-id", RunExit.ErikTermFailed);
        long? deadline = r.TimeoutMs is { } ms ? Now + ms : null; // from now, also when a question comes first
        if (host.LivePane(id) is not { } pane) return OfClosedPane(r, id);
        if (r.Text is null) return Start(r, pane, deadline);
        var response = host.Reading(r, pane, () => Start(r, pane, deadline));
        if (!response.Ok) response.ExitCode ??= RunExit.ErikTermFailed;
        return response;
    }

    private IpcResponse Start(IpcRequest r, Pane pane, long? deadline)
    {
        int? program = r.Program ?? (pane.Run is null ? null : pane.ProgramNumber); // a worktree tab goes from its setup to its agent: wait for the last
        var later = _waits.Add(pane.Id, program, r.Text, deadline);
        Check(Now);
        return new IpcResponse { Ok = true, Later = later };
    }

    private IpcResponse OfClosedPane(IpcRequest r, int id)
    {
        if (ended.Find(id, r.Program) is not { } end) return IpcResponse.Failure($"no pane with id {id}", RunExit.ErikTermFailed);
        if (end.Run && !MayRead(r, end)) return ProgramReplies.Closed(id);
        if (r.Text is { } text)
        {
            if (end.Text is null) return ProgramReplies.Closed(id);
            if (end.Text.Find(text) is { } line) return ProgramReplies.Matched(id, line);
        }
        return ProgramReplies.Ended(id, end, r.Text);
    }

    /// <summary>get-text of a command pane that closed; null: not one, so the request goes on to the windows.</summary>
    public IpcResponse? ClosedText(IpcRequest r)
    {
        if (r.PaneId is not { } id || host.LivePane(id) is not null || ended.Find(id) is not { Run: true } end) return null;
        if (end.Text is null || !MayRead(r, end)) return IpcResponse.Failure($"pane {id} closed");
        if (r.Escapes) return IpcResponse.Failure($"pane {id} closed: only its plain text was kept (leave out --escapes)");
        return new IpcResponse { Ok = true, Output = end.Text.Text(r.StartLine, r.EndLine, joined: !r.NoJoin) };
    }

    private bool MayRead(IpcRequest r, EndedProgram end) => policy.Allows(host.Settings(), r, new PaneAccessTarget(end.PaneId, null, end.OpenedBy));

    /// <summary>Hook from the event loop, after the windows have dealt with programs that exited.</summary>
    public void Check(long now)
    {
        if (_waits.Count > 0) _waits.Check(now, ViewOf, ended.Find);
    }

    public int WakeMs(long now) => _waits.WakeMs(now);

    private ProgramView? ViewOf(int id) =>
        host.LivePane(id) is { } pane ? new ProgramView(pane.ProgramNumber, pane.Held, pane.ExitCode, pane.ProgramMs(Now), pane.Term) : null;
}
