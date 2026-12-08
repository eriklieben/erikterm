using ErikTerm.App.Panes;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// Keeps <see cref="AgentPane.Models"/> (the pane's session's use per model) current for a pane running Claude Code or
/// GitHub Copilot CLI whose session is known (<see cref="AgentPane.SessionId"/>): every <see cref="WorkingMs"/> while the
/// agent works, every <see cref="IdleMs"/> otherwise, and soon after its state changes. The reading
/// (<see cref="AgentModelUsageCatalog"/>, which reads only what was written since the last time) runs on the thread pool;
/// its answer is picked up by a later poll, on the main thread.
/// </summary>
internal sealed class AgentModelTracker(Func<string, string, Task<ModelUsageSnapshot?>> read)
{
    public const int WorkingMs = 5_000, IdleMs = 30_000, StateCheckMs = 1_500;

    /// <summary>The box shows all models up to this many; past it the first <see cref="FoldedBoxModels"/> and "+2 more".</summary>
    public const int MaxBoxModels = 4, FoldedBoxModels = 3;

    /// <summary>
    /// Hook from the agent poll; <paramref name="stateChanged"/> when its state just moved. True when the pane's models or
    /// their texts changed: the caller records them and redraws.
    /// </summary>
    public bool Poll(AgentPane a, bool stateChanged, long now)
    {
        bool changed = TakeResult(a);
        string? id = a.SessionId, agent = a.Definition?.Id;
        if (id is null || agent is null || !AgentSessionFiles.Supports(agent)) return Forget(a) || changed;
        if (id != a.ModelSession)
        {
            changed |= Forget(a);
            a.ModelSession = id;
        }
        if (a.ModelRead is not null) return changed;
        if (stateChanged) a.ModelCheckAt = Math.Min(a.ModelCheckAt, a.ModelCheckedAt + StateCheckMs);
        if (now < a.ModelCheckAt) return changed;
        a.ModelCheckedAt = now;
        a.ModelCheckAt = now + (a.State == AgentState.Working ? WorkingMs : IdleMs);
        a.ModelRead = read(agent, id);
        return changed;
    }

    /// <summary>A finished read: its models, for the session it was about.</summary>
    private static bool TakeResult(AgentPane a)
    {
        if (a.ModelRead is not { IsCompleted: true } done) return false;
        a.ModelRead = null;
        if (!done.IsCompletedSuccessfully || done.Result is not { } models || a.ModelSession != a.SessionId) return false;
        a.Models = models;
        return true;
    }

    /// <summary>The agent or its session went: what was read was about it. True when there was something to forget.</summary>
    public static bool Forget(AgentPane a)
    {
        bool had = a.Models is not null;
        a.Models = null;
        a.ModelSession = null;
        a.ModelRead = null;
        a.ModelCheckAt = 0;
        a.ModelsUnfolded = false;
        return had;
    }

    /// <summary>
    /// The expanded box's model lines. Once Copilot Fusion switched models, first its last switch, which explains the models
    /// under it: "Fusion → GPT-5.4 · 09:12" (local time). Then a line per model, only when the session used more than one,
    /// the most expensive first ("Opus 5.5 · ~$1.20", with "main · 2 subagents" for Claude Code); past
    /// <see cref="MaxBoxModels"/> the first <see cref="FoldedBoxModels"/> and "+2 more", or all and "show fewer" while
    /// <paramref name="unfolded"/>. Empty when there's none of it.
    /// </summary>
    public static BoxModelLine[] BoxLines(IReadOnlyList<ModelCost> costs, FusionHistory? fusion, Func<string, string> names, bool unfolded = false)
    {
        var lines = new List<BoxModelLine>(costs.Count + 2);
        if (fusion?.Switches > 0 && fusion.Last is { } last)
            lines.Add(new BoxModelLine(BoxLineKind.Fusion, AgentPane.Shorten(ModelCosts.FusionLine(last, names), AgentPane.DoingMaxChars)));
        if (costs.Count > 1)
        {
            bool fold = costs.Count > MaxBoxModels;
            lines.AddRange(costs.Take(fold && !unfolded ? FoldedBoxModels : costs.Count).Select(ModelLine));
            if (fold) lines.Add(new BoxModelLine(BoxLineKind.More, unfolded ? "show fewer" : $"+{costs.Count - FoldedBoxModels} more"));
        }
        return [.. lines];
    }

    private static BoxModelLine ModelLine(ModelCost c)
    {
        string cost = ModelCosts.Cost(c.CostUsd);
        string text = cost.Length == 0 ? c.Name : $"{c.Name} · {cost}";
        return new BoxModelLine(BoxLineKind.Model, AgentPane.Shorten(text, AgentPane.DoingMaxChars), ModelCosts.Where(c), c.Model);
    }
}

/// <summary>What a line of the expanded box's model part is.</summary>
internal enum BoxLineKind
{
    /// <summary>A model: its swatch, its name and cost, and where it ran, dim.</summary>
    Model,
    /// <summary>Copilot Fusion's last switch, dim in the accent colour.</summary>
    Fusion,
    /// <summary>"+2 more" or "show fewer": a click unfolds or folds the models.</summary>
    More,
}

/// <summary>
/// One line of the expanded box's model part: <see cref="Text"/>, then <see cref="Detail"/> dim; <see cref="Model"/> is the
/// model id its swatch's colour comes from (Ui/ModelSwatch.cs).
/// </summary>
internal readonly record struct BoxModelLine(BoxLineKind Kind, string Text, string Detail = "", string Model = "");
