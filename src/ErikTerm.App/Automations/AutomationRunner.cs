using ErikTerm.Config;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Automations;

/// <summary>What a run's launch came to: the new pane, or why there is none.</summary>
internal readonly record struct AutomationLaunch(int? PaneId, string? Error);

/// <summary>
/// What a run's pane shows now: whether an agent is there, its state, cost and last message. <paramref name="LaunchOver"/>:
/// the pane's launch went on to the shell, so the agent exited, also one erikterm doesn't recognize.
/// <paramref name="ReadyForPrompt"/>: the agent runs in the foreground, asks nothing, and its screen has been still for a
/// moment, so text typed now lands in its input box.
/// </summary>
internal readonly record struct AutomationPaneView(bool AgentActive, AgentState State, double? CostUsd, string? Message, bool LaunchOver = false,
    bool ReadyForPrompt = false);

/// <summary>What the runner needs of the process (App/Automations/AppAutomationHost.cs); tests give a fake.</summary>
internal interface IAutomationHost
{
    IReadOnlyList<AutomationSettings> Automations { get; }
    DateTimeOffset Now { get; }
    TimeZoneInfo Zone { get; }
    int ProcessId { get; }
    /// <summary>Starts the run like New Agent Worktree: a worktree and branch from the default branch, the agent in a background tab.</summary>
    Task<AutomationLaunch> Launch(AutomationSettings automation, string branch);
    /// <summary>
    /// The run's pane was opened (<paramref name="automation"/> set): its agent's notifications are the run's, and
    /// Agents/WindowAgents.cs leaves them to the runner; null once the run is over and the pane is the user's.
    /// </summary>
    void Adopt(int paneId, string? automation);
    /// <summary>The pane now; null once it has closed.</summary>
    AutomationPaneView? Observe(int paneId);
    /// <summary>Types <paramref name="prompt"/> into the agent's input box and presses Enter; why it couldn't, or null.</summary>
    string? TypePrompt(int paneId, string prompt);
    /// <summary>Posts to the notification bar (and the desktop, as configured); <paramref name="paneId"/> 0 for none.</summary>
    void Notify(int paneId, string title, string body, bool urgent);
    bool IsProcessAlive(int pid);
}

/// <summary>One automation as the Agents list shows it.</summary>
/// <param name="Missed">When the latest missed slot was ("Mon 09:30"); "" when none was missed since the last run.</param>
/// <summary>An automation for Agent Usage: its schedule, agent and recent runs (oldest first).</summary>
internal sealed record AutomationSummary(string Name, string Schedule, string Agent, List<AutomationRun> Runs);

internal sealed record AutomationLine(string Name, string Schedule, string Next, string Last, string Missed, bool Enabled, bool Running);

/// <summary>
/// Scheduled agent runs, for the whole process: each <c>[[automation]]</c> from the config starts when its schedule says,
/// while erikterm runs. A slot that passed while erikterm wasn't running (or the computer slept) is not run late: the
/// list says "missed". A run never overlaps the same automation's previous one, in this process or another. Before a run
/// the repository must exist and be a git repository, else it is skipped with a notification. The run is followed
/// through its pane: when the agent waits, finishes or exits, the notification bar says so, and automations.json
/// keeps the last run (when, how it went, what it cost).
/// </summary>
internal sealed class AutomationRunner(IAutomationHost host, AutomationStore store)
{
    private const long TickMs = 1000;
    /// <summary>A slot found this much later than it was due (the computer slept, the loop was stuck) counts as missed.</summary>
    internal static readonly TimeSpan Late = TimeSpan.FromMinutes(5);

    private sealed class Live(AutomationSettings settings, AutomationRecord record)
    {
        public AutomationSettings Settings = settings;
        public readonly AutomationRecord Record = record;
        public DateTimeOffset? Next;
        public int? PaneId;
        public Task<AutomationLaunch>? Launching;
        public bool AgentSeen, Worked;
        /// <summary>The prompt still to be typed (prompt_input = "type"), and since when it has waited for the agent (not for you), for <see cref="ReadyTimeout"/>.</summary>
        public string? PendingPrompt;
        public DateTimeOffset OpenedAt;
    }

