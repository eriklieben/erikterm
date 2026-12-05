using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;
using ErikTerm.Ui.Compare;

namespace ErikTerm.App.Agents;

/// <summary>
/// "What did this agent change?". When an agent pane's turn starts (idle or done to working), the pane's git working
/// tree is recorded in the background (<see cref="AgentTurnGit"/>; the last few per pane, under
/// <c>refs/erikterm/turns/</c>, deleted when the pane closes). Then, for the focused agent pane or from its pill:
/// "Show What This Agent Changed" opens <c>erikterm review --turn</c> in a tab (the files list and side by side, the
/// working tree against the turn's start), "… Since the Turn Before" compares with the snapshot before that, and
/// "Undo This Turn…" asks on the info bar and then puts exactly those files back (added ones are deleted), only once
/// the agent has stopped working. Nothing here touches the index, a branch or a commit.
/// </summary>
internal sealed class WindowAgentTurns(IFeatureWindow window, BackgroundJobs jobs, PaneTracks tracks, WindowLaunches launches, InfoBar infoBar,
    Action<List<ContextMenu.Item>, float, float> openMenu)
{
    private const string UndoKey = "agent-turn-undo";
    private const string TabTitlePrefix = "changes: ";

    private sealed record Probe(string? Root);
    private sealed record Changes(TurnSnapshot Snapshot, List<ReviewFile>? Files);

    private static long Now => Environment.TickCount64;

    private static string RefDir(Pane pane) => AgentTurnGit.PaneRefDir(Environment.ProcessId, pane.Id);

    // ---- Recording ----------------------------------------------------------------------------

    /// <summary>Hook from WindowAgents: the pane's agent started a turn. The snapshot is taken off the UI thread.</summary>
    public void TurnStarted(Pane pane)
    {
        var turns = pane.Agent.Turns;
        if (turns.Taking || turns.Released) return; // the snapshot under way is this turn's start
        if (tracks.Cwd(pane) is not { } cwd) return;
        turns.Taking = true;
        int number = ++turns.Counter;
        string refDir = RefDir(pane);
        var previous = turns.Last;
        jobs.Run(() => turns.TakeSnapshot(cwd, refDir, number, previous), snapshot =>
        {
            turns.Taking = false;
            if (snapshot is null || turns.Released) return;
            var keep = turns.Add(snapshot);
            if (keep.Count < AgentTurnGit.Keep && turns.Snapshots.Count < AgentTurnGit.Keep) return; // nothing to prune yet
            jobs.Run(() =>
            {
                lock (turns.Gate) AgentTurnGit.Prune(snapshot.Root, refDir, keep);
                return (object?)null;
            }, _ => { });
        });
    }

    // ---- Palette and pill ---------------------------------------------------------------------

    /// <summary>Palette hook: the focused agent pane's entries (none for a pane that never ran an agent).</summary>
    public void AddCommands(List<Command> list)
    {
        if (!ToolRunner.Has("git")) return;
        var pane = window.Focused;
        var turns = pane.Agent.Turns;
        if (!pane.Agent.Active && turns.Last is null) return;
        string? detail = Detail(pane);
        list.Add(new Command
        {
            Id = "agent-turn-changes", Category = "Agents", Title = "Show What This Agent Changed", Icon = Icons.Eye,
            Detail = detail ?? "since its last turn started", Run = () => ShowChanges(pane, previous: false),
        });
        if (turns.BeforeLast is not null)
            list.Add(new Command
            {
                Id = "agent-turn-changes-two", Category = "Agents", Title = "Show What This Agent Changed Since the Turn Before", Icon = Icons.Eye,
                Detail = "its last two turns", Run = () => ShowChanges(pane, previous: true),
            });
        if (turns.Last is not null)
            list.Add(new Command
            {
                Id = "agent-turn-undo", Category = "Agents", Title = "Undo This Turn…", Icon = Icons.History,
                Detail = "put back the files its last turn changed", Run = () => RequestUndo(pane),
            });
    }

    /// <summary>"not a git repository" or "no turn recorded yet" when there's nothing to show, as far as known now.</summary>
    private string? Detail(Pane pane)
    {
        if (pane.Agent.Turns.Last is not null) return null;
        var track = tracks.Of(pane);
        if (track?.Repo is { Root: null, State.Ever: true }) return "not a git repository";
        return "no turn recorded yet";
    }

    /// <summary>Hook from OnMouseDown (left button): a click on an agent pill with a recorded turn opens its menu.</summary>
    public bool MouseDown(float x, float y)
    {
        foreach (var pane in window.VisiblePanes())
        {
            var a = pane.Agent;
            if (a.PillRect.W <= 0 || !a.PillRect.Contains(x, y) || a.Turns.Last is null) continue;
            var items = new List<ContextMenu.Item>
            {
                new("Show What This Agent Changed", Icons.Eye, null, () => ShowChanges(pane, previous: false)),
            };
            if (a.Turns.BeforeLast is not null)
                items.Add(new("Since the Turn Before", Icons.Eye, null, () => ShowChanges(pane, previous: true)));
            items.Add(ContextMenu.Item.Separator);
            items.Add(new("Undo This Turn…", Icons.History, null, () => RequestUndo(pane), a.State is not (AgentState.Working or AgentState.Waiting)));
            openMenu(items, a.PillRect.X, a.PillRect.Bottom + window.Theme.S(4));
            return true;
        }
        return false;
    }

    // ---- Show ---------------------------------------------------------------------------------

    /// <summary>Opens the turn review in a tab: the working tree against the last turn's start (or the one before).</summary>
    public void ShowChanges(Pane pane, bool previous)
    {
        window.CloseMenus(Now);
        var turns = pane.Agent.Turns;
        var snapshot = previous ? turns.BeforeLast : turns.Last;
        if (snapshot is null)
        {
            ExplainNoTurn(pane);
            return;
        }
        if (Environment.ProcessPath is not { } self) return;
        string label = previous ? $"the start of {pane.Agent.Name}'s turn before last" : $"the start of {pane.Agent.Name}'s last turn";
        string[] argv = [self, "review", "--turn", snapshot.Tree, "--turn-label", label];
        if (launches.SpawnToolTab(argv, snapshot.Root, "Couldn't open the changes") is not { } tab) return;
        tab.CustomTitle = TabTitlePrefix + pane.Agent.Name;
        tab.TransientTitle = true;
        window.Redraw();
    }

    /// <summary>No snapshot: says whether that's because the pane isn't in a repository or no turn has started yet.</summary>
    private void ExplainNoTurn(Pane pane)
    {
        string? cwd = tracks.Cwd(pane);
        if (cwd is null)
        {
            window.Toast(ToastKind.Info, "No turn recorded yet", "erikterm doesn't know this pane's folder");
            return;
        }
        jobs.Run(() => new Probe(GitTool.TopLevel(cwd)), probe =>
        {
            if (probe?.Root is null) window.Toast(ToastKind.Info, "Not a git repository", $"{pane.Agent.Name}'s changes are tracked with git: {cwd}");
            else window.Toast(ToastKind.Info, "No turn recorded yet", $"erikterm records the files when {pane.Agent.Name} starts working");
        }, wakeLoop: true);
    }

    // ---- Undo ---------------------------------------------------------------------------------

    /// <summary>Undo This Turn…: lists the turn's files on the info bar first; refused while the agent works.</summary>
    public void RequestUndo(Pane pane)
    {
        window.CloseMenus(Now);
        if (RefuseWhileWorking(pane)) return;
        if (pane.Agent.Turns.Last is not { } snapshot)
        {
            ExplainNoTurn(pane);
            return;
        }
        jobs.Run(() =>
        {
            lock (pane.Agent.Turns.Gate) return new Changes(snapshot, AgentTurnGit.Changes(snapshot.Root, snapshot.Tree));
        }, result =>
        {
            if (result?.Files is not { } files) { window.Toast(ToastKind.Error, "Couldn't compare with the turn's start", snapshot.Root); return; }
            if (files.Count == 0) { window.Toast(ToastKind.Info, "Nothing to undo", $"No file changed since {pane.Agent.Name}'s last turn started"); return; }
            Confirm(pane, snapshot, files);
        }, wakeLoop: true);
    }

    private bool RefuseWhileWorking(Pane pane)
    {
        if (pane.Agent.State is not (AgentState.Working or AgentState.Waiting)) return false;
        window.Toast(ToastKind.Info, $"{pane.Agent.Name} is still working", "Undo This Turn waits until the turn is over");
        return true;
    }

    private void Confirm(Pane pane, TurnSnapshot snapshot, List<ReviewFile> files)
    {
        infoBar.Show(new InfoBarMessage
        {
            Key = UndoKey,
            Priority = 5,
            Tone = InfoBarTone.Warning,
            Icon = Icons.History,
            Label = pane.Agent.Name,
            Text = AgentTurnText.UndoQuestion(files),
            Detail = AgentTurnText.FileList(files),
            Buttons =
            [
                new InfoBarButton("Undo", () => Undo(pane, snapshot, files), primary: true),
                new InfoBarButton("Show Changes", () => ShowChanges(pane, previous: false)),
                new InfoBarButton("Cancel", () => infoBar.Remove(UndoKey, Now)),
            ],
            Dismissed = () => infoBar.Remove(UndoKey, Now),
        }, window.Theme, Now);
        window.Redraw();
    }

    private void Undo(Pane pane, TurnSnapshot snapshot, List<ReviewFile> files)
    {
        infoBar.Remove(UndoKey, Now);
        if (RefuseWhileWorking(pane)) return; // it started again while the question was up
        jobs.Run(() =>
        {
            lock (pane.Agent.Turns.Gate) return AgentTurnGit.Undo(snapshot.Root, snapshot.Tree, files);
        }, result =>
        {
            if (result is null) window.Toast(ToastKind.Error, "Undo failed", null);
            else if (result.Error is { } error) window.Toast(ToastKind.Error, "Undo was partly done", error);
            else window.Toast(ToastKind.Success, "Turn undone", AgentTurnText.UndoneSummary(result));
            window.Redraw();
        }, wakeLoop: true);
    }
}

