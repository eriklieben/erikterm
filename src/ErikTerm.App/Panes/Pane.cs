using ErikTerm.App.Agents;
using ErikTerm.App.Rendering;
using ErikTerm.App.Teammates;
using ErikTerm.App.Vim;
using ErikTerm.App.Worktrees;
using ErikTerm.Core;
using ErikTerm.Pty;
using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>One terminal in the layout: emulator state, its PTY + reader thread, and per-pane UI animation state.</summary>
internal sealed class Pane : IDisposable, IVimPane, IWorktreePane, IAgentPane, ITeammatePane<Pane>
{
    private static int _nextId;

    public int Id { get; }

    /// <summary>The id the next pane will get (panes are created on the main thread only).</summary>
    public static int PeekNextId() => Volatile.Read(ref _nextId) + 1;

    /// <summary>Ids up to <paramref name="id"/> are taken (handed-over panes keep theirs): new panes get higher ones.</summary>
    public static void ReserveIds(int id)
    {
        int seen;
        while ((seen = Volatile.Read(ref _nextId)) < id && Interlocked.CompareExchange(ref _nextId, id, seen) != seen) { /* raced: read again */ }
    }
    public Terminal Term { get; }
    /// <summary>Replaced by <see cref="Respawn"/> (tmux respawn-pane); main thread only.</summary>
    public Pty.Pty Pty { get; private set; }
    /// <summary>The program's output ended (it exited): the window closes or holds the pane (exit_behavior, Windowing/ExitHoldFlow.cs).</summary>
    public volatile bool Exited;
    private int _exitCode = int.MinValue;

    /// <summary>The exited program's status (Linux: 0–255, 128 + signal), or null when it isn't known. Set before <see cref="Exited"/>.</summary>
    public int? ExitCode => Volatile.Read(ref _exitCode) is var c && c != int.MinValue ? c : null;

    /// <summary>
    /// The key the pane's shell was started with (ShellIntegration.MarkKeyVariable), which the terminal trusts its
    /// reports by; null when the pane runs a program that was given none. Kept for the upgrade restart: the shell
    /// goes on using it.
    /// </summary>
    public string? MarkKey { get; private set; }

    /// <summary>The key of the shell that is starting in the pane; with the terminal locked, or before its reader starts.</summary>
    public void TrustMarkKey(string? key)
    {
        MarkKey = key;
        Term.TrustShellKey(key);
    }

