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

/// <summary>An Issues &amp; PRs item that starts a triggered run.</summary>
internal sealed record AutomationItem(string Key, string Url, string Title, int Number, string Repo);

/// <summary>What on_change did: the draft pull request's URL (or "pushed"), or why it couldn't.</summary>
internal sealed record AutomationPublish(string? Published, string? Error);

/// <summary>The settings for all automations: how many may run at once, quiet hours, on battery, the digest's time.</summary>
internal sealed record AutomationGlobals(int MaxRunning = 0, (int From, int To)? QuietHours = null, bool OnBattery = true, int? Digest = null);

/// <summary>What the runner needs of the process (App/Automations/AppAutomationHost.cs); tests give a fake.</summary>
internal interface IAutomationHost
{
    IReadOnlyList<AutomationSettings> Automations { get; }
    AutomationGlobals Globals { get; }
    /// <summary>True while the computer runs on battery; null when it can't tell (no battery, or not known here).</summary>
    bool? OnBattery();
    /// <summary>Off the main thread: the open items of the automation's trigger in its repository; null when they couldn't be fetched.</summary>
    Task<List<AutomationItem>?> TriggerItems(AutomationSettings automation);
    /// <summary>Off the main thread: on_change for a run that changed something: commit what is left, push, maybe open a draft PR.</summary>
    Task<AutomationPublish> Publish(AutomationSettings automation, string worktree, string branch, string title, string body);
    /// <summary>prompt_file's text, read now; null (and why) when it can't be read.</summary>
    string? ReadPromptFile(AutomationSettings automation, out string? error);
    /// <summary>The runs logged since <paramref name="sinceMs"/>, for the digest.</summary>
    IReadOnlyList<AutomationLogEntry> LoggedSince(long sinceMs);
    DateTimeOffset Now { get; }
    TimeZoneInfo Zone { get; }
    int ProcessId { get; }
    /// <summary>
    /// Starts the run like New Agent Worktree: a worktree and branch from the default branch, the agent in a background tab.
    /// <paramref name="automation"/>'s Prompt has its variables filled in.
    /// </summary>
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
    /// <summary>The usage window of a Claude Code profile (its CLAUDE_CONFIG_DIR; null: the default one) that is most used now, or null when none was reported.</summary>
    UsageLimit? TightestLimit(string? configDir);
    /// <summary>What this automation's runs cost this calendar month so far, in dollars.</summary>
    double MonthCost(string automation);
    /// <summary>The last lines the pane shows, for the log; null when it is gone.</summary>
    string? Output(int paneId);
    /// <summary>Esc to the pane's agent, to stop the turn it is on.</summary>
    void Interrupt(int paneId);
    /// <summary>The worktree directory the pane was opened in; null when it is gone or has none.</summary>
    string? WorktreeOf(int paneId);
    /// <summary>Off the main thread: true when the worktree has no changed or new file and its branch no commit that no other branch has; null when git couldn't tell.</summary>
    Task<bool?> IsQuiet(string worktree, string branch);
    /// <summary>Closes the pane (its tab with it); false when it can't (the window's only pane).</summary>
    bool ClosePane(int paneId);
    /// <summary>Off the main thread: git worktree remove, then deletes the branch; why it couldn't, or null.</summary>
    Task<string?> RemoveWorktree(string repo, string worktree, string branch);
    /// <summary>Appends a run that ended or was skipped to automation-runs.jsonl.</summary>
    void Log(AutomationLogEntry entry);
}

/// <summary>One automation as the Agents list shows it.</summary>
/// <param name="Missed">When the latest missed slot was ("Mon 09:30"); "" when none was missed since the last run.</param>
/// <summary>An automation for Agent Usage: its schedule, agent and recent runs (oldest first).</summary>
internal sealed record AutomationSummary(string Name, string Schedule, string Agent, List<AutomationRun> Runs);

internal sealed record AutomationLine(string Name, string Schedule, string Next, string Last, string Missed, bool Enabled, bool Running);

/// <summary>Where a run is now.</summary>
/// <param name="Step">The step of <see cref="AutomationDiagram"/> it is at.</param>
/// <param name="Says">In words: "Working".</param>
/// <param name="Started">Unix ms.</param>
/// <param name="PaneId">Its tab's pane; null while there is none in this erikterm.</param>
internal sealed record AutomationProgress(string Step, string Says, bool NeedsYou, long Started, double? CostUsd, int? PaneId);

