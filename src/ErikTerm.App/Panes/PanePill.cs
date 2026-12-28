using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>
/// What a pane needs to show as a pill in the strip below another pane, its lead: an agent-team <see cref="Teammate"/>,
/// or a command pane (<see cref="RunPill"/>). Teammates/WindowTeammates.cs draws and handles both. Main thread.
/// </summary>
internal abstract class PanePill
{
    /// <summary>The pane whose strip it is in; 0: none in its tab, so it can't be hidden.</summary>
    public int LeadId;
    public string Name = "";
    /// <summary>Hidden: it takes no room in the layout (<see cref="ILayoutLeaf"/>) and keeps running.</summary>
    public bool Parked;

    // Drawing (Teammates/WindowTeammates.cs): hover, where the pill was drawn last frame, cached label.
    public Tween Hover = new(0);
    public RectF PillRect;
    /// <summary>The name and, after it, the state.</summary>
    public string Label = "";
    public float LabelWidth, LabelPx, NameWidth, StateWidth;
    /// <summary>The name as the pill shows it: cut short with "…" past <c>WindowTeammates.MaxNameWidth</c> (the tooltip has it whole).</summary>
    public string ShortName = "";
}

/// <summary>The pill of a command pane (<see cref="RunPane"/>), used while it is minimized. Its lead is the pane that asked for the run.</summary>
internal sealed class RunPill : PanePill
{
    /// <summary>The last frame showed a time of it that goes on: in the pill, or in its tooltip.</summary>
    public bool TimeOnScreen;
    private (bool Ended, int? ExitCode, long Second) _shown = (false, null, -1);

    /// <summary>"Release 40 · 8 of 10".</summary>
    public void RefreshLabel(TodoList list)
    {
        if (ReferenceEquals(list, _list)) return;
        _list = list;
        Name = list.Title;
        Label = list.Total > 0 ? Name + Rendering.RunLabel.Separator + list.Progress : Name;
        if (list.ToReview > 0) Label += Rendering.RunLabel.Separator + $"{list.ToReview} to review";
        LabelPx = 0; // measure again
    }

    private TodoList? _list;

    /// <summary>"pnpm test · 12s", then "pnpm test · exit 1"; built again only when it changes.</summary>
    public void RefreshLabel(in Rendering.RunLabel run)
    {
        var shown = (run.Ended, run.ExitCode, run.Ended ? 0 : run.Ms / 1000);
        if (shown == _shown && Name == run.Command) return;
        _shown = shown;
        Name = run.Command;
        Label = Name + Rendering.RunLabel.Separator + run.States()[^1];
        LabelPx = 0; // measure again
    }
}