    /// <summary>The program and directory the pane was started with: Restart Pane runs them again.</summary>
    public string[] LaunchArgv { get; set; } = [];
    public string? LaunchCwd { get; set; }
    /// <summary>The profile the pane was started with (its environment, colors and tab icon; saved with the session); null: none.</summary>
    public ErikTerm.App.Profiles.ShellProfile? Profile { get; set; }
    /// <summary>A worktree tab's programs still to come (setup, agent, shell); null otherwise (Worktrees/WindowWorktrees.cs).</summary>
    public ErikTerm.Ui.WorktreeLaunchPlan? WorktreeLaunch { get; set; }
    /// <summary>The agent a worktree tab started: never saved with the session, its prompt and arguments were for that launch.</summary>
    public IReadOnlyList<string>? LaunchedAgent { get; set; }
    /// <summary>Visible git steps running in this pane (WindowFeatures/WindowRepoPlans.cs).</summary>
    public ErikTerm.Ui.RepoPlan? RepoPlan;
    /// <summary>
    /// Close when the program exits whatever exit_behavior says: tmux emulation panes, erikterm's own tool splits, and
    /// panes asked to go (kill-pane).
    /// </summary>
    public bool CloseOnExit { get; set; }
    /// <summary>The program exited and the pane stays (exit_behavior Hold / CloseOnCleanExit), with its exit bar.</summary>
    public bool Held;
    /// <summary>Pixels the exit bar takes above the teammate strip (the grid gets the rest; 0 when not held).</summary>
    public int HeldPx;
    /// <summary>Pixels at the bottom of the pane's rectangle that aren't grid: the teammate strip and the exit bar.</summary>
    public int BottomPx => StripPx + HeldPx;
    /// <summary>The exit bar, and the window its buttons were made for (a held pane can move to another window).</summary>
    public ErikTerm.App.Ui.InfoBar? ExitBar;
    /// <summary>The pane whose program opened this one through `erikterm cli` (split-pane, spawn): it may use it without asking (WindowFeatures/WindowPaneAccess.cs).</summary>
    public int? OpenedBy;
    /// <summary>A command pane (`erikterm cli run`): temporary, with a frame of its own (Windowing/RunPaneFlow.cs); null for any other pane.</summary>
    public RunPane? Run { get; set; }
    /// <summary>The room a command pane's frame takes on each side of <see cref="Target"/> (Rendering/RunFrame.cs); all 0 for other panes.</summary>
    public ErikTerm.Config.Padding FrameRoom { get; set; }
    /// <summary>
    /// Set when erikterm itself started its review in this pane (WindowFeatures/WindowLaunches.cs): that process may
    /// send comments to an agent without the question remote_control = "ask" puts (<see cref="IsOwnReview"/>). Gone
    /// once another program runs here (<see cref="Respawn"/>).
    /// </summary>
    public ErikTerm.App.WindowFeatures.ReviewLaunch? OwnReview { get; private set; }
    public object? ExitBarOwner;
    /// <summary>OSC 9;4 progress as last drawn (Windowing/WindowProgress.cs), and the finished commands already looked at (WindowFeatures/WindowRecent.cs).</summary>
    public ProgressReport Progress;
    public long SeenCommandsFinished;
    /// <summary>Output alerts ([[alert]], Alert When This Pane Prints…), fed by the reader thread; null in panes made without a window (tests).</summary>
    public ErikTerm.App.Notifications.OutputAlertMatcher? Alerts { get; set; }
    /// <summary>An action = "tab" alert fired here and you haven't looked yet: its color (a tab color), shown as a dot on the tab. Main thread.</summary>
    public string? AlertMark;
    /// <summary>The bells already acted on for attention (bell_attention), and whether one rang here while you weren't looking at its tab: a bell on the tab. Main thread.</summary>
    public int AttentionBellCount;
    public bool BellMark;
    /// <summary>The OSC 7 report last looked at (remembered directories: WindowFeatures/WindowRecent.cs).</summary>
    public string? SeenCwdUri;
    /// <summary>Made through the tmux emulation (split-window / new-window), so respawn-pane and kill-pane may target it.</summary>
    public bool CreatedByTmux { get; set; }
    /// <summary>A title set with tmux select-pane -T.</summary>
    public string? TmuxTitle;
    /// <summary>An agent-team teammate Claude Code opened through the tmux emulation (Teammate.cs); null otherwise.</summary>
    public Teammate? Teammate { get; set; }
    /// <summary>As a lead: its teammates in this tab, in layout order (rebuilt by Teammates/WindowTeammates.cs; main thread).</summary>
    public readonly List<Pane> Teammates = [];
    /// <summary>Set: it shows the automations instead of a terminal (WindowFeatures/WindowAutomations.cs).</summary>
    public AutomationsView? Automations { get; set; }
    /// <summary>erikterm draws what is in it, and nothing reads its input.</summary>
    public bool IsDrawn => Run?.Todo is not null || Automations is not null;
    /// <summary>Pixels at the bottom of the pane's rectangle given to the teammate strip (the grid gets the rest).</summary>
    public int StripPx;

    /// <summary>A parked teammate and a minimized command pane take no room in the layout (ILayoutLeaf).</summary>
    public bool LayoutHidden => Teammate is { Parked: true } || LayoutAside;
    public bool LayoutAside => Run is { Pill.Parked: true };
    /// <summary>The user minimized a command pane of this pane's: its next runs start as pills too, until the user opens one.</summary>
    public bool RunsMinimized { get; set; }
    /// <summary>The title of this pane's to-do list when the user closed it: it doesn't open again until there is another (WindowFeatures/WindowTodos.cs).</summary>
    public string? TodoDismissed { get; set; }
    /// <summary>The panes with a pill in this pane's strip: its teammates, then its minimized command panes (Teammates/WindowTeammates.cs).</summary>
    public readonly List<Pane> StripPanes = [];

    /// <summary>Term.LinesScrolled when the last frame was built (Rendering/FramePacing.cs).</summary>
    public long LinesScrolledAtFrame;

