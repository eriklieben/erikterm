using ErikTerm.App.Automations;
using ErikTerm.Config;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// Scheduled agent runs: when a run starts, what counts as missed, no overlap, the repository check, following the run's
/// pane into the notification bar, the palette's Run Now and Enable or Disable, and what the Agents list shows.
/// Nothing here starts an agent: the host is a fake, and the repository a temporary directory.
/// </summary>
public class AutomationRunnerTests
{
    private static readonly DateTimeOffset Monday0700 = new(2026, 12, 7, 7, 0, 0, TimeSpan.Zero);

    private sealed class FakeHost : IAutomationHost
    {
        public IReadOnlyList<AutomationSettings> Automations { get; set; } = [];
        public DateTimeOffset Now { get; set; } = Monday0700;
        public TimeZoneInfo Zone => TimeZoneInfo.Utc;
        public int ProcessId => 100;
        public readonly List<(AutomationSettings Automation, string Branch)> Launches = [];
        public readonly List<(int PaneId, string Title, string Body, bool Urgent)> Notices = [];
        public readonly Dictionary<int, AutomationPaneView> Panes = [];
        public readonly Dictionary<int, string?> Adopted = [];
        public readonly HashSet<int> Alive = [];
        public Func<Task<AutomationLaunch>> NextLaunch = () => Task.FromResult(new AutomationLaunch(7, null));

        public Task<AutomationLaunch> Launch(AutomationSettings automation, string branch)
        {
            Launches.Add((automation, branch));
            return NextLaunch();
        }

        public void Adopt(int paneId, string? automation) => Adopted[paneId] = automation;
        public AutomationPaneView? Observe(int paneId) => Panes.TryGetValue(paneId, out var view) ? view : null;
        public void Notify(int paneId, string title, string body, bool urgent) => Notices.Add((paneId, title, body, urgent));
        public readonly List<(int PaneId, string Prompt)> Typed = [];
        public string? TypeError;
        public string? TypePrompt(int paneId, string prompt)
        {
            if (TypeError is null) Typed.Add((paneId, prompt));
            return TypeError;
        }
        public bool IsProcessAlive(int pid) => Alive.Contains(pid);

        // Budgets, limits, cleanup and the log
        public UsageLimit? Limit;
        public double SpentThisMonth;
        public readonly List<int> Interrupted = [];
        public readonly Dictionary<int, string> Worktrees = [];
        public bool? Quiet = true;
        public string? RemoveError;
        public readonly List<int> Closed = [];
        public readonly List<(string Repo, string Worktree, string Branch)> Removed = [];
        public readonly List<AutomationLogEntry> Logged = [];
        public string Screen = "Nothing new in the last hour.";
        public UsageLimit? TightestLimit(string? configDir) => Limit;
        public double MonthCost(string automation) => SpentThisMonth;
        public string? Output(int paneId) => Panes.ContainsKey(paneId) ? Screen : null;
        public void Interrupt(int paneId) => Interrupted.Add(paneId);
        public string? WorktreeOf(int paneId) => Worktrees.GetValueOrDefault(paneId);
        public Task<bool?> IsQuiet(string worktree, string branch) => Task.FromResult(Quiet);
        public bool ClosePane(int paneId)
        {
            Closed.Add(paneId);
            Panes.Remove(paneId);
            return true;
        }
        public Task<string?> RemoveWorktree(string repo, string worktree, string branch)
        {
            Removed.Add((repo, worktree, branch));
            return Task.FromResult(RemoveError);
        }
        public void Log(AutomationLogEntry entry) => Logged.Add(entry);

        // Waiting, catch-up, triggers, on_change, the digest
        public AutomationGlobals Globals { get; set; } = new();
        public bool? Battery;
        public bool? OnBattery() => Battery;
        public List<AutomationItem>? Items = [];
        public int Polls;
        public Task<List<AutomationItem>?> TriggerItems(AutomationSettings automation)
        {
            Polls++;
            return Task.FromResult(Items is null ? null : new List<AutomationItem>(Items));
        }
        public AutomationPublish PublishResult = new("https://github.com/o/r/pull/9", null);
        public readonly List<(string Worktree, string Branch, string Title, string Body)> PublishedRuns = [];
        public Task<AutomationPublish> Publish(AutomationSettings automation, string worktree, string branch, string title, string body)
        {
            PublishedRuns.Add((worktree, branch, title, body));
            return Task.FromResult(PublishResult);
        }
        public string? PromptFileText = "From the file since {since}";
        public string? ReadPromptFile(AutomationSettings automation, out string? error)
        {
            error = PromptFileText is null ? $"prompt_file {automation.PromptFile} doesn't exist" : null;
            return PromptFileText;
        }
        public IReadOnlyList<AutomationLogEntry> LoggedSince(long sinceMs) => Logged.Where(e => e.Ended >= sinceMs).ToList();
    }

    /// <summary>A runner over a temporary state directory and a temporary git-looking repository.</summary>
    private sealed class Harness : IDisposable
    {
        public readonly FakeHost Host = new();
        public readonly string Dir = Directory.CreateTempSubdirectory("erikterm-automation-").FullName;
        public readonly string Repo;
        public readonly AutomationStore Store;
        public AutomationRunner Runner;
        private long _tick;

        /// <summary>How runs get their prompt; most tests follow the run, which is the same either way, so as arguments.</summary>
        public readonly AutomationPromptInput Input;

        public Harness(string schedule = "daily 07:30", bool enabled = true, AutomationPromptInput input = AutomationPromptInput.Argument)
        {
            Input = input;
            Repo = Path.Combine(Dir, "repo");
            Directory.CreateDirectory(Path.Combine(Repo, ".git"));
            Store = new AutomationStore(Path.Combine(Dir, "state", AutomationStore.FileName));
            Host.Automations = [Automation("deps", schedule, enabled)];
            Runner = new AutomationRunner(Host, Store);
        }

        public AutomationSettings Automation(string name, string schedule, bool enabled = true)
        {
            AutomationSchedule.TryParse(schedule, out var parsed, out _);
            return new AutomationSettings { Name = name, Schedule = parsed!, Repo = Repo, Agent = "claude", Prompt = "Update", Enabled = enabled, PromptInput = Input };
        }

        /// <summary>Moves the clock to <paramref name="at"/> and ticks.</summary>
        public void At(DateTimeOffset at)
        {
            Host.Now = at;
            Tick();
        }

        public void Tick()
        {
            _tick += 2000;
            Runner.Tick(_tick);
        }

        /// <summary>A new runner over the same state: erikterm started again.</summary>
        public void Restart() => Runner = new AutomationRunner(Host, Store);

        public AutomationRecord Record => Store.Load().Automations["deps"];

        public void Dispose() => Directory.Delete(Dir, recursive: true);
    }

    // ---- When it runs -------------------------------------------------------------------------------

