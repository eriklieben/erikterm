using ErikTerm.App.Notifications;
using ErikTerm.App.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// When erikterm offers to set something up for an agent, for the whole process: once the agent runs in a pane, what it
/// has is read once (off the main thread), and when there is something to set up the agent is offered once, not while it
/// waits for you. Not Now holds until erikterm quits; Don't Ask Again is kept in preferences.json. Thread-safe.
/// <paramref name="supports"/>: the agents (their ids) this is for. <paramref name="canSetUp"/>: whether what was read
/// leaves something to offer.
/// </summary>
internal class AgentOffers<TCheck>(Func<string, bool> supports, Func<TCheck, bool> canSetUp, Func<IReadOnlyCollection<string>> loadDeclined, Action<string> saveDeclined)
    where TCheck : class
{
    private enum Stage { Checking, Checked, Asked }

    private readonly Dictionary<string, (Stage Stage, TCheck? Check)> _agents = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private HashSet<string>? _declined;

    /// <summary>
    /// The agent runs in a pane: true when what it has should be read now (the first time this run, unless offers are
    /// off or it was declined for good). The caller reads it and hands the result to <see cref="Checked"/>.
    /// </summary>
    public bool ShouldCheck(string agentId, bool enabled)
    {
        if (!enabled || !supports(agentId)) return false;
        lock (_gate)
        {
            if (Declined.Contains(agentId) || _agents.ContainsKey(agentId)) return false;
            _agents[agentId] = (Stage.Checking, null);
            return true;
        }
    }

    /// <summary>What the agent has (null: it couldn't be read, or there is nothing to offer: no offer this run).</summary>
    public void Checked(string agentId, TCheck? check)
    {
        lock (_gate)
            if (_agents.TryGetValue(agentId, out var a) && a.Stage == Stage.Checking) _agents[agentId] = (Stage.Checked, check);
    }

    /// <summary>
    /// The check to offer set-up for, once: it was read, there is something to set up, and the agent isn't waiting for you
    /// (a question of its own comes first).
    /// </summary>
    public TCheck? ShouldAsk(string agentId, AgentState state, bool enabled)
    {
        if (!enabled || state == AgentState.Waiting) return null;
        lock (_gate)
        {
            if (!_agents.TryGetValue(agentId, out var a) || a.Stage != Stage.Checked || a.Check is not { } check || !canSetUp(check)) return null;
            if (Declined.Contains(agentId)) return null;
            _agents[agentId] = (Stage.Asked, check);
            return check;
        }
    }

    /// <summary>The agent may still be offered this: it hasn't been read yet, or it was and the question is still to come.</summary>
    public bool IsPending(string agentId, bool enabled)
    {
        if (!enabled || !supports(agentId)) return false;
        lock (_gate)
        {
            if (Declined.Contains(agentId)) return false;
            if (!_agents.TryGetValue(agentId, out var a) || a.Stage == Stage.Checking) return true;
            return a.Stage == Stage.Checked && a.Check is { } check && canSetUp(check);
        }
    }

    /// <summary>Don't Ask Again: never offered again, kept across runs.</summary>
    public void Decline(string agentId)
    {
        lock (_gate)
        {
            if (!Declined.Add(agentId)) return;
            _agents[agentId] = (Stage.Asked, null);
        }
        saveDeclined(agentId);
    }

    /// <summary>Set-up changed what the agent has (or tried to): read it again the next time it runs.</summary>
    public void Forget(string agentId)
    {
        lock (_gate) _agents.Remove(agentId);
    }

    /// <summary>The agent was declined for good.</summary>
    public bool IsDeclined(string agentId)
    {
        lock (_gate) return Declined.Contains(agentId);
    }

    private HashSet<string> Declined => _declined ??= new HashSet<string>(loadDeclined(), StringComparer.Ordinal);
}