    /// <summary>When the process started (Environment.TickCount64): early output is startup, not activity.</summary>
    public long SpawnedAt { get; } = Environment.TickCount64;

    /// <summary>Which program of the pane runs now, counted from 1: <see cref="Respawn"/> starts the next.</summary>
    public int ProgramNumber { get; private set; } = 1;
    /// <summary>When the program that runs now started and, once it <see cref="Exited"/>, ended (Environment.TickCount64).</summary>
    public long ProgramStartedAt { get; set; } = Environment.TickCount64;
    public long ProgramEndedAt { get; set; }
    /// <summary>How long the program has run, or ran.</summary>
    public long ProgramMs(long now) => Math.Max(0, (ProgramEndedAt > 0 ? ProgramEndedAt : now) - ProgramStartedAt);

    // Layout + animation (main thread only).
    public RectI Target { get; set; }
    public RectTween Rect;
    public Tween Focus = new(1);     // 1 = focused; drives inactive-pane dimming
    public Tween Appear = new(1);    // new panes fade in
    public Tween Scrollbar = new(0); // overlay scrollbar visibility
    /// <summary>Prompts and failed commands for the scrollbar's ticks (ScrollbarRenderer.cs).</summary>
    public readonly ScrollMarks ScrollMarks = new();
    /// <summary>The command pinned at the top while scrolled back (StickyHeaderRenderer.cs, WindowStickyHeaders.cs).</summary>
    public readonly StickyHeader StickyHeader = new();
    public long ScrollActivityAt;
    public int SeenBellCount;
    public Tween Bell = new(0);
    public Selection? Selection { get; set; }
    public readonly CursorState Cursor = new();
    public PaneLinks Links = new(); // hovered link, prompt flash, gutter hover (PaneLinks.cs)
    public readonly AgentPane Agent = new(); // coding-agent status (AgentPane.cs, Host/ProcessPanes.cs)
    /// <summary>Vim mode (copy mode) while it's on for this pane (Vim/WindowVim.cs); null otherwise.</summary>
    public ErikTerm.Ui.VimMode.VimEngine? Vim { get; set; }

    RectI IVimPane.Target => Target;
    void IVimPane.SnapScroll() => Scroll.Snap();
    string? IVimPane.AgentName => Agent.Definition?.Name;

    ErikTerm.Ui.AgentStatus.AgentState IPaneAgentStatus.AgentState => Agent.State;
    bool IPaneAgentStatus.AgentActive => Agent.Active;
    string IWorktreePane.AgentLabel => Agent.Name;
    string? IVimPane.TmuxTitle => TmuxTitle;
    bool IVimPane.RunsProgram => Pty.ForegroundProcessGroup() is > 0 and var pg && pg != Pty.ProcessId;

    AgentPane IAgentPane.Agent => Agent;
    bool IAgentPane.Exited => Exited;
    Selection? IAgentPane.Selection => Selection;
    Teammate? IAgentPane.Teammate => Teammate;
    List<Pane> ITeammatePane<Pane>.Teammates => Teammates;
    List<Pane> ITeammatePane<Pane>.StripPanes => StripPanes;
    bool ITeammatePane<Pane>.Held => Held;
    int ITeammatePane<Pane>.StripPx => StripPx;
    AgentPane ITeammatePane<Pane>.Agent => Agent;
    ref RectTween ITeammatePane<Pane>.Rect => ref Rect;
    ref Tween ITeammatePane<Pane>.Focus => ref Focus;
    ref Tween ITeammatePane<Pane>.Appear => ref Appear;
    string? ITeammatePane<Pane>.TmuxTitle => TmuxTitle;
    RectF IAgentPane.AgentBounds(long now) => Rect.Value(now);
    string? IAgentPane.ForegroundName => Pty.ForegroundProcessName;
    int IAgentPane.ForegroundProcessGroup() => Pty.ForegroundProcessGroup();
    ErikTerm.Ui.AgentStatus.AgentDefinition? IAgentPane.IdentifyForeground() => ErikTerm.Ui.AgentStatus.AgentCatalog.Identify(Pty.ForegroundProcessName, Pty.ForegroundArguments());
    string? IAgentPane.KnownDirectory => WorkingDirectory ?? ProcessInfo.WorkingDirectory(Pty.ProcessId);