    [Test]
    public async Task ARunStartsWhenItIsDue()
    {
        // Arrange
        using var h = new Harness();
        h.Host.Panes[7] = new AutomationPaneView(false, AgentState.None, null, null);
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));
        h.Tick();

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Host.Launches[0].Branch).IsEqualTo("auto/deps-2026-12-07");
        await Assert.That(h.Host.Adopted[7]).IsEqualTo("deps");
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Working);
        await Assert.That(h.Record.LastRun.Pid).IsEqualTo(100);
    }

    [Test]
    public async Task ACardSaysWhereTheRunIs()
    {
        // Arrange
        using var h = new Harness();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, 0.5, null);
        h.At(Monday0700);
        var before = h.Runner.Cards().Single();

        // Act
        h.At(Monday0700.AddMinutes(30));
        h.Tick();
        var working = h.Runner.Cards().Single().Run;
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Waiting, 0.5, null);
        h.Tick();
        var waiting = h.Runner.Cards().Single().Run;

        // Assert
        await Assert.That((before.Settings.Name, before.Run)).IsEqualTo(("deps", (AutomationProgress?)null));
        await Assert.That((working!.Step, working.Says, working.PaneId, working.NeedsYou)).IsEqualTo((AutomationDiagram.Work, "Working", (int?)7, false));
        await Assert.That((waiting!.Says, waiting.NeedsYou)).IsEqualTo(("Waits for you", true));
    }

    [Test]
    public async Task NothingStartsBeforeItIsDue()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(29));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
    }

    [Test]
    public async Task ATickWithinASecondDoesNothing()
    {
        // Arrange
        using var h = new Harness();
        h.Runner.Tick(1000);
        h.Host.Now = Monday0700.AddMinutes(31);

        // Act
        h.Runner.Tick(1500);

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
    }

    [Test]
    public async Task ASlotRunsOnce()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, null);

        // Act
        h.At(Monday0700.AddMinutes(31));
        h.At(Monday0700.AddMinutes(45));

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AMissedRunIsNotRunOnStartup()
    {
        // Arrange: seen on Monday, then erikterm was closed until Wednesday.
        using var h = new Harness();
        h.At(Monday0700);
        h.Restart();

        // Act
        h.At(Monday0700.AddDays(2).AddHours(3));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Missed).IsEqualTo(Monday0700.AddDays(2).AddMinutes(30).ToUnixTimeMilliseconds());
        var line = h.Runner.Lines().Single();
        await Assert.That(line.Missed).IsEqualTo("today 07:30");
        await Assert.That(line.Next).IsEqualTo("tomorrow 07:30");
    }

    [Test]
    public async Task TheFirstSightMissesNothing()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.At(Monday0700.AddHours(5));

        // Assert
        await Assert.That(h.Record.Missed).IsNull();
        await Assert.That(h.Runner.Lines().Single().Missed).IsEqualTo("");
    }

    [Test]
    public async Task ASlotFoundLateCountsAsMissed()
    {
        // Arrange: the computer slept through 07:30.
        using var h = new Harness();
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddHours(2));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Missed).IsEqualTo(Monday0700.AddMinutes(30).ToUnixTimeMilliseconds());
    }

    [Test]
    public async Task AMissedRunIsClearedByTheNextRun()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);
        h.At(Monday0700.AddHours(2));

        // Act
        h.At(Monday0700.AddDays(1).AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Runner.Lines().Single().Missed).IsEqualTo("");
    }

    [Test]
    public async Task ADisabledAutomationDoesntRunOrMiss()
    {
        // Arrange
        using var h = new Harness(enabled: false);
        h.At(Monday0700);
        h.Restart();

        // Act
        h.At(Monday0700.AddDays(1).AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Missed).IsNull();
        await Assert.That(h.Runner.Lines().Single().Next).IsEqualTo("disabled");
    }

    // ---- Never overlapping, and the repository --------------------------------------------------------

    [Test]
    public async Task ARunStillGoingSkipsTheNextSlot()
    {
        // Arrange
        using var h = new Harness("every 30m");
        h.At(Monday0700.AddMinutes(1));
        h.At(Monday0700.AddMinutes(30));
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Waiting, null, "Allow?");
        h.Tick();

        // Act
        h.At(Monday0700.AddMinutes(60));

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Host.Notices.Last().Title).IsEqualTo("Automation deps skipped");
        await Assert.That(h.Host.Notices.Last().Body).IsEqualTo("its previous run is still going");
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Waiting);
        await Assert.That(h.Record.Skipped!.Detail).IsEqualTo("its previous run is still going");
    }

    [Test]
    public async Task ARunInAnotherLiveErikTermIsntOverlapped()
    {
        // Arrange
        using var h = new Harness();
        h.Store.Save("deps", new AutomationRecord
        {
            Since = Monday0700.AddDays(-1).ToUnixTimeMilliseconds(),
            LastRun = new AutomationRun { Slot = 1, Started = 1, State = AutomationRunState.Working, Pid = 555 },
        });
        h.Host.Alive.Add(555);
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Skipped!.Detail).IsEqualTo("its previous run is still going");
    }

    [Test]
    public async Task ARunLeftByAGoneErikTermIsClosed()
    {
        // Arrange
        using var h = new Harness();
        h.Store.Save("deps", new AutomationRecord
        {
            Since = Monday0700.ToUnixTimeMilliseconds(),
            LastRun = new AutomationRun { Slot = Monday0700.ToUnixTimeMilliseconds(), Started = 1, State = AutomationRunState.Waiting, Pid = 555 },
        });

        // Act
        h.At(Monday0700.AddMinutes(1));
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AGoneRepositoryIsSkippedWithANotification()
    {
        // Arrange
        using var h = new Harness();
        Directory.Delete(h.Repo, recursive: true);
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Host.Notices.Single().Body).Contains("doesn't exist");
        await Assert.That(h.Runner.Lines().Single().Last).Contains("skipped");
    }

    [Test]
    public async Task ADirectoryWithoutGitIsSkipped()
    {
        // Arrange
        using var h = new Harness();
        Directory.Delete(Path.Combine(h.Repo, ".git"));
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Host.Notices.Single().Body).Contains("isn't a git repository");
    }

    [Test]
    public async Task ALinkedWorktreesGitFileCounts()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("erikterm-wt-").FullName;
        File.WriteAllText(Path.Combine(dir, ".git"), "gitdir: /elsewhere");

        // Act
        string? problem = AutomationRunner.RepoProblem(dir);
        Directory.Delete(dir, recursive: true);

        // Assert
        await Assert.That(problem).IsNull();
    }

    [Test]
    public async Task AnotherErikTermsClaimLeavesTheSlotToIt()
    {
        // Arrange
        using var h = new Harness();
        var slot = Monday0700.AddMinutes(30).ToUnixTimeMilliseconds();
        await Assert.That(h.Store.Claim("deps", slot, slot)).IsTrue();
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Host.Notices).IsEmpty();
    }

    // ---- Following the run --------------------------------------------------------------------------

    /// <summary>A run that started at 07:30 and whose pane (7) is open, its agent not seen yet.</summary>
    private static Harness Running()
    {
        var h = new Harness();
        h.Host.Panes[7] = new AutomationPaneView(false, AgentState.None, null, null);
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));
        h.Tick();
        return h;
    }

    [Test]
    public async Task WaitingIsAnUrgentNotificationFromThePane()
    {
        // Arrange
        using var h = Running();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, null, null);
        h.Tick();

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Waiting, 0.5, "Allow Bash?");
        h.Tick();

        // Assert
        var notice = h.Host.Notices.Single();
        await Assert.That(notice.PaneId).IsEqualTo(7);
        await Assert.That(notice.Title).IsEqualTo("Automation deps: claude is waiting");
        await Assert.That(notice.Body).IsEqualTo("Allow Bash? · $0.50");
        await Assert.That(notice.Urgent).IsTrue();
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Waiting);
    }

    [Test]
    public async Task FinishingIsReportedWithItsCost()
    {
        // Arrange
        using var h = Running();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, 0.25, null);
        h.Tick();

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, 1.2, null);
        h.Tick();

        // Assert
        await Assert.That(h.Host.Notices.Single().Title).IsEqualTo("Automation deps: claude finished");
        await Assert.That(h.Host.Notices.Single().Body).IsEqualTo("$1.20");
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Done);
        await Assert.That(h.Record.LastRun.CostUsd).IsEqualTo(1.2);
        await Assert.That(h.Host.Adopted[7]).IsNull(); // the pane is the user's again
        await Assert.That(h.Runner.Lines().Single().Last).IsEqualTo("today 07:30 · done · $1.20");
    }

    [Test]
    public async Task IdleCountsAsFinishedOnlyAfterWork()
    {
        // Arrange
        using var h = Running();

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null);
        h.Tick();
        var before = h.Record.LastRun!.State;
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, null, null);
        h.Tick();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null);
        h.Tick();

        // Assert
        await Assert.That(before).IsEqualTo(AutomationRunState.Working);
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Done);
    }

    [Test]
    public async Task AnAgentThatLeftThePaneExited()
    {
        // Arrange
        using var h = Running();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, null, null);
        h.Tick();

        // Act
        h.Host.Panes[7] = new AutomationPaneView(false, AgentState.None, null, null);
        h.Tick();

        // Assert
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Exited);
        await Assert.That(h.Host.Notices.Single().Title).IsEqualTo("Automation deps: claude exited");
    }

    [Test]
    public async Task AnAgentErikTermDoesntKnowExitsWhenTheShellTakesOver()
    {
        // Arrange
        using var h = Running();

        // Act
        h.Host.Panes[7] = new AutomationPaneView(false, AgentState.None, null, null, LaunchOver: true);
        h.Tick();

        // Assert
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Exited);
        await Assert.That(h.Runner.RunNow("deps")).IsNull(); // not running any more
    }

    [Test]
    public async Task APaneWithoutAnAgentYetKeepsRunning()
    {
        // Arrange
        using var h = Running();

        // Act
        h.Host.Panes[7] = new AutomationPaneView(false, AgentState.None, null, null);
        h.Tick();

        // Assert
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Working);
        await Assert.That(h.Runner.Lines().Single().Running).IsTrue();
    }

    [Test]
    public async Task AClosedTabEndsTheRun()
    {
        // Arrange
        using var h = Running();

        // Act
        h.Host.Panes.Remove(7);
        h.Tick();

        // Assert
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Closed);
        await Assert.That(h.Runner.Lines().Single().Last).Contains("closed (its tab was closed)");
    }

    [Test]
    public async Task AFailedLaunchIsReported()
    {
        // Arrange
        using var h = new Harness();
        h.Host.NextLaunch = () => Task.FromResult(new AutomationLaunch(null, "claude isn't on PATH"));
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));
        h.Tick();

        // Assert
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Failed);
        await Assert.That(h.Host.Notices.Single().Title).IsEqualTo("Automation deps couldn't start");
        await Assert.That(h.Host.Notices.Single().Body).IsEqualTo("claude isn't on PATH");
    }

    [Test]
    public async Task ALaunchThatThrowsIsAFailure()
    {
        // Arrange
        using var h = new Harness();
        h.Host.NextLaunch = () => Task.FromException<AutomationLaunch>(new InvalidOperationException("boom"));
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));
        h.Tick();

        // Assert
        await Assert.That(h.Record.LastRun!.State).IsEqualTo(AutomationRunState.Failed);
        await Assert.That(h.Record.LastRun.Detail).IsEqualTo("boom");
    }

    [Test]
    public async Task ALaunchStillGoingShowsAsRunning()
    {
        // Arrange
        using var h = new Harness();
        var pending = new TaskCompletionSource<AutomationLaunch>();
        h.Host.NextLaunch = () => pending.Task;
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        var line = h.Runner.Lines().Single();
        await Assert.That(line.Running).IsTrue();
        await Assert.That(line.Last).Contains("starting");
    }

    // ---- The palette --------------------------------------------------------------------------------

    [Test]
    public async Task RunNowStartsADisabledOne()
    {
        // Arrange
        using var h = new Harness(enabled: false);
        h.At(Monday0700);

        // Act
        string? problem = h.Runner.RunNow("deps");

        // Assert
        await Assert.That(problem).IsNull();
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task RunNowSaysWhyNot()
    {
        // Arrange
        using var h = Running();

        // Act
        string? busy = h.Runner.RunNow("deps");
        string? unknown = h.Runner.RunNow("nope");

        // Assert
        await Assert.That(busy).IsEqualTo("its previous run is still going");
        await Assert.That(unknown).IsEqualTo("There is no automation nope");
    }

    [Test]
    public async Task ToggleTurnsItOffAndOn()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);

        // Act
        bool off = h.Runner.Toggle("deps");
        h.At(Monday0700.AddMinutes(30));
        bool on = h.Runner.Toggle("deps");

        // Assert
        await Assert.That(off).IsFalse();
        await Assert.That(on).IsTrue();
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Runner.IsEnabled("deps")).IsTrue();
        await Assert.That(h.Runner.Toggle("nope")).IsFalse();
    }

    [Test]
    public async Task AToggleHoldsAcrossARestart()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);
        h.Runner.Toggle("deps");
        h.Restart();

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Runner.IsEnabled("deps")).IsFalse();
    }

    [Test]
    public async Task ChangingEnabledInTheConfigEndsTheToggle()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);
        h.Runner.Toggle("deps"); // off

        // Act: the config now says enabled = false itself, then true again.
        h.Host.Automations = [h.Automation("deps", "daily 07:30", enabled: false)];
        h.Tick();
        h.Host.Automations = [h.Automation("deps", "daily 07:30", enabled: true)];
        h.Tick();
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Runner.IsEnabled("deps")).IsTrue();
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ANewScheduleCountsFromNow()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);

        // Act
        h.Host.Automations = [h.Automation("deps", "daily 06:00")];
        h.At(Monday0700.AddMinutes(1));

        // Assert
        await Assert.That(h.Runner.Lines().Single().Next).IsEqualTo("tomorrow 06:00");
        await Assert.That(h.Runner.Lines().Single().Missed).IsEqualTo("");
    }

    [Test]
    public async Task ARemovedAutomationLeavesTheList()
    {
        // Arrange
        using var h = new Harness();
        h.At(Monday0700);

        // Act
        h.Host.Automations = [h.Automation("other", "every 2h")];
        var names = h.Runner.Names();

        // Assert
        await Assert.That(names).IsEquivalentTo(["other"]);
    }

    // ---- The Agents list's words --------------------------------------------------------------------

    [Test]
    [Arguments(0, "today 07:30")]
    [Arguments(1, "tomorrow 07:30")]
    [Arguments(-1, "yesterday 07:30")]
    [Arguments(3, "Thu 07:30")]
    [Arguments(-3, "Fri 07:30")]
    [Arguments(10, "17 Dec 07:30")]
    public async Task TimesAreSaidNearNow(int days, string expected)
    {
        // Arrange
        var at = Monday0700.AddMinutes(30).AddDays(days);

        // Act
        string text = AutomationText.When(at, Monday0700, TimeZoneInfo.Utc);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task NoNextRunIsNever()
    {
        // Act
        string text = AutomationText.Next(null, Monday0700, TimeZoneInfo.Utc);

        // Assert
        await Assert.That(text).IsEqualTo("never");
    }

    [Test]
    [Arguments(0, "starting")]
    [Arguments(1, "running")]
    [Arguments(2, "waiting for you")]
    [Arguments(3, "done")]
    [Arguments(4, "agent exited")]
    [Arguments(5, "closed")]
    [Arguments(6, "failed")]
    [Arguments(7, "skipped")]
    public async Task EachStateHasItsWord(int state, string expected)
    {
        // Act
        string text = AutomationText.State((AutomationRunState)state);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task ANeverRunAutomationSaysSo()
    {
        // Arrange
        using var h = new Harness();

        // Act
        h.At(Monday0700);

        // Assert
        var line = h.Runner.Lines().Single();
        await Assert.That(line.Last).IsEqualTo("never run");
        await Assert.That(line.Schedule).IsEqualTo("daily 07:30");
        await Assert.That(line.Enabled).IsTrue();
        await Assert.That(line.Running).IsFalse();
    }

    // ---- The store ------------------------------------------------------------------------------------

    [Test]
    public async Task TheStoreKeepsOtherAutomationsWhenSaving()
    {
        // Arrange
        using var h = new Harness();
        h.Store.Save("a", new AutomationRecord { Since = 1 });

        // Act
        h.Store.Save("b", new AutomationRecord { Since = 2 });

        // Assert
        var file = h.Store.Load();
        await Assert.That(file.Automations["a"].Since).IsEqualTo(1);
        await Assert.That(file.Automations["b"].Since).IsEqualTo(2);
    }

    [Test]
    public async Task AMalformedStoreReadsAsEmpty()
    {
        // Arrange
        using var h = new Harness();
        Directory.CreateDirectory(Path.GetDirectoryName(h.Store.Path)!);
        File.WriteAllText(h.Store.Path, "{ not json");

        // Act
        var file = h.Store.Load();

        // Assert
        await Assert.That(file.Automations).IsEmpty();
    }

    [Test]
    public async Task ASlotIsClaimedOnce()
    {
        // Arrange
        using var h = new Harness();

        // Act
        bool first = h.Store.Claim("deps", 42, 42);
        bool second = h.Store.Claim("deps", 42, 42);
        bool other = h.Store.Claim("deps", 43, 43);

        // Assert
        await Assert.That(first).IsTrue();
        await Assert.That(second).IsFalse();
        await Assert.That(other).IsTrue();
    }

    [Test]
    public async Task TheDefaultPathIsNextToThePreferences()
    {
        // Act
        string path = AutomationStore.DefaultPath();

        // Assert
        await Assert.That(Path.GetFileName(path)).IsEqualTo("automations.json");
        await Assert.That(Path.GetDirectoryName(path)).IsEqualTo(Path.GetDirectoryName(App.Notifications.PreferencesStore.DefaultPath()));
    }

    [Test]
    public async Task TheLatestMissedSlotIsFound()
    {
        // Arrange
        AutomationSchedule.TryParse("daily 07:30", out var schedule, out _);

        // Act
        var missed = AutomationRunner.LatestMissed(schedule!, Monday0700.AddDays(-3).ToUnixTimeMilliseconds(), Monday0700, TimeZoneInfo.Utc);
        var none = AutomationRunner.LatestMissed(schedule!, Monday0700.AddMinutes(-10).ToUnixTimeMilliseconds(), Monday0700, TimeZoneInfo.Utc);

        // Assert
        await Assert.That(missed).IsEqualTo(Monday0700.AddDays(-1).AddMinutes(30));
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task TheRequestIsABackgroundTabOnAUniqueBranch()
    {
        // Arrange
        AutomationSchedule.TryParse("daily 07:30", out var schedule, out _);
        var automation = new AutomationSettings { Name = "deps", Schedule = schedule!, Repo = "/r", Agent = "claude", Prompt = "Go", Model = "opus", Effort = "high",
            PromptInput = AutomationPromptInput.Argument };

        // Act
        var r = AppAutomationHost.Request(automation, "auto/deps-2026-12-07");

        // Assert
        await Assert.That(r.Command).IsEqualTo("new-worktree");
        await Assert.That(r.Cwd).IsEqualTo("/r");
        await Assert.That(r.Agent).IsEqualTo("claude");
        await Assert.That(r.Prompt).IsEqualTo("Go");
        await Assert.That(r.Model).IsEqualTo("opus");
        await Assert.That(r.Effort).IsEqualTo("high");
        await Assert.That(r.Branch).IsEqualTo("auto/deps-2026-12-07");
        await Assert.That(r.UniqueBranch).IsTrue();
        await Assert.That(r.Placement).IsEqualTo("tab");
        await Assert.That(r.NoFocus).IsTrue();
    }

    [Test]
    public async Task ALaterReplyBecomesThePane()
    {
        // Arrange
        var later = new TaskCompletionSource<App.Ipc.IpcResponse>();
        var launch = AppAutomationHost.Outcome(new App.Ipc.IpcResponse { Ok = true, Later = later });

        // Act
        later.SetResult(new App.Ipc.IpcResponse { Ok = true, PaneId = 12 });
        var result = await launch;
        var failed = await AppAutomationHost.Outcome(App.Ipc.IpcResponse.Failure("not a repository"));

        // Assert
        await Assert.That(result).IsEqualTo(new AutomationLaunch(12, null));
        await Assert.That(failed).IsEqualTo(new AutomationLaunch(null, "not a repository"));
    }

    // ---- prompt_input = "type" ------------------------------------------------------------------

    [Test]
    public async Task A_typed_prompt_starts_the_agent_without_one()
    {
        // Arrange
        AutomationSchedule.TryParse("daily 07:30", out var schedule, out _);
        var automation = new AutomationSettings { Name = "deps", Schedule = schedule!, Repo = "/r", Agent = "copilot", Prompt = "Go" };

        // Act
        var r = AppAutomationHost.Request(automation, "auto/deps-2026-12-07");

        // Assert: type is the default
        await Assert.That(automation.PromptInput).IsEqualTo(AutomationPromptInput.Type);
        await Assert.That(r.Prompt).IsNull();
        await Assert.That(r.Agent).IsEqualTo("copilot");
    }

    [Test]
    public async Task The_prompt_is_typed_once_the_agent_is_ready_and_not_before()
    {
        // Arrange
        using var h = new Harness(input: AutomationPromptInput.Type);
        h.At(Monday0700);
        h.Host.Panes[7] = new AutomationPaneView(false, AgentState.None, null, null); // starting up
        h.At(Monday0700.AddMinutes(30));
        h.Tick(); // the launch came back: pane 7

        // Act: idle at its prompt but not still yet, then ready
        h.Tick();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, null); // must not end the run before the prompt
        h.Tick();
        var before = h.Host.Typed.Count;
        var stateBefore = h.Store.Load().Automations["deps"].LastRun!.State;
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null, ReadyForPrompt: true);
        h.Tick();
        h.Tick();

        // Assert
        await Assert.That(before).IsEqualTo(0);
        await Assert.That(stateBefore).IsEqualTo(AutomationRunState.Working);
        await Assert.That(h.Host.Typed).IsEquivalentTo(new[] { (7, "Update") });
    }

    [Test]
    public async Task A_question_first_waits_for_you_then_the_prompt_goes_in()
    {
        // Arrange
        using var h = new Harness(input: AutomationPromptInput.Type);
        h.At(Monday0700);
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Waiting, null, "Trust this folder?");
        h.At(Monday0700.AddMinutes(30));

        // Act: it asks whether to trust the folder; long after, you answer
        h.Tick();
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.ReadyTimeout + TimeSpan.FromMinutes(1));
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null, ReadyForPrompt: true);
        h.Tick();
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null);
        h.Tick();

        // Assert: told it waits, typed after, and an idle agent then isn't "finished" until it worked on the prompt
        await Assert.That(h.Host.Notices.Any(n => n.Title == "Automation deps: claude is waiting")).IsTrue();
        await Assert.That(h.Host.Typed.Count).IsEqualTo(1);
        await Assert.That(h.Host.Notices.Any(n => n.Title.EndsWith("finished", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task The_time_a_question_waits_for_you_does_not_count_toward_the_timeout()
    {
        // Arrange: it asks right away, and you answer long after the timeout
        using var h = new Harness(input: AutomationPromptInput.Type);
        h.At(Monday0700);
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Waiting, null, "Trust this folder?");
        h.At(Monday0700.AddMinutes(30));
        h.Tick();
        h.At(Monday0700.AddMinutes(45));

        // Act: answered; its screen is still settling a moment later
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null);
        h.At(Monday0700.AddMinutes(45).AddSeconds(2));

        // Assert: still waiting to type, not given up
        await Assert.That(h.Store.Load().Automations["deps"].LastRun!.State).IsNotEqualTo(AutomationRunState.Failed);
        await Assert.That(h.Host.Notices.Any(n => n.Title.EndsWith("prompt not sent", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task An_agent_that_never_gets_ready_gives_the_run_up_and_says_so()
    {
        // Arrange
        using var h = new Harness(input: AutomationPromptInput.Type);
        h.At(Monday0700);
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Idle, null, null);
        h.At(Monday0700.AddMinutes(30));
        h.Tick();

        // Act
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.ReadyTimeout + TimeSpan.FromSeconds(5));

        // Assert
        var run = h.Store.Load().Automations["deps"].LastRun!;
        await Assert.That(run.State).IsEqualTo(AutomationRunState.Failed);
        await Assert.That(run.Detail).IsEqualTo("the agent didn't show its input box");
        await Assert.That(h.Host.Notices[^1].Title).IsEqualTo("Automation deps: prompt not sent");
        await Assert.That(h.Host.Adopted[7]).IsNull();
        await Assert.That(h.Host.Typed).IsEmpty();
    }

    [Test]
    [Arguments(AgentState.Idle, AgentState.Idle, true, 2000L, true)]      // Claude at its input box, screen still
    [Arguments(AgentState.Idle, AgentState.None, true, 2000L, false)]     // Claude, but its box isn't on screen yet
    [Arguments(AgentState.Idle, AgentState.None, false, 2000L, true)]     // Copilot: only the quiet to go by
    [Arguments(AgentState.Idle, AgentState.Idle, true, 500L, false)]      // still drawing
    [Arguments(AgentState.Working, AgentState.Working, true, 5000L, false)]
    [Arguments(AgentState.Waiting, AgentState.Waiting, true, 5000L, false)] // "Do you trust the files in this folder?"
    [Arguments(AgentState.Done, AgentState.Idle, true, 2000L, true)]      // at its box after a question was answered
    public async Task An_agent_is_ready_for_its_prompt_only_when_idle_at_its_input_box(AgentState state, AgentState onScreen, bool screenKnowsIdle, long quietMs, bool ready)
    {
        // Act
        bool result = ErikTerm.App.Integrations.AgentSend.ReadyForPrompt(state, AgentSource.Heuristic, onScreen, screenKnowsIdle, quietMs, 1500);

        // Assert
        await Assert.That(result).IsEqualTo(ready);
    }

    // ---- skip_above, budgets, cleanup and the log -----------------------------------------------

    /// <summary>A harness whose automation is changed by <paramref name="change"/>, with the run's pane (7) idle at first.</summary>
    private static Harness With(Func<AutomationSettings, AutomationSettings> change)
    {
        var h = new Harness();
        h.Host.Automations = [change(h.Automation("deps", "daily 07:30"))];
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, null, null);
        return h;
    }

    [Test]
    public async Task A_run_is_skipped_while_a_usage_window_is_over_skip_above_and_said_once()
    {
        // Arrange
        using var h = With(a => a with { SkipAbove = 80 });
        h.Host.Limit = new UsageLimit("five_hour", 86, 0);
        h.At(Monday0700);

        // Act: two days in a row
        h.At(Monday0700.AddMinutes(30));
        h.At(Monday0700.AddDays(1).AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Skipped!.Reason).IsEqualTo("limit");
        await Assert.That(h.Record.Skipped.Detail).IsEqualTo("the 5-hour limit is at 86% (skip_above = 80)");
        await Assert.That(h.Host.Notices.Count(n => n.Title == "Automation deps skipped")).IsEqualTo(1);
        await Assert.That(h.Host.Logged.Count(e => e.State == AutomationRunState.Skipped)).IsEqualTo(2);
    }

    [Test]
    public async Task A_run_is_skipped_once_the_months_budget_is_spent()
    {
        // Arrange
        using var h = With(a => a with { MaxCostMonth = 30 });
        h.Host.SpentThisMonth = 30.40;
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Skipped!.Detail).IsEqualTo("this month's cost $30 reached max_cost_month $30");
    }

    [Test]
    public async Task A_run_over_max_cost_is_stopped_and_its_tab_kept()
    {
        // Arrange
        using var h = With(a => a with { MaxCost = 2 });
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, 2.10, null);
        h.Tick();

        // Assert
        var run = h.Record.LastRun!;
        await Assert.That(h.Host.Interrupted).IsEquivalentTo(new[] { 7 });
        await Assert.That(run.State).IsEqualTo(AutomationRunState.Failed);
        await Assert.That(run.Detail).IsEqualTo("stopped: it cost $2.10, over max_cost $2.00");
        await Assert.That(h.Host.Notices[^1]).IsEqualTo((7, "Automation deps stopped", "It cost $2.10, over max_cost $2.00. Its tab is still open.", true));
        await Assert.That(h.Host.Closed).IsEmpty();
        await Assert.That(h.Host.Logged[^1].Reason).IsEqualTo("budget");
    }

    [Test]
    public async Task A_run_that_changed_nothing_is_cleaned_up_after_a_moment()
    {
        // Arrange
        using var h = With(a => a);
        h.Host.Worktrees[7] = "/wt/deps";
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));

        // Act: it finishes; nothing happens at once, then the check, the close and the removal
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, 0.12, "No new exceptions");
        h.Tick();
        var noticesRightAway = h.Host.Notices.Count;
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.SettleTime + TimeSpan.FromSeconds(1));
        h.Tick();
        h.Tick();

        // Assert
        var run = h.Record.LastRun!;
        await Assert.That(noticesRightAway).IsEqualTo(0);
        await Assert.That(h.Host.Closed).IsEquivalentTo(new[] { 7 });
        await Assert.That(h.Host.Removed).IsEquivalentTo(new[] { (h.Repo, "/wt/deps", run.Branch!) });
        await Assert.That(run.Cleaned).IsTrue();
        await Assert.That(h.Host.Notices[^1]).IsEqualTo((0, "Automation deps: nothing to do", "No new exceptions · $0.12", false));
        var logged = h.Host.Logged[^1];
        await Assert.That(logged.Cleaned).IsTrue();
        await Assert.That(logged.Output).IsEqualTo("Nothing new in the last hour.");
        await Assert.That(logged.Prompt).IsEqualTo("Update");
    }

    [Test]
    public async Task A_run_that_changed_something_stays_and_is_announced()
    {
        // Arrange
        using var h = With(a => a);
        h.Host.Worktrees[7] = "/wt/deps";
        h.Host.Quiet = false;
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, "Opened a draft PR");
        h.Tick();
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.SettleTime + TimeSpan.FromSeconds(1));
        h.Tick();

        // Assert
        await Assert.That(h.Host.Closed).IsEmpty();
        await Assert.That(h.Host.Notices[^1].Title).IsEqualTo("Automation deps: claude finished");
        await Assert.That(h.Host.Logged[^1].Cleaned).IsNull();
    }

    [Test]
    public async Task Typing_in_a_finished_run_keeps_it()
    {
        // Arrange
        using var h = With(a => a);
        h.Host.Worktrees[7] = "/wt/deps";
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, null);
        h.Tick();

        // Act: you ask it something more before the check
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, null, null);
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.SettleTime + TimeSpan.FromSeconds(1));

        // Assert
        await Assert.That(h.Host.Closed).IsEmpty();
        await Assert.That(h.Record.LastRun!.Detail).EndsWith("kept: you took over");
    }

    [Test]
    public async Task Without_cleanup_a_finished_run_is_announced_and_logged_at_once()
    {
        // Arrange
        using var h = With(a => a with { CleanUp = false });
        h.Host.Worktrees[7] = "/wt/deps";
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, null);
        h.Tick();

        // Assert
        await Assert.That(h.Host.Notices[^1].Title).IsEqualTo("Automation deps: claude finished");
        await Assert.That(h.Host.Logged.Count).IsEqualTo(1);
        await Assert.That(h.Host.Logged[0].State).IsEqualTo(AutomationRunState.Done);
    }

    [Test]
    public async Task A_profile_starts_the_agent_with_its_config_folder()
    {
        // Arrange
        AutomationSchedule.TryParse("daily 07:30", out var schedule, out _);
        var automation = new AutomationSettings { Name = "deps", Schedule = schedule!, Repo = "/r", Agent = "claude", Prompt = "Go", Profile = "/home/u/.claude-work" };
        var claude = new ErikTerm.Ui.WorktreeAgent("claude", "Claude Code", "claude", ["--verbose"], []);
        var copilot = new ErikTerm.Ui.WorktreeAgent("copilot", "GitHub Copilot CLI", "copilot", [], []);
        var aider = new ErikTerm.Ui.WorktreeAgent("aider", "Aider", "aider", [], []);

        // Act
        var r = AppAutomationHost.Request(automation, "auto/deps");
        var env = new Dictionary<string, string> { [ErikTerm.App.Worktrees.WindowWorktrees<ErikTerm.App.Panes.Pane>.ProfileVariable(claude)!] = r.AgentProfileDir! };
        var argv = ErikTerm.App.Worktrees.WindowWorktrees<ErikTerm.App.Panes.Pane>.WithEnvironment(["claude", "--verbose"], env, null, out var error);
        var onWindows = ErikTerm.App.Worktrees.WindowWorktrees<ErikTerm.App.Panes.Pane>.WithEnvironment(["claude"], env, @"C:\erikterm\erikterm.exe", out var windowsError);

        // Assert
        await Assert.That(r.AgentProfileDir).IsEqualTo("/home/u/.claude-work");
        await Assert.That(argv).IsEquivalentTo(new[] { "env", "CLAUDE_CONFIG_DIR=/home/u/.claude-work", "claude", "--verbose" });
        await Assert.That(error).IsNull();
        await Assert.That(onWindows).IsEquivalentTo(new[] { @"C:\erikterm\erikterm.exe", "cli", "with-env", "CLAUDE_CONFIG_DIR=/home/u/.claude-work", "--", "claude" });
        await Assert.That(windowsError).IsNull();
        await Assert.That(ErikTerm.App.Worktrees.WindowWorktrees<ErikTerm.App.Panes.Pane>.ProfileVariable(copilot)).IsEqualTo("COPILOT_HOME");
        await Assert.That(ErikTerm.App.Worktrees.WindowWorktrees<ErikTerm.App.Panes.Pane>.ProfileVariable(aider)).IsNull();
    }

    // ---- when_over, catch_up, prompt variables, on_change, triggers, global limits, digest ----

    [Test]
    public async Task With_when_over_wait_a_run_waits_for_the_limit_and_then_runs()
    {
        // Arrange
        using var h = With(a => a with { SkipAbove = 80, WhenOver = AutomationWhenOver.Wait });
        h.Host.Limit = new UsageLimit("five_hour", 91, 0);
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));
        var launchesWhileOver = h.Host.Launches.Count;
        var line = h.Runner.Lines().Single();

        // Act: the window resets
        h.Host.Limit = null;
        h.At(Monday0700.AddMinutes(95));

        // Assert
        await Assert.That(launchesWhileOver).IsEqualTo(0);
        await Assert.That(line.Next).IsEqualTo("waiting: the 5-hour limit is at 91% (skip_above = 80)");
        await Assert.That(h.Host.Notices.Single().Title).IsEqualTo("Automation deps waits");
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Record.LastRun!.Slot).IsEqualTo(Monday0700.AddMinutes(30).ToUnixTimeMilliseconds());
        await Assert.That(h.Record.Skipped).IsNull();
    }

    [Test]
    public async Task With_catch_up_a_slot_missed_while_erikterm_was_closed_runs_once_shortly_after_it_starts()
    {
        // Arrange: seen at 07:00, then erikterm closed until 10:00 (07:30 missed)
        using var h = With(a => a with { CatchUp = true, Schedule = Every("every 30m") });
        h.At(Monday0700);
        h.Restart();

        // Act
        h.At(Monday0700.AddHours(3));
        int launchesAtStart = h.Host.Launches.Count;
        h.At(Monday0700.AddHours(3) + AutomationRunner.CatchUpDelay);

        // Assert: one run, for the latest missed slot
        await Assert.That(launchesAtStart).IsEqualTo(0);
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Record.LastRun!.Slot).IsEqualTo(Monday0700.AddMinutes(150).ToUnixTimeMilliseconds());
    }

    [Test]
    public async Task With_catch_up_a_slot_missed_while_the_computer_slept_runs_once_after_waking()
    {
        // Arrange
        using var h = With(a => a with { CatchUp = true });
        h.At(Monday0700);

        // Act: the clock jumps past 07:30 (asleep), then the catch-up delay passes
        h.At(Monday0700.AddHours(2));
        h.At(Monday0700.AddHours(2) + AutomationRunner.CatchUpDelay);

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Record.LastRun!.Slot).IsEqualTo(Monday0700.AddMinutes(30).ToUnixTimeMilliseconds());
    }

    [Test]
    public async Task The_prompts_variables_are_filled_in_and_other_braces_kept()
    {
        // Arrange
        using var h = With(a => a with { Prompt = "Errors since {since} ({last_result}) on {branch}, keep {braces}" });
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        string prompt = h.Host.Launches.Single().Automation.Prompt;
        await Assert.That(prompt).IsEqualTo($"Errors since 2026-12-06T07:30:00+00:00 (none) on {h.Record.LastRun!.Branch}, keep {{braces}}");
    }

    [Test]
    public async Task With_on_change_a_run_that_changed_something_opens_a_draft_pull_request()
    {
        // Arrange
        using var h = With(a => a with { OnChange = AutomationOnChange.DraftPr, CleanUp = false });
        h.Host.Worktrees[7] = "/wt/deps";
        h.Host.Quiet = false;
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));

        // Act
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, "Bumped 3 packages");
        h.Tick();
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.SettleTime + TimeSpan.FromSeconds(1));
        h.Tick();
        h.Tick();

        // Assert
        var published = h.Host.PublishedRuns.Single();
        await Assert.That(published.Title).IsEqualTo("deps: Bumped 3 packages");
        await Assert.That(published.Body).Contains("### Prompt").And.Contains("Update");
        await Assert.That(h.Record.LastRun!.Published).IsEqualTo("https://github.com/o/r/pull/9");
        await Assert.That(h.Host.Notices[^1].Title).IsEqualTo("Automation deps opened a draft pull request");
        await Assert.That(h.Host.Closed).IsEmpty();
        await Assert.That(h.Host.Logged[^1].Published).IsEqualTo("https://github.com/o/r/pull/9");
    }

    [Test]
    public async Task A_trigger_runs_for_each_new_item_but_not_for_those_already_there()
    {
        // Arrange
        using var h = With(a => a with { Schedule = null, Trigger = AutomationTrigger.ReviewRequested, Prompt = "Review {item_url}" });
        var old = new AutomationItem("o/r#1", "https://github.com/o/r/pull/1", "Old", 1, "o/r");
        var fresh = new AutomationItem("o/r#2", "https://github.com/o/r/pull/2", "New", 2, "o/r");
        h.Host.Items = [old];
        h.At(Monday0700);
        h.Tick();

        // Act: a new review request three minutes later
        h.Host.Items = [old, fresh];
        h.At(Monday0700 + AutomationRunner.PollEvery);
        h.Tick();

        // Assert
        var launch = h.Host.Launches.Single();
        await Assert.That(launch.Automation.Prompt).IsEqualTo("Review https://github.com/o/r/pull/2");
        await Assert.That(h.Record.LastRun!.Item).IsEqualTo("https://github.com/o/r/pull/2");
        await Assert.That(h.Record.Seen!).IsEquivalentTo(new[] { "o/r#1", "o/r#2" });
        await Assert.That(h.Runner.Lines().Single().Schedule).IsEqualTo("on review requests");
    }

    private static readonly long MondayAsDay = Monday0700.Date.Ticks / TimeSpan.TicksPerDay;

    private static Harness Triggered(int limit, long countedDay, int counted)
    {
        var h = With(a => a with { Schedule = null, Trigger = AutomationTrigger.ReviewRequested, Prompt = "Review {item_url}", MaxTriggeredDay = limit });
        h.Store.Save("deps", new AutomationRecord { Since = 1, Seen = ["o/r#1"], TriggeredDay = countedDay, TriggeredRuns = counted });
        h.Host.Items = [new AutomationItem("o/r#2", "https://github.com/o/r/pull/2", "New", 2, "o/r")];
        return h;
    }

    [Test]
    public async Task A_trigger_stops_starting_runs_once_the_day_s_limit_is_reached()
    {
        // Arrange: two triggered runs today already, with a limit of two
        using var h = Triggered(limit: 2, MondayAsDay, counted: 2);

        // Act: a third item arrives
        h.At(Monday0700);
        h.Tick();

        // Assert: it is skipped, said once and logged with the item, and not run later
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Skipped!.Reason).IsEqualTo("triggered");
        await Assert.That(h.Record.Skipped.Item).IsEqualTo("https://github.com/o/r/pull/2");
        await Assert.That(h.Host.Notices.Single().Body).Contains("max_triggered_day");
        await Assert.That(h.Record.Seen!).Contains("o/r#2");
    }

    [Test]
    public async Task A_triggered_run_under_the_limit_starts_and_is_counted()
    {
        // Arrange: one run today, with a limit of two
        using var h = Triggered(limit: 2, MondayAsDay, counted: 1);

        // Act
        h.At(Monday0700);
        h.Tick();

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Record.TriggeredRuns).IsEqualTo(2);
        await Assert.That(h.Record.TriggeredDay).IsEqualTo(MondayAsDay);
    }

    [Test]
    [Arguments(2, -1L)] // yesterday's runs don't count today
    [Arguments(0, 0L)]  // 0: no limit
    public async Task The_limit_is_per_day_and_zero_turns_it_off(int limit, long dayOffset)
    {
        // Arrange
        using var h = Triggered(limit, MondayAsDay + dayOffset, counted: 50);

        // Act
        h.At(Monday0700);
        h.Tick();

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_scheduled_run_does_not_count_against_the_trigger_s_limit()
    {
        // Arrange
        using var h = With(a => a with { MaxTriggeredDay = 1 });
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
        await Assert.That(h.Record.TriggeredRuns).IsEqualTo(0);
    }

    /// <summary>A run with on_change = "draft-pr" that changed something, up to the pull request: its body.</summary>
    private static string PullRequestBody(Harness h)
    {
        h.Host.Screen = "export TOKEN=secret-on-screen";
        h.Host.Worktrees[7] = "/wt/deps";
        h.Host.Quiet = false;
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, "Bumped 3 packages");
        h.Tick();
        h.At(Monday0700.AddMinutes(30) + AutomationRunner.SettleTime + TimeSpan.FromSeconds(1));
        h.Tick();
        h.Tick();
        return h.Host.PublishedRuns.Single().Body;
    }

    [Test]
    public async Task The_draft_pull_request_leaves_out_what_the_agent_s_screen_showed()
    {
        // Arrange
        using var h = With(a => a with { OnChange = AutomationOnChange.DraftPr, CleanUp = false });

        // Act
        string body = PullRequestBody(h);

        // Assert
        await Assert.That(body).Contains("### Prompt");
        await Assert.That(body).DoesNotContain("secret-on-screen").And.DoesNotContain("What the agent showed last");
    }

    [Test]
    public async Task With_on_change_output_the_pull_request_quotes_the_screen()
    {
        // Arrange
        using var h = With(a => a with { OnChange = AutomationOnChange.DraftPr, CleanUp = false, OnChangeOutput = true });

        // Act
        string body = PullRequestBody(h);

        // Assert
        await Assert.That(body).Contains("### What the agent showed last").And.Contains("secret-on-screen");
    }

    [Test]
    public async Task Automation_max_running_makes_a_due_run_wait_for_room()
    {
        // Arrange: two automations due at 07:30, one run at a time
        using var h = new Harness();
        h.Host.Automations = [h.Automation("deps", "daily 07:30"), h.Automation("docs", "daily 07:30")];
        h.Host.Globals = new AutomationGlobals(MaxRunning: 1);
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Working, null, null);
        h.At(Monday0700);
        h.At(Monday0700.AddMinutes(30));
        h.Tick();
        int whileFull = h.Host.Launches.Count;

        // Act: the first one ends
        h.Host.Panes[7] = new AutomationPaneView(true, AgentState.Done, null, null);
        h.Tick();
        h.Tick();

        // Assert
        await Assert.That(whileFull).IsEqualTo(1);
        await Assert.That(h.Host.Launches.Select(l => l.Automation.Name)).IsEquivalentTo(new[] { "deps", "docs" });
    }

    [Test]
    public async Task Quiet_hours_and_battery_skip_scheduled_runs_without_a_notification_but_not_Run_Now()
    {
        // Arrange
        using var h = With(a => a);
        h.Host.Globals = new AutomationGlobals(QuietHours: (22 * 60, 8 * 60));
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));
        string? runNow = h.Runner.RunNow("deps");

        // Assert
        await Assert.That(h.Host.Notices).IsEmpty();
        await Assert.That(h.Host.Logged[0].Reason).IsEqualTo("quiet");
        await Assert.That(runNow).IsNull();
        await Assert.That(h.Host.Launches.Count).IsEqualTo(1);
    }

    [Test]
    public async Task On_battery_a_scheduled_run_is_skipped_when_automation_on_battery_is_off()
    {
        // Arrange
        using var h = With(a => a);
        h.Host.Globals = new AutomationGlobals(OnBattery: false);
        h.Host.Battery = true;
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Skipped!.Reason).IsEqualTo("battery");
    }

    [Test]
    public async Task The_digest_sums_up_the_runs_once_a_day()
    {
        // Arrange
        using var h = With(a => a);
        h.Host.Globals = new AutomationGlobals(Digest: 8 * 60);
        long at = Monday0700.ToUnixTimeMilliseconds();
        h.Host.Logged.Add(new AutomationLogEntry { Automation = "deps", Started = at, Ended = at, State = AutomationRunState.Done, Cleaned = true, CostUsd = 0.10 });
        h.Host.Logged.Add(new AutomationLogEntry { Automation = "deps", Started = at, Ended = at, State = AutomationRunState.Done, Published = "https://github.com/o/r/pull/9", CostUsd = 0.50 });
        h.Host.Logged.Add(new AutomationLogEntry { Automation = "deps", Started = at, Ended = at, State = AutomationRunState.Skipped, Reason = "busy" });
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddHours(1));
        h.At(Monday0700.AddHours(2));

        // Assert
        var digest = h.Host.Notices.Where(n => n.Title == "Automations since yesterday").ToList();
        await Assert.That(digest.Count).IsEqualTo(1);
        await Assert.That(digest[0].Body).IsEqualTo("2 runs: 1 nothing to do, 1 opened a pull request · 1 skipped · $0.60\ndeps: https://github.com/o/r/pull/9");
    }

    private static AutomationSchedule Every(string text)
    {
        AutomationSchedule.TryParse(text, out var schedule, out _);
        return schedule!;
    }

    [Test]
    public async Task A_prompt_file_is_read_when_the_run_starts_with_its_variables_filled_in()
    {
        // Arrange
        using var h = With(a => a with { Prompt = "", PromptFile = "prompts/deps.md" });
        h.At(Monday0700);

        // Act
        h.At(Monday0700.AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches.Single().Automation.Prompt).IsEqualTo("From the file since 2026-12-06T07:30:00+00:00");
    }

    [Test]
    public async Task A_missing_prompt_file_skips_the_run_and_says_why_once()
    {
        // Arrange
        using var h = With(a => a with { Prompt = "", PromptFile = "prompts/deps.md" });
        h.Host.PromptFileText = null;
        h.At(Monday0700);

        // Act: two days
        h.At(Monday0700.AddMinutes(30));
        h.At(Monday0700.AddDays(1).AddMinutes(30));

        // Assert
        await Assert.That(h.Host.Launches).IsEmpty();
        await Assert.That(h.Record.Skipped!.Reason).IsEqualTo("prompt");
        await Assert.That(h.Host.Notices.Single()).IsEqualTo((0, "Automation deps skipped", "prompt_file prompts/deps.md doesn't exist", false));
    }
}