/// <summary>The status line offers (<see cref="StatusLineSetup"/>): Don't Ask Again is statusline_offer_declined.</summary>
internal sealed class StatusLineOffers(Func<IReadOnlyCollection<string>> loadDeclined, Action<string> saveDeclined)
    : AgentOffers<StatusLineCheck>(id => StatusLineAgent.ById(id) is not null, check => check.CanSetUp, loadDeclined, saveDeclined)
{
    /// <summary>The process's offers, with Don't Ask Again in preferences.json.</summary>
    public static StatusLineOffers Process { get; } = new(
        () => PreferencesStore.Load(PreferencesStore.DefaultPath()).StatuslineOfferDeclined ?? [],
        agent => DeclinedAgents.Save(p => p.StatuslineOfferDeclined = DeclinedAgents.With(p.StatuslineOfferDeclined, agent)));
}

/// <summary>The skill offers (<see cref="SkillSetup"/>), for a skill that isn't there yet: Don't Ask Again is skill_offer_declined.</summary>
internal sealed class SkillOffers(Func<IReadOnlyCollection<string>> loadDeclined, Action<string> saveDeclined)
    : AgentOffers<SkillCheck>(id => SkillAgent.ById(id) is not null, check => check.State == SkillState.Missing, loadDeclined, saveDeclined)
{
    /// <summary>The process's offers, with Don't Ask Again in preferences.json.</summary>
    public static SkillOffers Process { get; } = new(
        () => PreferencesStore.Load(PreferencesStore.DefaultPath()).SkillOfferDeclined ?? [],
        agent => DeclinedAgents.Save(p => p.SkillOfferDeclined = DeclinedAgents.With(p.SkillOfferDeclined, agent)));
}

/// <summary>Keeping Don't Ask Again in preferences.json.</summary>
file static class DeclinedAgents
{
    public static List<string> With(List<string>? agents, string agent) => [.. (agents ?? []).Append(agent).Distinct(StringComparer.Ordinal)];

    public static void Save(Action<PreferencesFile> change)
    {
        string path = PreferencesStore.DefaultPath();
        var prefs = PreferencesStore.Load(path);
        change(prefs);
        PreferencesStore.Save(path, prefs);
    }
}

/// <summary>
/// An agent seen in a pane of the tab you see. <paramref name="Run"/>: which start of an agent it is
/// (<see cref="OfferTurns.NextRun"/>). <paramref name="Local"/>: it runs on this machine as this user's program, not
/// through ssh or in a container (there only its OSC 7501 records arrive).
/// </summary>
internal readonly record struct AgentSighting(string AgentId, AgentState State, int Run, bool Local);

/// <summary>
/// Keeps the offers of the whole process apart: one bar at a time, and after one, the skill offer waits for an agent
/// started later. Main thread only.
/// </summary>
internal sealed class OfferTurns
{
    private int _latestRun, _answeredAt;
    private Func<bool>? _stillUp;

    public static OfferTurns Process { get; } = new();

    /// <summary>An agent started in a pane: its number, higher than every earlier one.</summary>
    public int NextRun() => ++_latestRun;

    /// <summary>An offer is up; <paramref name="stillUp"/> says for how long.</summary>
    public void Shown(Func<bool> stillUp) => (_stillUp, _answeredAt) = (stillUp, _latestRun);

    /// <summary>An offer is up in some window.</summary>
    public bool IsBusy
    {
        get
        {
            if (_stillUp is null) return false;
            if (_stillUp()) return true;
            (_stillUp, _answeredAt) = (null, _latestRun);
            return false;
        }
    }

    /// <summary>No offer is up, and the agent started after the last one was answered.</summary>
    public bool IsFreeFor(int run) => !IsBusy && run > _answeredAt;
}

/// <summary>The bar an offer is: a question, what it does, and set up, Not Now or Don't Ask Again.</summary>
internal static class AgentOfferBar
{
    public const int Priority = 2;

    public static InfoBarMessage Message(string key, int icon, string text, string detail, InfoBarButton accept, Action notNow, Action decline) => new()
    {
        Key = key,
        Priority = Priority,
        Tone = InfoBarTone.Accent,
        Icon = icon,
        Text = text,
        Detail = detail,
        Buttons = [accept, new InfoBarButton("Not Now", notNow), new InfoBarButton("Don't Ask Again", decline)],
        Dismissed = notNow, // ✕ = not now
    };
}