    RectF IVimPane.OverlayArea(long now)
    {
        RectF r = Rect.Value(now);
        return BottomPx > 0 ? r with { H = MathF.Max(0, r.H - BottomPx) } : r;
    }

    /// <summary>
    /// The recording of this pane's output while one runs (Recording/WindowRecording.cs); null otherwise. Set on the
    /// main thread, read by the reader thread for each chunk.
    /// </summary>
    public volatile ErikTerm.Ui.Recording.CastRecorder? Recorder;
    /// <summary>When the recording started (Environment.TickCount64), for the REC pill's clock.</summary>
    public long RecordingSince;

    /// <summary>Cached per-row quads (PaneRenderer).</summary>
    public readonly RowCache RowCache = new();

    /// <summary>Visual sub-line scroll offset (smooth scrolling, trackpads).</summary>
    public readonly SmoothScroll Scroll;

    /// <summary>Reflow generation the pane's UI state (selection, hover, ...) refers to (see ReflowInvalidation).</summary>
    public int SeenReflowCount;

    public Pane(Terminal term, Pty.Pty pty) : this(term, pty, Interlocked.Increment(ref _nextId)) { }

    /// <summary>A pane with a given id: one handed over by the erikterm this process replaced (Upgrade/), which its shell knows it by.</summary>
    public Pane(Terminal term, Pty.Pty pty, int id)
    {
        Id = id;
        ReserveIds(id);
        Term = term;
        Pty = pty;
        SeenBellCount = term.BellCount;
        AttentionBellCount = term.BellCount;
        Scroll = new SmoothScroll(term);
        SeenReflowCount = term.ReflowCount;
        LivePanes.Add(this); // found by its processes from any thread (the prompt's caller)
    }

    /// <summary>Scrollback rows compacted per idle step (a few hundred microseconds under the lock).</summary>
    private const int CompactionStep = 512;

    /// <summary>Cell storage released by compaction after which a full GC hands the memory back to the system.</summary>
    private const long CollectAfterBytes = 8L << 20;

    /// <summary>Windows: how long output has to stop before the scrollback is compacted.</summary>
    private const int CompactAfterQuietMs = 100;

    /// <summary>How long a cleared scrollback's rows wait for more output: `clear` between two runs of a noisy build.</summary>
    private const int SpareRowsKeptMs = 3000;

    /// <summary>Decides when the deferred full GC runs: it stops every thread, so never just as you start typing.</summary>
    internal static readonly QuietCollection QuietCollection = new();

    private static readonly Lock CollectTimerLock = new();
    private static Timer? _collectTimer;

    private static void CollectWhenQuiet()
    {
        QuietCollection.Request();
        lock (CollectTimerLock)
        {
            _collectTimer ??= new Timer(_ => CollectIfQuiet());
            _collectTimer.Change(1000, 1000);
        }
    }

    private static void CollectIfQuiet()
    {
        if (!QuietCollection.TryTake(Environment.TickCount64)) return;
        lock (CollectTimerLock) _collectTimer?.Change(Timeout.Infinite, Timeout.Infinite);
#pragma warning disable S1215 // Measured: only an aggressive compacting collection after a big flood gives the peak back to the OS (see CollectIfCompacted).
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
#pragma warning restore S1215
    }