    /// <summary>How long an agent may take to show its input box before the run gives up typing the prompt (a question it asks doesn't count).</summary>
    internal static readonly TimeSpan ReadyTimeout = TimeSpan.FromMinutes(3);

    private readonly Dictionary<string, Live> _live = new(StringComparer.Ordinal);
    private IReadOnlyList<AutomationSettings>? _synced;
    private long _tickAt;

    /// <summary>Hook from the event loop (it wakes at least every 10 s): about once a second, starts what is due and follows runs.</summary>
    public void Tick(long nowMs)
    {
        if (nowMs < _tickAt) return;
        _tickAt = nowMs + TickMs;
        Sync();
        var now = host.Now;
        foreach (var live in _live.Values)
        {
            Follow(live);
            if (live.Next is not { } next || next > now) continue;
            if (IsEnabled(live)) Due(live, next, now);
            else live.Next = live.Settings.Schedule.Next(now, host.Zone); // off: its slots pass by, neither run nor missed
        }
    }

    // ---- The config ---------------------------------------------------------------------------------

    /// <summary>Takes in the config's automations when they changed (startup, a reload).</summary>
    private void Sync()
    {
        var automations = host.Automations;
        if (ReferenceEquals(automations, _synced)) return;
        _synced = automations;
        var now = host.Now;
        AutomationStateFile? stored = null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var settings in automations)
        {
            names.Add(settings.Name);
            if (_live.TryGetValue(settings.Name, out var live)) Reconfigure(live, settings, now);
            else
            {
                stored ??= store.Load();
                live = new Live(settings, stored.Automations.GetValueOrDefault(settings.Name) ?? new AutomationRecord());
                _live[settings.Name] = live;
                Start(live, now);
            }
        }
        foreach (var gone in _live.Keys.Where(k => !names.Contains(k)).ToList()) _live.Remove(gone);
    }

    /// <summary>First sight in this process: a run left in progress by an erikterm that is gone is over, and passed slots are missed.</summary>
    private void Start(Live live, DateTimeOffset now)
    {
        var record = live.Record;
        DropStaleOverride(live);
        if (record.LastRun is { InProgress: true } run && (run.Pid == host.ProcessId || !host.IsProcessAlive(run.Pid)))
        {
            run.State = AutomationRunState.Closed;
            run.Detail = "erikterm closed during the run";
        }
        if (!IsEnabled(live) || record.Since == 0) record.Since = now.ToUnixTimeMilliseconds(); // a disabled one misses nothing
        else if (LatestMissed(live.Settings.Schedule, Math.Max(record.Since, LastSlot(record)), now, host.Zone) is { } missed)
            record.Missed = Math.Max(record.Missed ?? 0, missed.ToUnixTimeMilliseconds());
        live.Next = live.Settings.Schedule.Next(now, host.Zone);
        Save(live);
    }

    /// <summary>A reload: a new schedule counts from now (its earlier slots were never due); enabled may have changed.</summary>
    private void Reconfigure(Live live, AutomationSettings settings, DateTimeOffset now)
    {
        bool wasEnabled = IsEnabled(live), newSchedule = settings.Schedule.Text != live.Settings.Schedule.Text;
        live.Settings = settings;
        bool changed = DropStaleOverride(live);
        if (newSchedule || (!wasEnabled && IsEnabled(live)))
        {
            live.Record.Since = now.ToUnixTimeMilliseconds();
            live.Next = settings.Schedule.Next(now, host.Zone);
            changed = true;
        }
        if (changed) Save(live);
    }

    /// <summary>Enable or Disable… holds until the config's own enabled changes.</summary>
    private static bool DropStaleOverride(Live live)
    {
        var record = live.Record;
        if (record.Enabled is null || record.EnabledInConfig == live.Settings.Enabled) return false;
        record.Enabled = null;
        record.EnabledInConfig = null;
        return true;
    }

    private static bool IsEnabled(Live live) => live.Record.Enabled ?? live.Settings.Enabled;

    private static long LastSlot(AutomationRecord record) => Math.Max(Math.Max(record.LastRun?.Slot ?? 0, record.Skipped?.Slot ?? 0), record.Missed ?? 0);

    /// <summary>The last slot after <paramref name="sinceMs"/> and before <paramref name="now"/>, or null when none passed.</summary>
    internal static DateTimeOffset? LatestMissed(AutomationSchedule schedule, long sinceMs, DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTimeOffset? missed = null;
        var at = DateTimeOffset.FromUnixTimeMilliseconds(sinceMs);
        for (int i = 0; i < 10_000 && schedule.Next(at, zone) is { } next && next < now; i++) missed = at = next;
        return missed;
    }

    // ---- Running ------------------------------------------------------------------------------------

    private void Due(Live live, DateTimeOffset slot, DateTimeOffset now)
    {
        live.Next = live.Settings.Schedule.Next(now, host.Zone);
        if (now - slot > Late)
        {
            live.Record.Missed = slot.ToUnixTimeMilliseconds();
            Save(live);
            return;
        }
        if (Run(live, slot, now) is { } problem)
            host.Notify(0, $"Automation {live.Settings.Name} skipped", problem, urgent: false);
    }

    /// <summary>Starts a run for <paramref name="slot"/>; why it can't, or null (also when another erikterm took the slot).</summary>
    private string? Run(Live live, DateTimeOffset slot, DateTimeOffset now)
    {
        var settings = live.Settings;
        string? problem = Busy(live) ? "its previous run is still going" : RepoProblem(settings.Repo);
        if (problem is not null)
        {
            live.Record.Skipped = new AutomationRun { Slot = slot.ToUnixTimeMilliseconds(), Started = now.ToUnixTimeMilliseconds(), State = AutomationRunState.Skipped, Detail = problem, Pid = host.ProcessId };
            Save(live);
            return problem;
        }
        if (!store.Claim(settings.Name, slot.ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds())) return null;
        string branch = AutomationConfig.Branch(settings.BranchTemplate, settings.Name, TimeZoneInfo.ConvertTime(now, host.Zone).DateTime);
        live.Record.Archive();
        live.Record.LastRun = new AutomationRun
        {
            Slot = slot.ToUnixTimeMilliseconds(), Started = now.ToUnixTimeMilliseconds(), State = AutomationRunState.Starting, Branch = branch, Pid = host.ProcessId,
        };
        live.PaneId = null;
        live.AgentSeen = live.Worked = false;
        Save(live);
        live.Launching = host.Launch(settings, branch);
        return null;
    }

    private bool Busy(Live live)
    {
        if (live.Launching is not null || live.PaneId is not null) return true;
        return live.Record.LastRun is { InProgress: true } run && run.Pid != host.ProcessId && host.IsProcessAlive(run.Pid);
    }

    /// <summary>Why <paramref name="repo"/> can't be run in: it must be a directory with a .git (a directory, or a file in a linked worktree).</summary>
    internal static string? RepoProblem(string repo)
    {
        if (!Directory.Exists(repo)) return $"{repo} doesn't exist";
        string git = Path.Combine(repo, ".git");
        return Directory.Exists(git) || File.Exists(git) ? null : $"{repo} isn't a git repository";
    }

    /// <summary>A run's launch came back, or its pane changed: records it and says so in the notification bar.</summary>
    private void Follow(Live live)
    {
        if (live.Launching is { IsCompleted: true } launching) Launched(live, launching);
        if (live.PaneId is not { } paneId || live.Record.LastRun is not { } run) return;
        if (host.Observe(paneId) is not { } view)
        {
            live.PaneId = null;
            if (run.InProgress) SetState(live, AutomationRunState.Closed, "its tab was closed");
            return;
        }
        if (view.CostUsd is { } cost) run.CostUsd = cost;
        if (view.AgentActive) live.AgentSeen = true;
        if (view.State is AgentState.Working or AgentState.Waiting) live.Worked = true;
        if (view.State == AgentState.Waiting && view.AgentActive) run.Waited = true;
        if (live.PendingPrompt is { } prompt && TypeWhenReady(live, paneId, view, prompt)) return;
        var state = StateOf(live, view, run.State);
        if (live.PendingPrompt is not null && state == AutomationRunState.Done) return; // not started on the prompt yet
        if (state == run.State) return;
        SetState(live, state, view.Message);
        Announce(live, paneId, state, view.Message);
        if (run.InProgress) return;
        live.PaneId = null; // finished: the pane is the user's now
        host.Adopt(paneId, null);
    }

    /// <summary>
    /// prompt_input = "type": once the agent shows its input box, types the prompt there. While it asks something first
    /// (a folder trust question, a sign-in), nothing is typed: the run says it is waiting, and the prompt goes in once
    /// that is answered. True when the run ended here (typing failed, or the agent never got ready).
    /// </summary>
    private bool TypeWhenReady(Live live, int paneId, AutomationPaneView view, string prompt)
    {
        if (view.ReadyForPrompt)
        {
            live.PendingPrompt = null;
            live.Worked = false; // what came before (a question answered) isn't the work: done means done with the prompt
            if (host.TypePrompt(paneId, prompt) is not { } error) return false;
            Give(live, paneId, $"couldn't type the prompt: {error}");
            return true;
        }
        if (view.State == AgentState.Waiting)
        {
            live.OpenedAt = host.Now; // the time it waits for you doesn't count
            return false;
        }
        if (host.Now - live.OpenedAt < ReadyTimeout) return false;
        live.PendingPrompt = null;
        Give(live, paneId, view.AgentActive ? "the agent didn't show its input box" : "the agent didn't start");
        return true;
    }

    /// <summary>The prompt couldn't be typed: the run is over with <paramref name="detail"/>, said so, and the pane is the user's.</summary>
    private void Give(Live live, int paneId, string detail)
    {
        SetState(live, AutomationRunState.Failed, detail);
        host.Notify(paneId, $"Automation {live.Settings.Name}: prompt not sent", $"{detail}. Its tab is still open: type the prompt there yourself.", urgent: true);
        live.PaneId = null;
        host.Adopt(paneId, null);
    }

    private void Launched(Live live, Task<AutomationLaunch> launching)
    {
        live.Launching = null;
        var result = launching.IsCompletedSuccessfully ? launching.Result : new AutomationLaunch(null, launching.Exception?.GetBaseException().Message ?? "the launch was cancelled");
        if (result.PaneId is { } paneId && result.Error is null)
        {
            live.PaneId = paneId;
            live.OpenedAt = host.Now;
            live.PendingPrompt = live.Settings.PromptInput == AutomationPromptInput.Type ? live.Settings.Prompt : null;
            host.Adopt(paneId, live.Settings.Name);
            SetState(live, AutomationRunState.Working, null);
            return;
        }
        string error = result.Error ?? "the launch failed";
        SetState(live, AutomationRunState.Failed, error);
        host.Notify(0, $"Automation {live.Settings.Name} couldn't start", error, urgent: false);
    }

    /// <summary>
    /// The run's state from its pane: waiting while the agent waits; done once it finished a turn (idle only counts after
    /// it worked, as an agent may show its prompt before it reads the first one); exited when the agent left the pane.
    /// </summary>
    private static AutomationRunState StateOf(Live live, AutomationPaneView view, AutomationRunState current)
    {
        if (view.LaunchOver || (!view.AgentActive && live.AgentSeen)) return AutomationRunState.Exited;
        if (!view.AgentActive) return current;
        return view.State switch
        {
            AgentState.Waiting => AutomationRunState.Waiting,
            AgentState.Working => AutomationRunState.Working,
            AgentState.Done => AutomationRunState.Done,
            AgentState.Idle when live.Worked => AutomationRunState.Done,
            _ => current,
        };
    }

    private void Announce(Live live, int paneId, AutomationRunState state, string? message)
    {
        string name = live.Settings.Name, agent = live.Settings.Agent;
        string cost = live.Record.LastRun?.CostUsd is { } usd and > 0 ? AgentUsage.Cost(usd) ?? "" : "";
        string body = cost;
        if (!string.IsNullOrEmpty(message)) body = cost.Length == 0 ? message : $"{message} · {cost}";
        switch (state)
        {
            case AutomationRunState.Waiting: host.Notify(paneId, $"Automation {name}: {agent} is waiting", body, urgent: true); break;
            case AutomationRunState.Done: host.Notify(paneId, $"Automation {name}: {agent} finished", body, urgent: false); break;
            case AutomationRunState.Exited: host.Notify(paneId, $"Automation {name}: {agent} exited", body, urgent: false); break;
        }
    }

    private void SetState(Live live, AutomationRunState state, string? detail)
    {
        if (live.Record.LastRun is not { } run) return;
        run.State = state;
        if (detail is not null) run.Detail = detail;
        Save(live);
    }

    private void Save(Live live) => store.Save(live.Settings.Name, live.Record);

    // ---- The palette and the Agents list ----------------------------------------------------------

    /// <summary>The automations by name, as configured.</summary>
    public IReadOnlyList<string> Names()
    {
        Sync();
        return _live.Keys.ToList();
    }

    public bool IsEnabled(string name)
    {
        Sync();
        return _live.TryGetValue(name, out var live) && IsEnabled(live);
    }

    /// <summary>Automation: Run Now…: a run now, also when disabled; why not, or null when it started.</summary>
    public string? RunNow(string name)
    {
        Sync();
        if (!_live.TryGetValue(name, out var live)) return $"There is no automation {name}";
        var now = host.Now;
        return Run(live, now, now);
    }

    /// <summary>Automation: Enable or Disable…: flips it until the config's enabled changes; returns whether it is enabled now.</summary>
    public bool Toggle(string name)
    {
        Sync();
        if (!_live.TryGetValue(name, out var live)) return false;
        bool enabled = !IsEnabled(live);
        live.Record.Enabled = enabled;
        live.Record.EnabledInConfig = live.Settings.Enabled;
        if (enabled) live.Record.Since = host.Now.ToUnixTimeMilliseconds(); // slots while it was off weren't missed
        live.Next = live.Settings.Schedule.Next(host.Now, host.Zone);
        Save(live);
        return enabled;
    }

    /// <summary>Each automation for the Agents list: next run, last run (when, how, cost), missed, enabled.</summary>
    public List<AutomationLine> Lines()
    {
        Sync();
        var now = host.Now;
        var lines = new List<AutomationLine>(_live.Count);
        foreach (var live in _live.Values)
        {
            var record = live.Record;
            bool enabled = IsEnabled(live);
            var last = Latest(record.LastRun, record.Skipped);
            string missed = record.Missed is { } m && m > (last?.Slot ?? 0) ? AutomationText.When(DateTimeOffset.FromUnixTimeMilliseconds(m), now, host.Zone) : "";
            string next = enabled ? AutomationText.Next(live.Next, now, host.Zone) : "disabled";
            lines.Add(new AutomationLine(live.Settings.Name, live.Settings.Schedule.Text, next, AutomationText.Last(last, now, host.Zone), missed, enabled, Busy(live)));
        }
        return lines;
    }

    /// <summary>Each automation with its last <paramref name="runs"/> runs, for Agent Usage.</summary>
    public List<AutomationSummary> Summaries(int runs)
    {
        Sync();
        return _live.Values.Select(l => new AutomationSummary(l.Settings.Name, l.Settings.Schedule.Text, l.Settings.Agent, l.Record.Recent(runs))).ToList();
    }

    private static AutomationRun? Latest(AutomationRun? run, AutomationRun? skipped)
    {
        if (run is null) return skipped;
        if (skipped is null) return run;
        return skipped.Started > run.Started ? skipped : run;
    }
}
