using System.Diagnostics;
using ErikTerm.App.Host;
using ErikTerm.App.Ipc;
using ErikTerm.App.Notifications;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Automations;

/// <summary>
/// The runner's view of the process: the config's automations, a window to start a run in (the one in front, as
/// <c>erikterm cli new-worktree --background</c> would), every window's panes, and the notification bar.
/// </summary>
internal sealed class AppAutomationHost(App app, ProcessPanes panes, AutomationLog log) : IAutomationHost
{
    public IReadOnlyList<AutomationSettings> Automations => app.Settings.Automations;

    private Settings? _globalsFrom;
    private AutomationGlobals _globals = new();

    public AutomationGlobals Globals
    {
        get
        {
            var settings = app.Settings;
            if (!ReferenceEquals(settings, _globalsFrom))
            {
                _globalsFrom = settings;
                _globals = new AutomationGlobals(settings.AutomationMaxRunning,
                    settings.AutomationQuietHours is { } quiet ? AutomationConfig.QuietHours(quiet) : null,
                    settings.AutomationOnBattery,
                    settings.AutomationDigest is { } digest ? AutomationConfig.ClockTime(digest) : null);
            }
            return _globals;
        }
    }

    private bool? _onBattery;
    private long _batteryAt = long.MinValue;

    /// <summary>Asked at most once a minute.</summary>
    public bool? OnBattery()
    {
        long now = Environment.TickCount64;
        if (now - _batteryAt < 60_000) return _onBattery;
        _batteryAt = now;
        return _onBattery = AutomationPower.OnBattery();
    }

    /// <summary>The automations' own Issues &amp; PRs fetcher, with its own cache, so the overlay's isn't swapped out.</summary>
    private readonly Integrations.GitHubInbox _triggerInbox = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _slugs = new(StringComparer.Ordinal);

    public Task<List<AutomationItem>?> TriggerItems(AutomationSettings automation) => Task.Run(() =>
    {
        string? slug = _slugs.GetOrAdd(automation.Repo, static repo =>
            Integrations.ToolRunner.Run(["git", "-C", repo, "config", "--get-regexp", @"^remote\..*\.url$"], null, 10_000) is { Ok: true } r
                ? Integrations.GitStatusParser.GitHubSlugFromRemotes(r.Stdout) : null);
        if (slug is null) return null;
        string section = automation.Trigger == AutomationTrigger.ReviewRequested ? Integrations.InboxSection.ReviewRequested : Integrations.InboxSection.AssignedIssue;
        var report = Integrations.InboxProviders.SafeLoad(_triggerInbox, Integrations.InboxScope.Build([(slug, automation.Repo)], []), force: true);
        if (report.Error is not null) return null;
        return report.Items.Where(i => i.Section == section && !i.Team && string.Equals(i.Repo, slug, StringComparison.OrdinalIgnoreCase))
            .Select(i => new AutomationItem($"{i.Repo}#{i.Number}", i.Url, i.Title, i.Number, i.Repo)).ToList();
    });

    public Task<AutomationPublish> Publish(AutomationSettings automation, string worktree, string branch, string title, string body) =>
        Task.Run(() => AutomationGit.Publish(automation.Repo, worktree, branch, title, body, automation.OnChange == AutomationOnChange.DraftPr, automation.OnChangeHooks));

    public string? ReadPromptFile(AutomationSettings automation, out string? error) =>
        AutomationPrompt.Read(automation.PromptFile!, Path.GetDirectoryName(Path.GetFullPath(app.ConfigPath)), out error);

    public IReadOnlyList<AutomationLogEntry> LoggedSince(long sinceMs) => log.Read(limit: 2000).Where(e => e.Ended >= sinceMs).ToList();

    public DateTimeOffset Now => DateTimeOffset.Now;
    public TimeZoneInfo Zone => TimeZoneInfo.Local;
    public int ProcessId => Environment.ProcessId;

    /// <summary>Each automation's latest branch, for the pane's <see cref="AutomationOrigin"/> once it is adopted.</summary>
    private readonly Dictionary<string, string> _branches = new(StringComparer.Ordinal);

    /// <summary>Each automation's latest prompt with its variables filled in, for the pane's <see cref="AutomationOrigin"/>.</summary>
    private readonly Dictionary<string, string> _prompts = new(StringComparer.Ordinal);

    public Task<AutomationLaunch> Launch(AutomationSettings automation, string branch)
    {
        _branches[automation.Name] = branch;
        _prompts[automation.Name] = automation.Prompt;
        if (FrontWindow() is not { } window) return Task.FromResult(new AutomationLaunch(null, "no erikterm window is open"));
        try
        {
            return Outcome(window.StartAutomation(Request(automation, branch)));
        }
        catch (IpcException ex)
        {
            return Task.FromResult(new AutomationLaunch(null, ex.Message));
        }
    }

    /// <summary>A new-worktree reply as a launch: the pane once git is done (the reply comes later), or why not.</summary>
    internal static async Task<AutomationLaunch> Outcome(IpcResponse response)
    {
        if (response.Later is { } later) response = await later.Task.ConfigureAwait(false);
        return response.Ok && response.PaneId is { } pane ? new AutomationLaunch(pane, null) : new AutomationLaunch(null, response.Error ?? "the launch failed");
    }