/// <summary>An automation for the Automations tab: its settings (with <c>enabled</c> as it is now), its line of the Agents list and the run that goes on.</summary>
internal sealed record AutomationCard(AutomationSettings Settings, AutomationLine Line, AutomationProgress? Run);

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
        /// <summary>A run that ended having maybe changed nothing: looked at after <see cref="SettleTime"/>, then cleaned up or kept.</summary>
        public Settling? Settle;
        /// <summary>The run's prompt with its variables filled in, and the item it is for (trigger).</summary>
        public string? Prompt;
        public AutomationItem? Item;
        /// <summary>A due run waiting for room: a usage window over skip_above (when_over = "wait") or automation_max_running.</summary>
        public Deferral? Deferred;
        /// <summary>catch_up: a missed slot to run once this time comes (a moment after erikterm starts or the computer wakes).</summary>
        public DateTimeOffset? CatchUpSlot, CatchUpAt;
        /// <summary>trigger: the poll under way, when the next is due, and the new items not run yet (oldest first).</summary>
        public Task<List<AutomationItem>?>? Polling;
        public DateTimeOffset NextPoll;
        public readonly Queue<AutomationItem> Queue = new();
    }

    /// <summary>A run that waits: for which slot (and item), why, and since when.</summary>
    private sealed record Deferral(DateTimeOffset Slot, string Reason, string Why, AutomationItem? Item, DateTimeOffset Since);

    /// <summary>What started a run: its schedule (also a catch-up), a trigger's item, or Run Now.</summary>
    private enum RunKind { Scheduled, Trigger, Manual }

    /// <summary>A finished run waiting to be cleaned up: its pane and worktree, when it ended, what it showed, and the git steps under way.</summary>
    private sealed class Settling(int paneId, string worktree, string branch, DateTimeOffset since, string? message, string? output, AutomationRunState state)
    {
        public readonly int PaneId = paneId;
        public readonly string Worktree = worktree, Branch = branch;
        public readonly DateTimeOffset Since = since;
        public readonly string? Message = message, Output = output;
        public readonly AutomationRunState State = state;
        public Task<bool?>? Check;
        public Task<string?>? Removal;
        public Task<AutomationPublish>? Publish;
    }

    /// <summary>How long a finished run is left before it is checked for changes: room to start typing in it, which keeps it.</summary>
    internal static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(20);

    /// <summary>How long an agent may take to show its input box before the run gives up typing the prompt (a question it asks doesn't count).</summary>
    internal static readonly TimeSpan ReadyTimeout = TimeSpan.FromMinutes(3);

    /// <summary>catch_up: how long after erikterm starts (or the computer wakes) a missed slot runs, so the network is back.</summary>
    internal static readonly TimeSpan CatchUpDelay = TimeSpan.FromSeconds(30);

    /// <summary>trigger: how often Issues &amp; PRs is asked for new items.</summary>
    internal static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(3);

    /// <summary>A run that has waited this long for a usage window (when_over = "wait") or for room is skipped after all.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromHours(24);

    private long _digestDay = -1;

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
        foreach (var live in _live.Values) Advance(live, now);
        Digest(now);
    }

    /// <summary>One automation's part of a tick: follows its run, then starts what is due.</summary>
    private void Advance(Live live, DateTimeOffset now)
    {
        Settle(live);
        Follow(live);
        Poll(live, now);
        if (live.Deferred is not null) Resume(live, now);
        if (live.CatchUpAt is { } at && at <= now) CatchUp(live, now);
        if (live.Queue.Count > 0 && !Busy(live) && live.Deferred is null) TakeItem(live, now);
        if (live.Next is not { } next || next > now) return;
        if (IsEnabled(live)) Due(live, next, now);
        else live.Next = NextSlot(live.Settings, now); // off: its slots pass by, neither run nor missed
    }

    private DateTimeOffset? NextSlot(AutomationSettings settings, DateTimeOffset after) => settings.Schedule?.Next(after, host.Zone);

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
                FirstSight(live, now);
            }
        }
        foreach (var gone in _live.Keys.Where(k => !names.Contains(k)).ToList()) _live.Remove(gone);
    }

    /// <summary>First sight in this process: a run left in progress by an erikterm that is gone is over, and passed slots are missed.</summary>
    private void FirstSight(Live live, DateTimeOffset now)
    {
        var record = live.Record;
        DropStaleOverride(live);
        if (record.LastRun is { InProgress: true } run && (run.Pid == host.ProcessId || !host.IsProcessAlive(run.Pid)))
        {
            run.State = AutomationRunState.Closed;
            run.Detail = "erikterm closed during the run";
            run.Ended = now.ToUnixTimeMilliseconds();
            Log(live, run, null);
        }
        if (!IsEnabled(live) || record.Since == 0) record.Since = now.ToUnixTimeMilliseconds(); // a disabled one misses nothing
        else if (live.Settings.Schedule is { } schedule && LatestMissed(schedule, Math.Max(record.Since, LastSlot(record)), now, host.Zone) is { } missed)
        {
            record.Missed = Math.Max(record.Missed ?? 0, missed.ToUnixTimeMilliseconds());
            if (live.Settings.CatchUp) (live.CatchUpSlot, live.CatchUpAt) = (missed, now + CatchUpDelay);
        }
        live.Next = NextSlot(live.Settings, now);
        Save(live);
    }

    /// <summary>A reload: a new schedule counts from now (its earlier slots were never due); enabled may have changed.</summary>
    private void Reconfigure(Live live, AutomationSettings settings, DateTimeOffset now)
    {
        bool wasEnabled = IsEnabled(live), newSchedule = settings.Schedule?.Text != live.Settings.Schedule?.Text;
        live.Settings = settings;
        bool changed = DropStaleOverride(live);
        if (newSchedule || (!wasEnabled && IsEnabled(live)))
        {
            live.Record.Since = now.ToUnixTimeMilliseconds();
            live.Next = NextSlot(settings, now);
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
        live.Next = NextSlot(live.Settings, now);
        if (now - slot > Late)
        {
            live.Record.Missed = slot.ToUnixTimeMilliseconds();
            if (live.Settings.CatchUp) (live.CatchUpSlot, live.CatchUpAt) = (slot, now + CatchUpDelay); // the computer woke: once, in a moment
            Save(live);
            return;
        }
        Start(live, slot, now, RunKind.Scheduled, null);
    }

    /// <summary>Starts a run, or says why it was skipped (once per reason), or leaves it waiting.</summary>
    private void Start(Live live, DateTimeOffset slot, DateTimeOffset now, RunKind kind, AutomationItem? item)
    {
        if (Run(live, slot, now, out bool announce, kind, item) is { } problem && announce)
            host.Notify(0, $"Automation {live.Settings.Name} skipped", problem, urgent: false);
    }

    /// <summary>catch_up: the missed slot runs now, once (another erikterm may have taken it).</summary>
    private void CatchUp(Live live, DateTimeOffset now)
    {
        var slot = live.CatchUpSlot;
        (live.CatchUpSlot, live.CatchUpAt) = (null, null);
        if (slot is null || !IsEnabled(live)) return;
        if (live.Record.LastRun is { } last && last.Slot >= slot.Value.ToUnixTimeMilliseconds()) return; // ran meanwhile
        Start(live, slot.Value, now, RunKind.Scheduled, null);
    }

    /// <summary>A waiting run: starts once there is room, or is skipped when something else blocks it or it waited too long.</summary>
    private void Resume(Live live, DateTimeOffset now)
    {
        if (live.Deferred is not { } d) return;
        if (!IsEnabled(live)) { live.Deferred = null; return; }
        var kind = d.Item is null ? RunKind.Scheduled : RunKind.Trigger;
        var blocked = Blocked(live, kind);
        if (blocked is var (_, reason) && Waits(live, reason) && now - d.Since < MaxWait) return;
        live.Deferred = null;
        if (blocked is var (why, r) && Waits(live, r))
        {
            Skip(live, d.Slot, now, $"waited {Math.Round(MaxWait.TotalHours)}h: {why}", r, announce: true, d.Item);
            return;
        }
        Start(live, d.Slot, now, kind, d.Item);
    }

    /// <summary>The reason word of a usage window over skip_above.</summary>
    private const string LimitReason = "limit";

    /// <summary>Reasons a due run waits for instead of being skipped: room under automation_max_running, and a usage window when_over = "wait".</summary>
    private static bool Waits(Live live, string reason) =>
        reason == "max_running" || (reason == LimitReason && live.Settings.WhenOver == AutomationWhenOver.Wait);

    /// <summary>
    /// Why a run can't start now, with a word for the reason: the previous one still going, the repository, quiet hours or
    /// battery (scheduled runs only), this month's budget (max_cost_month), a usage window over skip_above, today's
    /// triggered runs (max_triggered_day), or automation_max_running.
    /// </summary>
    private (string Problem, string Reason)? Blocked(Live live, RunKind kind)
    {
        var settings = live.Settings;
        var globals = host.Globals;
        if (live.Settle is not null) return ("its previous run is being wrapped up", "busy");
        if (Busy(live)) return ("its previous run is still going", "busy");
        if (RepoProblem(settings.Repo) is { } repo) return (repo, "repo");
        if (kind == RunKind.Scheduled && globals.QuietHours is { } quiet && InQuietHours(quiet, TimeZoneInfo.ConvertTime(host.Now, host.Zone)))
            return ("it is within automation_quiet_hours", "quiet");
        if (kind == RunKind.Scheduled && !globals.OnBattery && host.OnBattery() == true) return ("the computer runs on battery (automation_on_battery = false)", "battery");
        if (settings.MaxCostMonth is { } cap && host.MonthCost(settings.Name) is var month && month >= cap)
            return ($"this month's cost {Money(month)} reached max_cost_month {Money(cap)}", "budget");
        if (settings.SkipAbove is { } most && host.TightestLimit(settings.Profile) is { } limit && limit.UsedPercent >= most)
            return ($"the {limit.Label} limit is at {Math.Round(limit.UsedPercent).ToString("0", System.Globalization.CultureInfo.InvariantCulture)}% (skip_above = {most})", LimitReason);
        if (kind == RunKind.Trigger && settings.MaxTriggeredDay > 0 && TriggeredToday(live) >= settings.MaxTriggeredDay)
            return ($"{settings.MaxTriggeredDay} triggered runs started today (max_triggered_day)", "triggered");
        if (kind != RunKind.Manual && globals.MaxRunning > 0 && _live.Values.Count(Running) >= globals.MaxRunning)
            return ($"{globals.MaxRunning} automation runs are going (automation_max_running)", "max_running");
        return null;
    }

    /// <summary>The local day as a number, for <see cref="AutomationRecord.TriggeredDay"/>.</summary>
    private long Today() => TimeZoneInfo.ConvertTime(host.Now, host.Zone).Date.Ticks / TimeSpan.TicksPerDay;

    /// <summary>How many triggered runs this automation started today (max_triggered_day): items are created by others, so their number is not yours to choose.</summary>
    private int TriggeredToday(Live live) => live.Record.TriggeredDay == Today() ? live.Record.TriggeredRuns : 0;

    /// <summary>A run going now: being launched or in its pane (not one being wrapped up).</summary>
    private static bool Running(Live live) => live.Launching is not null || live.PaneId is not null;

    internal static bool InQuietHours((int From, int To) quiet, DateTimeOffset local)
    {
        int minute = local.Hour * 60 + local.Minute;
        return quiet.From < quiet.To ? minute >= quiet.From && minute < quiet.To : minute >= quiet.From || minute < quiet.To;
    }

    private static string Money(double usd) => AgentUsage.Cost(usd) ?? "$0.00";

    /// <summary>
    /// Starts a run for <paramref name="slot"/>; why it can't, or null (also when another erikterm took the slot).
    /// <paramref name="announce"/>: the skip is worth a notification, not the same reason as the slot before.
    /// </summary>
    private string? Run(Live live, DateTimeOffset slot, DateTimeOffset now, out bool announce, RunKind kind = RunKind.Scheduled, AutomationItem? item = null)
    {
        var settings = live.Settings;
        announce = true;
        if (Blocked(live, kind) is var (problem, reason))
        {
            if (kind == RunKind.Manual) return problem; // Run Now refused: said to you there, no slot skipped
            if (Waits(live, reason))
            {
                announce = false;
                Defer(live, new Deferral(slot, reason, problem, item, now));
                return null;
            }
            announce = reason is not ("quiet" or "battery") && !SkippedFor(live, reason);
            Skip(live, slot, now, problem, reason, announce: false, item);
            return problem;
        }
        if (Template(settings, out string? why) is not { } template)
        {
            if (kind == RunKind.Manual) return why;
            announce = !SkippedFor(live, "prompt");
            Skip(live, slot, now, why!, "prompt", announce: false, item);
            return why;
        }
        if (!store.Claim(settings.Name, slot.ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds())) return null;
        var local = TimeZoneInfo.ConvertTime(now, host.Zone).DateTime;
        string branch = AutomationConfig.Branch(settings.BranchTemplate, settings.Name, local, item?.Number);
        string prompt = AutomationPrompt.Fill(template, PromptValues(live, now, branch, item));
        if (kind == RunKind.Trigger) (live.Record.TriggeredRuns, live.Record.TriggeredDay) = (TriggeredToday(live) + 1, Today());
        live.Record.Archive();
        live.Record.LastRun = new AutomationRun
        {
            Slot = slot.ToUnixTimeMilliseconds(), Started = now.ToUnixTimeMilliseconds(), State = AutomationRunState.Starting, Branch = branch, Pid = host.ProcessId,
            Item = item?.Url,
        };
        live.PaneId = null;
        live.AgentSeen = live.Worked = false;
        live.Prompt = prompt;
        live.Item = item;
        Save(live);
        live.Launching = host.Launch(settings with { Prompt = prompt }, branch);
        return null;
    }

    /// <summary>Leaves a due run waiting for room; one already waiting covers this slot too.</summary>
    private void Defer(Live live, Deferral run)
    {
        if (live.Deferred is not null) return;
        live.Deferred = run;
        if (run.Reason == LimitReason) host.Notify(0, $"Automation {live.Settings.Name} waits", $"{Capitalized(run.Why)}: it runs once that comes down", urgent: false);
    }

    /// <summary>The slot before was skipped for the same reason: said once, not at every slot.</summary>
    private static bool SkippedFor(Live live, string reason) =>
        Latest(live.Record.LastRun, live.Record.Skipped) is { State: AutomationRunState.Skipped } before && before.Reason == reason;

    /// <summary>The prompt before its variables are filled in: prompt, or what prompt_file holds now; null, with why, when that can't be read.</summary>
    private string? Template(AutomationSettings settings, out string? why)
    {
        why = null;
        if (settings.PromptFile is null) return settings.Prompt;
        if (host.ReadPromptFile(settings, out why) is { } text) return text;
        why ??= $"can't read {settings.PromptFile}";
        return null;
    }

    /// <summary>A slot that doesn't run: kept as the last skip and logged, said when <paramref name="announce"/>.</summary>
    private void Skip(Live live, DateTimeOffset slot, DateTimeOffset now, string problem, string reason, bool announce, AutomationItem? item = null)
    {
        var skipped = new AutomationRun
        {
            Slot = slot.ToUnixTimeMilliseconds(), Started = now.ToUnixTimeMilliseconds(), Ended = now.ToUnixTimeMilliseconds(),
            State = AutomationRunState.Skipped, Detail = problem, Reason = reason, Pid = host.ProcessId, Item = item?.Url,
        };
        live.Record.Skipped = skipped;
        Save(live);
        Log(live, skipped, null);
        if (announce) host.Notify(0, $"Automation {live.Settings.Name} skipped", problem, urgent: false);
    }

    /// <summary>The prompt's variables for a run now: see <see cref="AutomationConfig.PromptVariables"/>.</summary>
    private Dictionary<string, string> PromptValues(Live live, DateTimeOffset now, string? branch, AutomationItem? item)
    {
        var local = TimeZoneInfo.ConvertTime(now, host.Zone);
        var previous = live.Record.LastRun is { State: not AutomationRunState.Skipped } run ? run : null;
        var since = previous is null ? local.AddHours(-24) : TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(previous.Started), host.Zone);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["name"] = live.Settings.Name,
            ["repo"] = live.Settings.Repo,
            ["date"] = local.ToString("yyyy-MM-dd", inv),
            ["time"] = local.ToString("HH:mm", inv),
            ["since"] = since.ToString("yyyy-MM-dd'T'HH:mm:sszzz", inv),
            ["last_run"] = previous is null ? "never" : since.ToString("yyyy-MM-dd HH:mm", inv),
            ["last_result"] = LastResult(previous),
            ["branch"] = branch ?? "",
            ["item_url"] = item?.Url ?? "",
            ["item_title"] = item?.Title ?? "",
            ["item_number"] = item is null ? "" : item.Number.ToString(inv),
            ["item_repo"] = item?.Repo ?? "",
        };
    }

    private static string LastResult(AutomationRun? run)
    {
        if (run is null) return "none";
        string result = AutomationText.Result(run.State, run.Cleaned, run.Waited, run.Reason);
        return run.Detail is { Length: > 0 } detail ? $"{result}: {detail}" : result;
    }

    private bool Busy(Live live)
    {
        if (Running(live) || live.Settle is not null) return true;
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
            TabClosed(live, run);
            return;
        }
        if (view.CostUsd is { } cost) run.CostUsd = cost;
        if (run.InProgress && OverBudget(live, run) is { } over)
        {
            Stop(live, paneId, over);
            return;
        }
        NoteActivity(live, run, view);
        if (live.PendingPrompt is { } prompt && TypeWhenReady(live, paneId, view, prompt)) return;
        var state = StateOf(live, view, run.State);
        if (live.PendingPrompt is not null && state == AutomationRunState.Done) return; // not started on the prompt yet
        if (state != run.State) StateChanged(live, paneId, run, state, view.Message);
    }

    /// <summary>What the pane has shown at some point of the run: an agent, one at work, one waiting for you.</summary>
    private static void NoteActivity(Live live, AutomationRun run, AutomationPaneView view)
    {
        if (view.AgentActive) live.AgentSeen = true;
        if (view.State is AgentState.Working or AgentState.Waiting) live.Worked = true;
        if (view.State == AgentState.Waiting && view.AgentActive) run.Waited = true;
    }

    /// <summary>The run's tab is gone: one still in progress ends with it.</summary>
    private void TabClosed(Live live, AutomationRun run)
    {
        live.PaneId = null;
        if (!run.InProgress) return;
        SetState(live, AutomationRunState.Closed, "its tab was closed");
        Finish(live, null, run.State, null, mayClean: false);
    }

    /// <summary>The run's pane shows another state: recorded and announced, and the run finished when that ends it.</summary>
    private void StateChanged(Live live, int paneId, AutomationRun run, AutomationRunState state, string? message)
    {
        SetState(live, state, message);
        bool followUp = FollowsUp(live.Settings) && state is AutomationRunState.Done or AutomationRunState.Exited;
        if (!followUp) Announce(live, paneId, state, message); // one with a follow-up is announced once that is decided
        if (run.InProgress) return;
        Finish(live, paneId, state, message, followUp);
    }

    /// <summary>A finished run is looked at again: cleanup removes it when it changed nothing, on_change publishes what it changed.</summary>
    private static bool FollowsUp(AutomationSettings settings) => settings.CleanUp || settings.OnChange != AutomationOnChange.None;

    /// <summary>Why the run must stop: its own cost over max_cost, or the month's over max_cost_month; null while within them.</summary>
    private string? OverBudget(Live live, AutomationRun run)
    {
        var settings = live.Settings;
        if (settings.MaxCost is { } cap && run.CostUsd is { } cost && cost >= cap) return $"it cost {Money(cost)}, over max_cost {Money(cap)}";
        if (settings.MaxCostMonth is { } month && host.MonthCost(settings.Name) is var spent && spent >= month)
            return $"this month's cost {Money(spent)} reached max_cost_month {Money(month)}";
        return null;
    }

    /// <summary>A run over its budget: Esc to the agent, the run failed with why, said urgently; the tab stays for you.</summary>
    private void Stop(Live live, int paneId, string why)
    {
        host.Interrupt(paneId);
        live.PendingPrompt = null;
        if (live.Record.LastRun is { } run) run.Reason = "budget";
        SetState(live, AutomationRunState.Failed, "stopped: " + why);
        host.Notify(paneId, $"Automation {live.Settings.Name} stopped", $"{Capitalized(why)}. Its tab is still open.", urgent: true);
        Finish(live, paneId, AutomationRunState.Failed, null, mayClean: false);
    }

    private static string Capitalized(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// The run is over: the pane is the user's now. One that may have changed nothing waits <see cref="SettleTime"/> to be
    /// checked and cleaned up (and logged then); any other is logged with what its pane shows last.
    /// </summary>
    private void Finish(Live live, int? paneId, AutomationRunState state, string? message, bool mayClean)
    {
        var run = live.Record.LastRun;
        if (run is not null) run.Ended = host.Now.ToUnixTimeMilliseconds();
        string? output = paneId is { } id ? host.Output(id) : null;
        live.PaneId = null;
        if (paneId is { } pane) host.Adopt(pane, null);
        if (mayClean && paneId is { } p && run?.Branch is { } branch && host.WorktreeOf(p) is { } worktree)
        {
            live.Settle = new Settling(p, worktree, branch, host.Now, message, output, state);
            Save(live);
            return;
        }
        if (mayClean && paneId is { } q) Announce(live, q, state, message); // nothing to clean up: said as it is
        Save(live);
        if (run is not null) Log(live, run, output);
    }

    /// <summary>
    /// A finished run, <see cref="SettleTime"/> later: still finished and nothing changed, its tab closes and its worktree
    /// and branch go; changed something (or you took over), it stays and is announced as finished.
    /// </summary>
    private void Settle(Live live)
    {
        if (live.Settle is not { } s || live.Record.LastRun is not { } run) return;
        if (s.Check is null) { CheckQuiet(live, s); return; }
        if (s.Publish is not null)
        {
            if (s.Publish.IsCompleted) Published(live, s);
            return;
        }
        if (s.Removal is null) { CleanUp(live, s, s.Check); return; }
        if (!s.Removal.IsCompleted) return;
        string? error = s.Removal.IsCompletedSuccessfully ? s.Removal.Result : s.Removal.Exception?.GetBaseException().Message ?? "it was cancelled";
        run.Cleaned = error is null;
        run.Detail = error is null
            ? "nothing changed: its tab, worktree and branch were removed"
            : $"nothing changed; its tab closed, but {s.Worktree} stays: {error}";
        string cost = run.CostUsd is { } usd and > 0 ? Money(usd) : "";
        string body = string.Join(" · ", new[] { s.Message, cost }.Where(t => !string.IsNullOrEmpty(t)));
        host.Notify(0, $"Automation {live.Settings.Name}: nothing to do", body.Length > 0 ? body : "Nothing changed, so its tab and worktree are gone", urgent: false);
        live.Settle = null;
        Save(live);
        Log(live, run, s.Output);
    }

    /// <summary>on_change's result: the pull request (or the push) is said and kept on the run; a failure is said urgently. The tab stays.</summary>
    private void Published(Live live, Settling s)
    {
        live.Settle = null;
        if (live.Record.LastRun is not { } run) return;
        var result = s.Publish!.IsCompletedSuccessfully ? s.Publish.Result : new AutomationPublish(null, s.Publish.Exception?.GetBaseException().Message ?? "it was cancelled");
        string name = live.Settings.Name;
        if (result.Published is { } published)
        {
            run.Published = published;
            bool pr = AutomationText.IsPullRequest(published);
            run.Detail = pr ? $"opened a draft pull request: {published}" : $"pushed {s.Branch}";
            host.Notify(s.PaneId, pr ? $"Automation {name} opened a draft pull request" : $"Automation {name} pushed {s.Branch}",
                string.Join(" · ", new[] { s.Message, pr ? published : null }.Where(t => !string.IsNullOrEmpty(t))), urgent: false);
        }
        else
        {
            run.Detail = $"changed something, but on_change failed: {result.Error}";
            host.Notify(s.PaneId, $"Automation {name}: couldn't publish {s.Branch}", $"{result.Error}. Its tab is still open.", urgent: true);
        }
        Save(live);
        Log(live, run, s.Output);
    }

    /// <summary>
    /// The draft pull request (and commit) of on_change: the agent's last message as the title, the prompt in the body.
    /// What the agent's screen showed last goes in only with on_change_output: nobody has read those lines, and a pull
    /// request is public where the repository is.
    /// </summary>
    private (string Title, string Body) PullRequestText(Live live, Settling s)
    {
        var local = TimeZoneInfo.ConvertTime(host.Now, host.Zone);
        string message = (s.Message ?? "").ReplaceLineEndings(" ").Trim();
        string title = message.Length > 0 ? $"{live.Settings.Name}: {message}" : $"{live.Settings.Name}: run of {local:yyyy-MM-dd HH:mm}";
        if (title.Length > 72) title = title[..71] + "…";
        var body = new System.Text.StringBuilder();
        body.Append("Automation `").Append(live.Settings.Name).Append("` ran on ").Append(local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)).Append(".\n");
        if (live.Item is { } item) body.Append("\nFor ").Append(item.Url).Append('\n');
        body.Append("\n### Prompt\n\n").Append(live.Prompt ?? live.Settings.Prompt).Append('\n');
        if (live.Settings.OnChangeOutput && s.Output is { Length: > 0 } output)
        {
            var tail = output.Split('\n').TakeLast(30);
            string fence = new('`', 3);
            body.Append("\n### What the agent showed last\n\n").Append(fence).Append('\n')
                .Append(string.Join('\n', tail).Replace(fence, "` ` `", StringComparison.Ordinal)).Append('\n').Append(fence).Append('\n');
        }
        return (title, body.ToString());
    }

    /// <summary>Once <see cref="SettleTime"/> passed, asks git whether the run changed anything; a run you took over stays.</summary>
    private void CheckQuiet(Live live, Settling s)
    {
        if (host.Now - s.Since < SettleTime) return;
        if (TakenOver(s) is { } why) Keep(live, s, why);
        else s.Check = host.IsQuiet(s.Worktree, s.Branch);
    }

    /// <summary>git answered: a run that changed something stays, published when on_change says so; one that changed nothing goes with its tab and worktree.</summary>
    private void CleanUp(Live live, Settling s, Task<bool?> check)
    {
        if (!check.IsCompleted) return;
        bool? quiet = check.IsCompletedSuccessfully ? check.Result : null;
        if (quiet is null) Keep(live, s, "git couldn't tell whether it changed anything");
        else if (TakenOver(s) is { } why) Keep(live, s, why);
        else if (quiet == false) PublishOrKeep(live, s);
        else if (!live.Settings.CleanUp) Keep(live, s, null);
        else if (!host.ClosePane(s.PaneId)) Keep(live, s, "its tab is the window's last");
        else s.Removal = host.RemoveWorktree(live.Settings.Repo, s.Worktree, s.Branch);
    }

    private void PublishOrKeep(Live live, Settling s)
    {
        if (live.Settings.OnChange == AutomationOnChange.None) { Keep(live, s, null); return; }
        var (title, body) = PullRequestText(live, s);
        s.Publish = host.Publish(live.Settings, s.Worktree, s.Branch, title, body);
    }

    /// <summary>Why a finished run's pane is no longer just left: closed, or you started on it again; null while untouched.</summary>
    private string? TakenOver(Settling s) => host.Observe(s.PaneId) switch
    {
        null => "its tab was closed",
        { State: AgentState.Working or AgentState.Waiting } => "you took over",
        _ => null,
    };

    /// <summary>A finished run that stays: announced as finished (unless its tab is gone), logged with why it stayed.</summary>
    private void Keep(Live live, Settling s, string? why)
    {
        live.Settle = null;
        if (live.Record.LastRun is not { } run) return;
        if (why is not null) run.Detail = string.IsNullOrEmpty(run.Detail) ? $"kept: {why}" : $"{run.Detail} (kept: {why})";
        if (why != "its tab was closed") Announce(live, s.PaneId, s.State, s.Message);
        Save(live);
        Log(live, run, s.Output);
    }

    /// <summary>The run as a line of automation-runs.jsonl.</summary>
    private void Log(Live live, AutomationRun run, string? output)
    {
        var settings = live.Settings;
        host.Log(new AutomationLogEntry
        {
            Automation = settings.Name, Slot = run.Slot, Started = run.Started, Ended = run.Ended ?? host.Now.ToUnixTimeMilliseconds(),
            State = run.State, Detail = run.Detail, Reason = run.Reason, Agent = settings.Agent, Profile = settings.Profile, Branch = run.Branch,
            CostUsd = run.CostUsd, Waited = run.Waited, Cleaned = run.Cleaned, Prompt = run.State == AutomationRunState.Skipped ? null : live.Prompt ?? settings.Prompt,
            Output = string.IsNullOrWhiteSpace(output) ? null : output, Item = run.Item, Published = run.Published,
        });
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
        Finish(live, paneId, AutomationRunState.Failed, null, mayClean: false);
    }

    private void Launched(Live live, Task<AutomationLaunch> launching)
    {
        live.Launching = null;
        var result = launching.IsCompletedSuccessfully ? launching.Result : new AutomationLaunch(null, launching.Exception?.GetBaseException().Message ?? "the launch was cancelled");
        if (result.PaneId is { } paneId && result.Error is null)
        {
            live.PaneId = paneId;
            live.OpenedAt = host.Now;
            live.PendingPrompt = live.Settings.PromptInput == AutomationPromptInput.Type ? live.Prompt ?? live.Settings.Prompt : null;
            host.Adopt(paneId, live.Settings.Name);
            SetState(live, AutomationRunState.Working, null);
            return;
        }
        string error = result.Error ?? "the launch failed";
        SetState(live, AutomationRunState.Failed, error);
        host.Notify(0, $"Automation {live.Settings.Name} couldn't start", error, urgent: false);
        Finish(live, null, AutomationRunState.Failed, null, mayClean: false);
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
        return Run(live, now, now, out _, RunKind.Manual);
    }

    /// <summary>erikterm cli automation enable|disable: sets it until the config's enabled changes; false when there is no such automation.</summary>
    public bool SetEnabled(string name, bool enabled)
    {
        Sync();
        if (!_live.TryGetValue(name, out var live)) return false;
        if (IsEnabled(live) != enabled) Toggle(name);
        return true;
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
        else (live.Deferred, live.CatchUpSlot, live.CatchUpAt) = (null, null, null);
        live.Next = NextSlot(live.Settings, host.Now);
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
            string next = enabled ? NextText(live, now) : "disabled";
            lines.Add(new AutomationLine(live.Settings.Name, live.Settings.When, next, AutomationText.Last(last, now, host.Zone), missed, enabled, Busy(live)));
        }
        return lines;
    }

    /// <summary>Each automation for the Automations tab, as in <see cref="Lines"/>.</summary>
    public List<AutomationCard> Cards() =>
        Lines().Select(line => (Line: line, Live: _live[line.Name]))
            .Select(x => new AutomationCard(x.Live.Settings with { Enabled = x.Line.Enabled }, x.Line, Progress(x.Live))).ToList();

    private static AutomationProgress? Progress(Live live)
    {
        var run = live.Record.LastRun;
        if (live.Settle is { } settle) return new(AutomationDiagram.Work, "Finishing", false, run?.Started ?? 0, run?.CostUsd, settle.PaneId);
        if (live.Deferred is { Reason: LimitReason } waiting) return new(AutomationDiagram.Limit + AutomationDiagram.HeldSuffix, "Waiting", false, waiting.Since.ToUnixTimeMilliseconds(), null, null);
        if (run is not { InProgress: true } || !Running(live)) return null;
        string says = run.State switch
        {
            AutomationRunState.Starting => "Starting",
            AutomationRunState.Waiting => "Waits for you",
            _ => "Working",
        };
        return new(AutomationDiagram.Work, says, run.State == AutomationRunState.Waiting, run.Started, run.CostUsd, live.PaneId);
    }

    private string NextText(Live live, DateTimeOffset now)
    {
        if (live.Deferred is { } waiting) return $"waiting: {waiting.Why}";
        if (live.Next is null && live.Settings.Trigger != AutomationTrigger.None) return AutomationConfig.TriggerText(live.Settings.Trigger)!;
        return AutomationText.Next(live.Next, now, host.Zone);
    }

    /// <summary>Each automation with its last <paramref name="runs"/> runs, for Agent Usage.</summary>
    public List<AutomationSummary> Summaries(int runs)
    {
        Sync();
        return _live.Values.Select(l => new AutomationSummary(l.Settings.Name, l.Settings.When, l.Settings.Agent, l.Record.Recent(runs))).ToList();
    }

    // ---- Triggers --------------------------------------------------------------------------------

    /// <summary>
    /// trigger: every <see cref="PollEvery"/>, asks for the items; new ones queue a run each. The first look only notes
    /// what is there (no run for the items that were already waiting), and so does a look while it is disabled.
    /// </summary>
    private void Poll(Live live, DateTimeOffset now)
    {
        if (live.Settings.Trigger == AutomationTrigger.None) return;
        if (live.Polling is { IsCompleted: true } done)
        {
            live.Polling = null;
            if (done.IsCompletedSuccessfully && done.Result is { } items) Arrived(live, items);
        }
        if (live.Polling is not null || now < live.NextPoll) return;
        live.NextPoll = now + PollEvery;
        live.Polling = host.TriggerItems(live.Settings);
    }

    private void Arrived(Live live, List<AutomationItem> items)
    {
        var record = live.Record;
        bool first = record.Seen is null, enabled = IsEnabled(live);
        var queued = live.Queue.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        bool changed = first;
        record.Seen ??= [];
        foreach (var item in items)
        {
            if (record.Seen.Contains(item.Key) || queued.Contains(item.Key)) continue;
            if (first || !enabled) { record.MarkSeen(item.Key); changed = true; }
            else live.Queue.Enqueue(item);
        }
        if (changed) Save(live);
    }

    /// <summary>The oldest new item starts its run (noted as seen first, so it never runs twice).</summary>
    private void TakeItem(Live live, DateTimeOffset now)
    {
        if (!IsEnabled(live)) { live.Queue.Clear(); return; }
        var item = live.Queue.Dequeue();
        live.Record.MarkSeen(item.Key);
        Save(live);
        Start(live, now, now, RunKind.Trigger, item);
    }

    // ---- The digest ------------------------------------------------------------------------------

    /// <summary>automation_digest: once a day at that time (or as soon as erikterm runs after it), one notification for the runs since the day before.</summary>
    private void Digest(DateTimeOffset now)
    {
        if (host.Globals.Digest is not { } minutes) return;
        var local = TimeZoneInfo.ConvertTime(now, host.Zone);
        long day = local.Date.Ticks / TimeSpan.TicksPerDay;
        if (day == _digestDay || local.Hour * 60 + local.Minute < minutes) return;
        _digestDay = day;
        var at = new DateTimeOffset(local.Date.AddMinutes(minutes), local.Offset);
        if (!store.Claim(".digest", at.ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds())) return; // said today, here or in another erikterm
        var entries = host.LoggedSince(at.AddDays(-1).ToUnixTimeMilliseconds());
        if (entries.Count == 0) return;
        host.Notify(0, "Automations since yesterday", AutomationText.Digest(entries), urgent: false);
    }

    private static AutomationRun? Latest(AutomationRun? run, AutomationRun? skipped)
    {
        if (run is null) return skipped;
        if (skipped is null) return run;
        return skipped.Started > run.Started ? skipped : run;
    }
}
