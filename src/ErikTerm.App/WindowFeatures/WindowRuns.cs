using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Teammates;
using ErikTerm.Core;

namespace ErikTerm.App.WindowFeatures;

/// <summary>
/// `erikterm cli run`: a program in a command pane (<see cref="RunPane"/>) next to the caller's, without taking the
/// focus. The caller's command pane whose program ended is used again; while one still runs, the next starts as a pill
/// (Teammates/RunPills.cs has when). Which pane calls is known by its process, never by what the request says.
/// </summary>
internal sealed class WindowRuns(IFeatureWindow window, IPaneLauncher launcher, IpcTargets targets, RunPills<Pane> pills)
{
    /// <summary>Without a side given: to the right when both halves keep this many columns, else below.</summary>
    public const int MinColumns = 60;

    /// <param name="split">WindowIpc.SplitPane, which makes the pane, hidden when its pill is parked, and marks who opened it.</param>
    public IpcResponse Run(IpcRequest r, Func<IpcRequest, RunPane, IpcResponse> split)
    {
        if (r.Argv is not { Length: > 0 } argv) throw new IpcException("'run' needs a program");
        if (r.Cwd is { } cwd && !Directory.Exists(cwd)) throw new IpcException($"no such directory: {cwd}");
        RunProgram.Find(argv[0], r.SearchPath); // before anything on screen changes
        var (tab, target) = targets.Target(r);
        var caller = tab.Layout.LeafList.Find(p => p.Id == r.FromPaneId); // null: no strip in this tab, so no pill either
        if (!r.NewPane && Reusable(tab, r.FromPaneId) is { } used) return RunIn(used, r, tab, caller);
        r.NoFocus = true;
        var run = RunPane.For(r);
        run.Pill.Parked = caller is not null && Minimized(tab, caller, null, placed: r.Direction is not null);
        r.Direction ??= pills.RoomOf(tab.Layout, target).W / Math.Max(1, window.CellWidth) >= 2 * MinColumns ? "Right" : "Down";
        var response = caller is null || run.Pill.Parked ? split(r, run) : TakeScreen(tab, caller, () => split(r, run));
        response.Program = 1;
        return response;
    }

    private bool Minimized(Tab tab, Pane caller, Pane? reused, bool placed) =>
        pills.StartsMinimized(tab.Layout, caller, targets.IsActive(tab) ? window.Focused : tab.Focused, reused, placed);

    /// <summary>The caller's command pane in this tab whose program ended, if there is one nobody has used since: the one on screen, else the last to end.</summary>
    private static Pane? Reusable(Tab tab, int? caller) =>
        tab.Layout.LeafList.Where(p => p is { Held: true, CloseOnExit: false, Run: { } run } && run.IsFor(caller))
            .OrderBy(p => p.LayoutHidden).ThenByDescending(p => p.ProgramEndedAt).FirstOrDefault();

    private IpcResponse RunIn(Pane pane, IpcRequest r, Tab tab, Pane? caller)
    {
        if (!launcher.RunInPane(pane, RunPane.For(r, pane.Run!.Pill), r.Cwd)) throw new IpcException($"couldn't start {r.Argv![0]}");
        pane.OpenedBy = r.FromPaneId; // the same pane as before: IsFor compared them
        if (pane.LayoutHidden && caller is not null && !Minimized(tab, caller, pane, placed: false))
        {
            if (!targets.IsActive(tab)) tab.Zoomed = null;
            pills.Show(pane, targets.IsActive(tab));
        }
        return new IpcResponse { Ok = true, PaneId = pane.Id, Program = pane.ProgramNumber };
    }

    /// <summary>The new one is shown instead of the caller's other one, if that is there; when it can't start, nothing changes.</summary>
    private IpcResponse TakeScreen(Tab tab, Pane caller, Func<IpcResponse> split)
    {
        var minimized = pills.MinimizeShown(tab.Layout, caller);
        try { return split(); }
        catch
        {
            if (minimized is not null) minimized.Run!.Pill.Parked = false;
            throw;
        }
    }
}