    /// <summary>
    /// What the run asks of new-worktree: the agent in a background tab, on a branch made unique; with the prompt as its
    /// arguments only for prompt_input = "argument" (else the runner types it once the agent is ready).
    /// </summary>
    internal static IpcRequest Request(AutomationSettings automation, string branch) => new()
    {
        Command = "new-worktree",
        Cwd = automation.Repo,
        Agent = automation.Agent,
        Prompt = automation.PromptInput == AutomationPromptInput.Argument ? automation.Prompt : null,
        Model = automation.Model,
        Effort = automation.Effort,
        AgentProfileDir = automation.Profile,
        Branch = branch,
        UniqueBranch = true,
        Placement = "tab",
        NoFocus = true,
    };

    private TermWindow? FrontWindow()
    {
        if (app.Windows.Focused is { CloseRequested: false } focused) return focused;
        for (int i = 0; i < app.Windows.Count; i++) if (!app.Windows[i].CloseRequested) return app.Windows[i];
        return null;
    }

    public void Adopt(int paneId, string? automation)
    {
        if (panes.Find(paneId, out _, out _) is not { } pane) return;
        pane.Agent.Automation = automation;
        if (automation is null || pane.Agent.AutomatedBy is not null) return;
        if (Automations.FirstOrDefault(a => a.Name == automation) is { } s)
            pane.Agent.AutomatedBy = new AutomationOrigin(s.Name, s.Agent, s.When, _prompts.GetValueOrDefault(s.Name) ?? s.Prompt, _branches.GetValueOrDefault(s.Name), Now);
    }

    public AutomationPaneView? Observe(int paneId)
    {
        if (panes.Find(paneId, out _, out var window) is not { } pane) return null;
        var a = pane.Agent;
        bool ready = window is not null && !pane.Exited && window.AutomationPromptReady(pane);
        return new AutomationPaneView(a.Active && !pane.Exited, a.State, a.Usage?.CostUsd, a.Tracker.Message, LaunchOver: pane.WorktreeLaunch is null || pane.Exited,
            ReadyForPrompt: ready);
    }

    public string? TypePrompt(int paneId, string prompt)
    {
        if (panes.Find(paneId, out _, out var window) is not { } pane || window is null) return "its tab was closed";
        return window.TypeAutomationPrompt(pane, prompt);
    }

    public void Notify(int paneId, string title, string body, bool urgent)
    {
        if (panes.Find(paneId, out var tab, out var window) is { } pane && window is not null && tab is not null)
        {
            window.DeliverAutomationNotice(tab, pane, title, body, urgent);
            return;
        }
        var request = new NotificationRequest(0, NotificationSource.Program, urgent ? NotificationPriority.Waiting : NotificationPriority.Normal, "erikterm", title, body,
            Sender: new NotificationSender("Automation", title));
        var route = app.Notifications.Post(request, new NotificationContext(false, ((Agents.IAgentProcess<Panes.Pane>)app).AnyWindowFocused, Environment.TickCount64));
        if ((route & NotificationRoutes.Toast) != 0) FrontWindow()?.Toast(urgent ? ToastKind.Error : ToastKind.Info, title, body);
        for (int i = 0; i < app.Windows.Count; i++) app.Windows[i].RequestRedraw();
    }

    private Agents.AgentUsageBook Usage => ((Agents.IAgentProcess<Panes.Pane>)app).Usage;

    public UsageLimit? TightestLimit(string? configDir)
    {
        string? profile = AgentProfile.FromConfigDir(configDir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return Usage.Limits.Current(DateTimeOffset.Now.ToUnixTimeSeconds())
            .Where(l => string.Equals(l.Profile, profile, StringComparison.Ordinal)).MaxBy(l => l.UsedPercent);
    }

    public double MonthCost(string automation)
    {
        var today = DateOnly.FromDateTime(Usage.Clock().DateTime);
        var first = new DateOnly(today.Year, today.Month, 1);
        return Usage.Ledger.ByAutomation(first, today).FirstOrDefault(a => a.Name == automation)?.Totals.CostUsd ?? 0;
    }

    public string? Output(int paneId) =>
        panes.Find(paneId, out _, out var window) is { } pane && window is not null ? window.PaneOutput(pane) : null;

    public void Interrupt(int paneId)
    {
        if (panes.Find(paneId, out _, out var window) is { } pane && window is not null) window.InterruptAgent(pane);
    }

    public string? WorktreeOf(int paneId) =>
        panes.Find(paneId, out _, out _) is { LaunchCwd: { } cwd } pane && pane.Agent.AutomatedBy is not null ? cwd : null; // the plan is gone once the shell after the agent runs

    public Task<bool?> IsQuiet(string worktree, string branch) => Task.Run(() => AutomationGit.IsQuiet(worktree, branch));

    public bool ClosePane(int paneId) =>
        panes.Find(paneId, out _, out var window) is { } pane && window is not null && window.CloseAutomationPane(pane);

    public Task<string?> RemoveWorktree(string repo, string worktree, string branch) => Task.Run(() => AutomationGit.Remove(repo, worktree, branch));

    public void Log(AutomationLogEntry entry) => log.Append(entry);

    public bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