    /// <summary>
    /// Reads PTY output on a background thread, feeding the terminal under <paramref name="gate"/>. While the program
    /// is quiet the thread compacts the scrollback (Terminal.CompactScrollback): lines enter it whole so a flood of
    /// output scrolls at full speed, and lose their blank tails afterwards.
    /// </summary>
    public void StartReader(Lock gate, Action wake)
    {
        var pty = Pty;
        var term = Term;
        long collected = term.CompactedBytes;
        void CollectIfCompacted()
        {
            if (term.CompactedBytes - collected < CollectAfterBytes) return;
            // A big flood was compacted: the full-width arrays it held are garbage among live rows. An aggressive
            // collection compacts and decommits right away; otherwise RSS stays near the flood's peak until later
            // full GCs give it back bit by bit.
            collected = term.CompactedBytes;
            CollectWhenQuiet();
        }
        bool Idle()
        {
            if (!term.NeedsCompaction) return false;
            bool more;
            lock (gate) more = term.CompactScrollback(CompactionStep);
            if (!more) CollectIfCompacted();
            return more;
        }
        void CollectAfterRelease()
        {
            // Few bytes, but the screen's and the spare rows' arrays lie scattered through the pinned heap and hold on to
            // the regions around them, past the collection that followed the compaction.
            collected = term.CompactedBytes;
            CollectWhenQuiet();
        }
        var spareRows = new SpareRowRelease(term, gate, SpareRowsKeptMs, CollectAfterRelease);
        // A read on a Windows pipe blocks without a timeout, so there the reader's idle step doesn't run once output stops.
        var compaction = OperatingSystem.IsWindows() ? new AfterOutputStops(CompactAfterQuietMs, () => term.NeedsCompaction, () => { while (Idle()) { /* each pass compacts one step */ } }) : null;
        var thread = new Thread(() =>
        {
            ReadUntilClosed(pty, gate, wake, () => { spareRows.NoteOutput(); compaction?.NoteOutput(); }, Idle);
            spareRows.Dispose();
            compaction?.Dispose();
            RecordExit(pty);
            wake();
        })
        {
            IsBackground = true,
            Name = $"pty-reader-{Id}",
        };
        thread.Start();
    }

    private void ReadUntilClosed(Pty.Pty pty, Lock gate, Action wake, Action noteOutput, Func<bool> idle)
    {
        var buffer = new byte[64 * 1024];
        bool reported = false;
        try
        {
            int n;
            while ((n = pty.Read(buffer, idle)) > 0)
            {
                try
                {
                    bool more;
                    lock (gate)
                    {
                        // A copy into its queue (its own thread writes the file). Under the lock, so a recording that
                        // starts with a snapshot of the screen gets exactly the output that comes after it.
                        Recorder?.Output(buffer.AsSpan(0, n));
                        more = Term.FeedInPieces(buffer.AsSpan(0, n));
                    }
                    // Output held for a synchronized update can be megabytes: a read's worth per hold of the lock,
                    // so the window draws and takes input in between as it does between reads.
                    while (more)
                    {
                        wake();
                        Thread.Yield();
                        lock (gate) more = Term.ReleaseHeldOutput();
                    }
                    Alerts?.Feed(buffer.AsSpan(0, n), Environment.TickCount64, Term.IsAlternateScreen); // completed lines only, outside the lock
                    noteOutput();
                }
                catch (Exception ex) when (ex is not (IOException or ObjectDisposedException or ThreadInterruptedException))
                {
                    // A bug the program's output reached must not take the whole terminal (every tab and window
                    // of this process) down: drop the chunk, say so once, keep reading.
                    if (!reported) Console.Error.WriteLine($"erikterm: pane {Id}: output dropped after an internal error: {ex.GetType().Name}: {ex.Message}");
                    reported = true;
                }
                wake();
            }
        }
        catch (IOException) { /* the pty closed: handled as an exit by the caller */ }
        catch (ObjectDisposedException) { /* the pty was disposed while reading: handled as an exit by the caller */ }
    }

    private void RecordExit(Pty.Pty pty)
    {
        if (!ReferenceEquals(pty, Pty)) return; // Respawn replaced it
        int code = ReapExitCode(pty);
        if (!ReferenceEquals(pty, Pty)) return;
        if (code != int.MinValue) Interlocked.CompareExchange(ref _exitCode, code, int.MinValue); // a simulated exit (SimulateExit) wins
        if (ProgramEndedAt == 0) ProgramEndedAt = Environment.TickCount64; // else: handed over with its program ended
        Exited = true;
    }

    /// <summary>
    /// Waits briefly for the exited child's status: the pty reports end of output as the process exits, a moment
    /// before it can be reaped. A child that closed its terminal but lives on gives up after ~300 ms (unknown status).
    /// Reaping also keeps exited panes' programs from lingering as zombies.
    /// </summary>
    private static int ReapExitCode(Pty.Pty pty)
    {
        int waited = 0, step = 1;
        while (true)
        {
            if (pty.TryGetExitCode(out int code)) return code;
            if (waited >= 300) return int.MinValue;
            Thread.Sleep(step);
            waited += step;
            step = Math.Min(step * 2, 50);
        }
    }

