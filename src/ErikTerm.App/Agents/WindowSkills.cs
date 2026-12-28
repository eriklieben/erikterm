using ErikTerm.App.Integrations;
using ErikTerm.App.Ui;

namespace ErikTerm.App.Agents;

/// <summary>
/// A window's side of the agents' skill (<see cref="SkillSetup"/>): the offer when an agent runs without it, and the
/// palette's Set Up Agent Skills… and Remove Agent Skills…, all as a question in the info bar. The skill files are read
/// and written off the main thread, except the look the palette takes as it opens.
/// </summary>
internal sealed class WindowSkills(StatusLineWindow window, InfoBar infoBar, BackgroundJobs jobs, SkillSetup setup, SkillOffers offers,
    StatusLineOffers statusLines, OfferTurns turns)
{
    public const string OfferKey = "skill-offer", SetUpKey = "skill-setup";
    private const string SetUpTitle = "Set Up Agent Skills…";

    private static long Now => Environment.TickCount64;

    /// <summary>The window's setup, reading and writing the real skill files.</summary>
    public static WindowSkills Create(StatusLineWindow window, InfoBar infoBar, BackgroundJobs jobs) =>
        new(window, infoBar, jobs, SkillSetup.Create(Environment.GetEnvironmentVariable, Environment.ProcessPath), SkillOffers.Process, StatusLineOffers.Process, OfferTurns.Process);

    /// <summary>remote_control = "off": there is no control socket, so the skill's commands wouldn't work.</summary>
    private bool CommandsWork => window.Settings().RemoteControl != "off";

    // ---- The offer --------------------------------------------------------------------------------

    /// <summary>
    /// A coding agent runs in a pane of the tab you see (hook from the agents' poll, after the status line's): its skill is
    /// looked for the first time this run, and offered when it isn't there. The status line offer goes first, and then
    /// this one waits for an agent started later.
    /// </summary>
    public void AgentSeen(AgentSighting seen)
    {
        var settings = window.Settings();
        if (!settings.AgentSkillOffer || !CommandsWork || !seen.Local) return;
        if (statusLines.IsPending(seen.AgentId, settings.AgentStatuslineOffer) || !turns.IsFreeFor(seen.Run)) return;
        if (offers.ShouldCheck(seen.AgentId, enabled: true) && SkillAgent.ById(seen.AgentId) is { } agent)
            jobs.Run(() => setup.InspectForOffer(agent), check => offers.Checked(seen.AgentId, check));
        if (offers.ShouldAsk(seen.AgentId, seen.State, enabled: true) is { } found) Offer(found);
    }

    private void Offer(SkillCheck check)
    {
        var agent = check.Agents[0];
        string key = OfferKey + agent.Id;
        infoBar.Show(AgentOfferBar.Message(key, Icons.SplitRight, $"Teach {agent.Name} to use erikterm's panes?", OfferDetail(check),
            new InfoBarButton("Install", () => Change([check], uninstall: false), primary: true),
            () => infoBar.Remove(key, Now), () => Decline(agent)), window.Theme(), Now);
        turns.Shown(() => !window.IsClosed() && infoBar.Contains(key));
        window.Redraw();
    }

    /// <summary>"Adds a skill to ~/.claude/skills for all your projects."</summary>
    private string OfferDetail(SkillCheck check)
    {
        string text = $"Adds a skill to {setup.Tilde(check.SkillsFolder)} for all your projects.";
        if (check.Agents[0].Shared) text += " Other agents read it there too.";
        return check.Link is { } link ? $"{text} ({link})" : text;
    }

    private void Decline(SkillAgent agent)
    {
        infoBar.Remove(OfferKey + agent.Id, Now);
        offers.Decline(agent.Id);
        window.Toast(ToastKind.Info, $"erikterm won't ask about {agent.Name}'s skill again", SetUpTitle + " in the palette still does it");
    }

    // ---- The palette ------------------------------------------------------------------------------

    /// <summary>Palette entries (hook from BuildCommands, as the palette opens): Remove only when a skill is installed.</summary>
    public void AddCommands(Action<string, string, int, string, Func<bool>?> add)
    {
        if (CommandsWork) add("Agents", SetUpTitle, Icons.Gear, "SetUpAgentSkills", null);
        if (setup.Inspect(SkillAgent.All).Exists(c => c.CanRemove)) add("Agents", "Remove Agent Skills…", Icons.Clear, "RemoveAgentSkills", null);
    }

    /// <summary>Looks at the skills of the agents used here, then asks before adding or updating the ones that need it.</summary>
    public void OpenSetUp()
    {
        if (!CommandsWork)
        {
            window.Toast(ToastKind.Info, "Agents can't use erikterm's panes", "remote_control = \"off\" in the config");
            return;
        }
        jobs.Run(() => setup.Inspect(SkillAgent.All.Where(setup.IsUsed)), checks =>
        {
            if (checks is null) return;
            if (checks.Count == 0) window.Toast(ToastKind.Info, "No agent to set up", $"None of {string.Join(", ", SkillAgent.All.Select(a => a.Name))} has a settings folder here");
            else Ask(checks, c => c.CanSetUp, "Nothing to set up", "Set up erikterm's skill for", new("Set Up", () => Change(checks.FindAll(c => c.CanSetUp), uninstall: false), primary: true));
        }, wakeLoop: true);
    }

    /// <summary>Looks at every skill file, also of agents no longer used, then asks before removing erikterm's.</summary>
    public void OpenRemove() => jobs.Run(() => setup.Inspect(SkillAgent.All).FindAll(c => c.State != SkillState.Missing), checks =>
    {
        if (checks is null) return;
        Ask(checks, c => c.CanRemove, "No skill to remove", "Remove erikterm's skill for", new("Remove", () => Change(checks.FindAll(c => c.CanRemove), uninstall: true), primary: true));
    }, wakeLoop: true);

    /// <summary>One question for the skills in <paramref name="checks"/> that <paramref name="applies"/> names; a toast when there are none.</summary>
    private void Ask(List<SkillCheck> checks, Predicate<SkillCheck> applies, string nothing, string question, InfoBarButton accept)
    {
        var chosen = checks.FindAll(applies);
        if (chosen.Count == 0)
        {
            window.Toast(ToastKind.Info, nothing, States(checks));
            return;
        }
        infoBar.Show(new InfoBarMessage
        {
            Key = SetUpKey,
            Priority = AgentOfferBar.Priority + 1,
            Tone = InfoBarTone.Accent,
            Icon = Icons.Gear,
            Text = $"{question} {string.Join(" and ", chosen.Select(c => c.Names))}?",
            Detail = States(checks),
            Buttons = [accept, new InfoBarButton("Cancel", () => infoBar.Remove(SetUpKey, Now))],
            Dismissed = () => infoBar.Remove(SetUpKey, Now),
        }, window.Theme(), Now);
        window.Redraw();
    }

    /// <summary>"~/.claude/skills/erikterm/SKILL.md: none yet · ~/.agents/skills/erikterm/SKILL.md: installed".</summary>
    private string States(List<SkillCheck> checks) => string.Join(" · ", checks.Select(c => $"{setup.Tilde(c.Path)}: {State(c)}"));

    private static string State(SkillCheck check)
    {
        string state = check.State switch
        {
            SkillState.Missing => "none yet",
            SkillState.Installed => "installed",
            SkillState.Outdated => "an older one",
            _ => $"left alone, {check.Problem}",
        };
        return check.Link is { } link ? $"{state} ({link})" : state;
    }

    // ---- Writing ----------------------------------------------------------------------------------

    private void Change(List<SkillCheck> checks, bool uninstall)
    {
        infoBar.Remove(SetUpKey, Now);
        foreach (var agent in checks.SelectMany(c => c.Agents)) infoBar.Remove(OfferKey + agent.Id, Now);
        jobs.Run(() => checks.ConvertAll(c => setup.Apply(c, uninstall, dryRun: false)), results =>
        {
            if (!uninstall) foreach (var agent in SkillAgent.All) offers.Forget(agent.Id); // agents share a file: look again the next time one runs
            if (results is not null) Report(results, uninstall);
        }, wakeLoop: true);
    }

    private void Report(List<SkillResult> results, bool uninstall)
    {
        var failed = results.FindAll(r => r.Failed);
        if (failed.Count > 0)
            window.Toast(ToastKind.Error, uninstall ? "Couldn't remove the skill" : "Couldn't install the skill",
                string.Join(" · ", failed.Select(r => $"{setup.Tilde(r.Check.Path)}: {r.Message}")));
        var done = results.FindAll(r => r.Changed);
        if (done.Count == 0) return;
        var details = done.Select(r => setup.Tilde(r.Check.Path));
        if (!uninstall) details = details.Concat(done.SelectMany(r => r.Check.Agents).Select(a => a.Reload).OfType<string>());
        window.Toast(ToastKind.Success, uninstall ? "Skill removed" : "Skill installed", string.Join(" · ", details));
    }
}
