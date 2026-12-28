using ErikTerm.App.Integrations;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>What <see cref="WindowStatusLines"/> and <see cref="WindowSkills"/> need from their window: TermWindow gives them these, tests give fakes.</summary>
internal sealed record StatusLineWindow(
    Func<Theme> Theme,
    Func<Settings> Settings,
    Action<ToastKind, string, string?> Toast,
    Action Redraw,
    Func<bool>? Closed = null)
{
    /// <summary>The window is gone, and any bar in it.</summary>
    public bool IsClosed() => Closed?.Invoke() == true;
}

/// <summary>
/// A window's side of setting up the agents' status lines (<see cref="StatusLineSetup"/>): the palette's Set Up Agent
/// Status Lines… and the offer when Claude Code or GitHub Copilot CLI runs without erikterm's status line, both as a
/// question in the info bar. The settings files are read and written off the main thread.
/// </summary>
internal sealed class WindowStatusLines(StatusLineWindow window, InfoBar infoBar, BackgroundJobs jobs, StatusLineOffers offers,
    Func<StatusLineAgent, StatusLineCheck> inspect, Func<StatusLineAgent, StatusLineResult> install, OfferTurns? turns = null)
{
    public const string OfferKey = "statusline-offer", SetUpKey = "statusline-setup";
    private const int Priority = AgentOfferBar.Priority;

    private readonly OfferTurns _turns = turns ?? new OfferTurns();

    private static long Now => Environment.TickCount64;

    /// <summary>The window's setup, reading and writing the real settings files.</summary>
    public static WindowStatusLines Create(StatusLineWindow window, InfoBar infoBar, BackgroundJobs jobs)
    {
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool windows = OperatingSystem.IsWindows();
        return new(window, infoBar, jobs, StatusLineOffers.Process,
            agent => StatusLineSetup.Inspect(agent, agent.SettingsPath(env, home)),
            agent => StatusLineSetup.Apply(agent, agent.SettingsPath(env, home), StatusLineSetup.ErikTermCommand(env, Environment.ProcessPath, windows), windows, uninstall: false, dryRun: false), OfferTurns.Process);
    }

    // ---- The offer --------------------------------------------------------------------------------

    /// <summary>
    /// A coding agent runs in a pane of the tab you see (hook from the agents' poll): its settings are read the first time
    /// this run, and once they're in, set-up is offered if it has no status line of erikterm's and isn't waiting for you.
    /// </summary>
    public void AgentSeen(string agentId, AgentState state)
    {
        bool enabled = window.Settings().AgentStatuslineOffer;
        if (offers.ShouldCheck(agentId, enabled) && StatusLineAgent.ById(agentId) is { } agent)
            jobs.Run(() => inspect(agent), check => offers.Checked(agentId, check));
        if (!_turns.IsBusy && offers.ShouldAsk(agentId, state, enabled) is { } found) Offer(found);
    }

    private void Offer(StatusLineCheck check)
    {
        string name = check.Agent.Name;
        string key = OfferKey + check.Agent.Id;
        infoBar.Show(AgentOfferBar.Message(key, Icons.Graph, $"Show {name}'s model, cost and context use here?", OfferDetail(check),
            new InfoBarButton("Set Up", () => SetUp([check]), primary: true),
            () => infoBar.Remove(key, Now), () => Decline(check)), window.Theme(), Now);
        _turns.Shown(() => !window.IsClosed() && infoBar.Contains(key));
        window.Redraw();
    }

    /// <summary>"erikterm adds its status line to ~/.claude/settings.json (your current one keeps working)".</summary>
    public static string OfferDetail(StatusLineCheck check)
    {
        string file = StatusLineText.Path(check.Path);
        return check.State == StatusLineState.Other
            ? $"erikterm adds its status line to {file} (your current one keeps working)"
            : $"erikterm adds its status line to {file}";
    }

    private void Decline(StatusLineCheck check)
    {
        infoBar.Remove(OfferKey + check.Agent.Id, Now);
        offers.Decline(check.Agent.Id);
        window.Toast(ToastKind.Info, $"erikterm won't ask about {check.Agent.Name}'s status line again",
            "Set Up Agent Status Lines… in the palette still does it");
    }

    // ---- The palette's Set Up Agent Status Lines… ---------------------------------------------------

    /// <summary>Reads both agents' settings, then asks before changing the ones without erikterm's status line.</summary>
    public void OpenSetUp() => jobs.Run(() => StatusLineAgent.All.Select(inspect).ToList(), checks =>
    {
        if (checks is null) return;
        var todo = checks.Where(c => c.CanSetUp).ToList();
        if (todo.Count == 0)
        {
            window.Toast(ToastKind.Info, "Nothing to set up", StatusLineText.States(checks));
            return;
        }
        infoBar.Show(new InfoBarMessage
        {
            Key = SetUpKey,
            Priority = Priority + 1,
            Tone = InfoBarTone.Accent,
            Icon = Icons.Graph,
            Text = $"Set up erikterm's status line for {string.Join(" and ", todo.Select(c => c.Agent.Name))}?",
            Detail = StatusLineText.States(checks),
            Buttons = [new InfoBarButton("Set Up", () => SetUp(todo), primary: true), new InfoBarButton("Cancel", () => infoBar.Remove(SetUpKey, Now))],
            Dismissed = () => infoBar.Remove(SetUpKey, Now),
        }, window.Theme(), Now);
        window.Redraw();
    }, wakeLoop: true);

    private void SetUp(List<StatusLineCheck> checks)
    {
        infoBar.Remove(SetUpKey, Now);
        foreach (var c in checks) infoBar.Remove(OfferKey + c.Agent.Id, Now);
        jobs.Run(() => checks.Select(c => install(c.Agent)).ToList(), results =>
        {
            foreach (var c in checks) offers.Forget(c.Agent.Id); // read again the next time it runs
            if (results is null) return;
            var failed = results.Where(r => r.Failed).ToList();
            if (failed.Count > 0)
                window.Toast(ToastKind.Error, "Couldn't set up the status line", string.Join(" · ", failed.Select(StatusLineText.Result)));
            var done = results.Where(r => r.Changed).ToList();
            if (done.Count > 0)
                window.Toast(ToastKind.Success, "Status line set up", string.Join(" · ", done.Select(r => StatusLineText.Path(r.Check.Path))));
        }, wakeLoop: true);
    }
}

/// <summary>How set-up writes agents' settings files and their states for the bar and the toasts.</summary>
internal static class StatusLineText
{
    /// <summary>The path with the home folder as ~.</summary>
    public static string Path(string path) => Cli.StatusLineCli.Tilde(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>"Claude Code: none yet · Copilot CLI: wraps your own" for every check.</summary>
    public static string States(IEnumerable<StatusLineCheck> checks) => string.Join(" · ", checks.Select(c => $"{c.Agent.Name}: {State(c)}"));

    public static string State(StatusLineCheck c) => c.State switch
    {
        StatusLineState.NotSetUp => "none yet",
        StatusLineState.Other => "yours keeps working inside erikterm's",
        StatusLineState.SetUp => "already set up",
        _ => $"left alone, {c.Problem}",
    };

    public static string Result(StatusLineResult r) => $"{r.Check.Agent.Name}: {r.Message}";
}
