using ErikTerm.App.Notifications;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// When erikterm offers to set up an agent's status line (<see cref="StatusLineSetup"/>), for the whole process: once
/// Claude Code or GitHub Copilot CLI runs in a pane, its settings file is read once (off the main thread), and when it
/// doesn't run erikterm's status line the agent is offered once, not while it waits for you. Not Now holds until
/// erikterm quits; Don't Ask Again is kept in preferences.json (statusline_offer_declined). Thread-safe.
/// </summary>
internal sealed class StatusLineOffers(Func<IReadOnlyCollection<string>> loadDeclined, Action<string> saveDeclined)
{
    private enum Stage { Checking, Checked, Asked }

    private readonly Dictionary<string, (Stage Stage, StatusLineCheck? Check)> _agents = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private HashSet<string>? _declined;

    /// <summary>The process's offers, with Don't Ask Again in preferences.json.</summary>
    public static StatusLineOffers Process { get; } = new(
        () => PreferencesStore.Load(PreferencesStore.DefaultPath()).StatuslineOfferDeclined ?? [],
        agent =>
        {
            string path = PreferencesStore.DefaultPath();
            var prefs = PreferencesStore.Load(path);
            prefs.StatuslineOfferDeclined = [.. (prefs.StatuslineOfferDeclined ?? []).Append(agent).Distinct(StringComparer.Ordinal)];
            PreferencesStore.Save(path, prefs);
        });

    /// <summary>
    /// The agent runs in a pane: true when its settings should be read now (the first time this run, unless offers are
    /// off or it was declined for good). The caller reads them and hands the result to <see cref="Checked"/>.
    /// </summary>
    public bool ShouldCheck(string agentId, bool enabled)
    {
        if (!enabled || StatusLineAgent.ById(agentId) is null) return false;
        lock (_gate)
        {
            if (Declined.Contains(agentId) || _agents.ContainsKey(agentId)) return false;
            _agents[agentId] = (Stage.Checking, null);
            return true;
        }
    }

    /// <summary>What the agent's settings say (null: they couldn't be read: no offer this run).</summary>
    public void Checked(string agentId, StatusLineCheck? check)
    {
        lock (_gate)
            if (_agents.TryGetValue(agentId, out var a) && a.Stage == Stage.Checking) _agents[agentId] = (Stage.Checked, check);
    }

    /// <summary>
    /// The check to offer set-up for, once: the agent's settings were read, it has no status line of erikterm's, the file
    /// can be changed, and the agent isn't waiting for you (a question of its own comes first).
    /// </summary>
    public StatusLineCheck? ShouldAsk(string agentId, AgentState state, bool enabled)
    {
        if (!enabled || state == AgentState.Waiting) return null;
        lock (_gate)
        {
            if (!_agents.TryGetValue(agentId, out var a) || a.Stage != Stage.Checked || a.Check is not { CanSetUp: true } check) return null;
            if (Declined.Contains(agentId)) return null;
            _agents[agentId] = (Stage.Asked, check);
            return check;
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

    /// <summary>Set-up changed the agent's settings (or tried to): read them again the next time it runs.</summary>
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