    /// <summary>
    /// Runs a new program in this pane (tmux respawn-pane -k, Restart Pane): the old one is hung up and output now comes
    /// from <paramref name="pty"/>. tmux's respawn resets the screen (RIS); a restart (<paramref name="keepOutput"/>)
    /// keeps the old output and only resets what the old program set (Terminal.ResetForNewProgram). The pane keeps its
    /// id, place and scrollback settings.
    /// </summary>
    /// <summary>
    /// <paramref name="pty"/>'s program becomes the pane's; the old one is hung up. <paramref name="banner"/> is written
    /// after the reset and before the new program's first output (Switch Pane To's separator line).
    /// <paramref name="markKey"/> is the key the new program was given, if it is a shell (the old one's no longer counts).
    /// </summary>
    public void Respawn(Pty.Pty pty, Lock gate, Action wake, bool keepOutput = false, string? banner = null, string? markKey = null)
    {
        var old = Pty;
        lock (gate)
        {
            Pty = pty;
            TrustMarkKey(markKey);
            Term.Response = data => pty.WriteReply(data);
            if (keepOutput) Term.ResetForNewProgram();
            else Term.Feed("\ec"u8);
            if (banner is not null) Term.Feed(System.Text.Encoding.UTF8.GetBytes(banner));
        }
        old.Hangup();
        old.Dispose();
        Volatile.Write(ref _exitCode, int.MinValue);
        ProgramNumber++;
        ProgramStartedAt = Environment.TickCount64;
        ProgramEndedAt = 0;
        Exited = false;
        Held = false;
        OwnReview = null; // whatever runs here now is not the review erikterm started
        StartReader(gate, wake);
    }

    /// <summary>
    /// Hook from WindowLaunches.SpawnToolTab, right after the pane was made for erikterm's own review: remembers the
    /// process it runs as and when that was.
    /// </summary>
    public void MarkOwnReview() => OwnReview = new ErikTerm.App.WindowFeatures.ReviewLaunch(Pty.ProcessId, System.Diagnostics.Stopwatch.GetTimestamp());

    /// <summary>
    /// Whether a connection the system says process <paramref name="pid"/> made, accepted at <paramref name="connectedAt"/>,
    /// comes from the review erikterm started in this pane (see <see cref="ErikTerm.App.WindowFeatures.PaneAccessRules.IsOwnReview"/>).
    /// The exit status is asked of the pty itself: until erikterm has collected it the process id can't have gone to
    /// another process, however long ago the program ended.
    /// </summary>
    public bool IsOwnReview(int pid, long connectedAt) =>
        OwnReview is { } launch && Pty.IsStartedProgram(pid) // first, so only a pane erikterm started a review in asks its pty anything more
        && ErikTerm.App.WindowFeatures.PaneAccessRules.IsOwnReview(launch, Pty.ProcessId, running: !Exited && !Pty.TryGetExitCode(out _), pid, connectedAt, peerIsItsTool: pid != launch.ProcessId);

    /// <summary>
    /// The upgrade restart couldn't go ahead after the pane's pty was handed over (Upgrade/UpgradeRestart.cs): the pane
    /// takes the same program back through <paramref name="pty"/> (adopted from the handoff copy) and reads it again.
    /// </summary>
    public void TakeBack(Pty.Pty pty, Lock gate, Action wake)
    {
        lock (gate)
        {
            Pty = pty;
            Term.Response = data => pty.WriteReply(data);
        }
        Volatile.Write(ref _exitCode, int.MinValue);
        Exited = false;
        StartReader(gate, wake);
    }

    /// <summary>A handed-over pane whose program had already exited: the status its exit bar shows.</summary>
    public void PresetExitCode(int code) => Interlocked.CompareExchange(ref _exitCode, code, int.MinValue);

    /// <summary>Debug script exit:N — the program "exits" with status N (it is hung up; N is what the window sees).</summary>
    public void SimulateExit(int code)
    {
        Interlocked.CompareExchange(ref _exitCode, code, int.MinValue);
        Pty.Hangup();
    }