/// <summary>The words of the undo question and its result (plain, testable).</summary>
internal static class AgentTurnText
{
    public static string UndoQuestion(IReadOnlyList<ReviewFile> files) => $"Undo this turn's {Counted.Of(files.Count, "file")}?";

    /// <summary>"restore a.cs, b.cs · delete new.txt": what Undo will do to which file.</summary>
    public static string FileList(IReadOnlyList<ReviewFile> files)
    {
        var restore = files.Where(f => f.Change != ReviewChange.Added).Select(f => f.Path).ToList();
        var delete = files.Where(f => f.Change == ReviewChange.Added).Select(f => f.Path).ToList();
        var parts = new List<string>(2);
        if (restore.Count > 0) parts.Add("restore " + string.Join(", ", restore));
        if (delete.Count > 0) parts.Add("delete " + string.Join(", ", delete));
        return string.Join("  ·  ", parts);
    }

    public static string UndoneSummary(TurnUndoResult r)
    {
        var parts = new List<string>(2);
        if (r.Restored > 0) parts.Add($"{Counted.Of(r.Restored, "file")} restored");
        if (r.Deleted > 0) parts.Add($"{Counted.Of(r.Deleted, "new file")} deleted");
        return parts.Count == 0 ? "Nothing needed changing" : string.Join(", ", parts);
    }
}