    /// <summary>The container the pane's shell runs in, while it does (WindowFeatures/WindowContainers.cs); null on this machine. Main thread.</summary>
    public Containers.PaneContainer? Container { get; set; }

    /// <summary>
    /// Current directory reported by the shell (OSC 7), for spawning splits in the same place. Unknown (null) when
    /// the report names another host: a shell over ssh reports the remote directory. In a container, the host
    /// directory its report maps to (Containers/PaneContainer.cs).
    /// </summary>
    public string? WorkingDirectory => Container is { } c ? c.HostDirectory(Term.WorkingDirectoryUri, Directory.Exists) : BelievedDirectory;

    /// <summary>
    /// The local directory in the latest OSC 7 report, when the report can be believed: it carried the key of the pane's
    /// own shell, or it names the directory the shell or the program in front really is in (PaneCwd.Believable). Any
    /// output can send a report, so one that fits neither is dropped, and the real directories are used instead.
    /// </summary>
    public string? BelievedDirectory
    {
        get
        {
            string? uri = Term.WorkingDirectoryUri;
            bool fromShell = Term.IsShellDirectory(uri);
            // Nothing is asked about a network path on Windows unless the pane's own shell reported it (FromOsc7).
            if (PaneCwd.FromOsc7(uri, fromShell: fromShell) is not { } path || !Directory.Exists(path)) return null;
            if (fromShell) return path;
            long now = Environment.TickCount64;
            var seen = _believed;
            if (seen is null || !ReferenceEquals(seen.Uri, uri) || now - seen.At >= BelievedForMs)
                _believed = seen = new BelievedReport(uri!, CanBelieve(path), now);
            return seen.Believed ? path : null;
        }
    }

    /// <summary>The last report without a key that was checked against the real directories (/proc lookups: not on every call).</summary>
    private sealed record BelievedReport(string Uri, bool Believed, long At);
    private BelievedReport? _believed;
    private const int BelievedForMs = 1000;

    private bool CanBelieve(string reported)
    {
        try
        {
            int shell = Pty.ProcessId, front = Pty.ForegroundProcessGroup();
            bool other = front > 0 && front != shell;
            return PaneCwd.Believable(reported, ProcessInfo.WorkingDirectory(shell), other ? ProcessInfo.WorkingDirectory(front) : null,
                other ? Pty.ForegroundProcessName : null);
        }
        catch (ObjectDisposedException)
        {
            return false; // the pane is closing
        }
    }

    /// <summary>Where a split / tab / window opened from this pane starts (OSC 7, foreground program, shell, default; see PaneCwd).</summary>
    /// <summary>The folder the pane's shell last reported (OSC 7) as it is, even one that isn't a folder here (a WSL shell's /home/x on Windows).</summary>
    public string? ReportedDirectory => PaneCwd.FromOsc7(Term.WorkingDirectoryUri);

    public string? StartDirectory(string? defaultCwd) => PaneCwd.Resolve(
        WorkingDirectory,
        () => Pty.ForegroundProcessGroup() is > 0 and var pgid && pgid != Pty.ProcessId ? ProcessInfo.WorkingDirectory(pgid) : null,
        () => ProcessInfo.WorkingDirectory(Pty.ProcessId),
        defaultCwd);

    /// <summary>
    /// The directory session.json keeps for the pane: where a split from it would start (<see cref="StartDirectory"/>),
    /// so a cd made in a shell started from the pane's shell (no OSC 7) comes back too, not the outer shell's folder.
    /// </summary>
    public string? SessionDirectory => StartDirectory(null);

    /// <summary>A short label: the foreground program, or the title the app set.</summary>
    public string Label => Run?.Todo?.List.Title ?? (Automations is null ? null : AutomationsView.Title) ?? Pty.ForegroundProcessName ?? Term.Title;

    public void Dispose()
    {
        LivePanes.Remove(this);
        EndedPrograms.Shared.PaneClosed(Id, ProgramNumber);
        Recorder?.Stop(2000); // finish the file before the process may exit (the writer only has to drain its queue)
        Recorder = null;
        Pty.Hangup();
        Pty.Dispose();
        Agent.Turns.Release(Agents.AgentTurnGit.PaneRefDir(Environment.ProcessId, Id)); // its turn snapshots' refs (Agents/AgentTurns.cs)
    }
}
