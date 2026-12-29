using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Upgrade;

/// <summary>What the upgrade restart needs from the process (App).</summary>
internal interface IUpgradeOwner
{
    WindowSet<TermWindow, Tab> Windows { get; }
    Lock TerminalLock { get; }
    Settings Settings { get; }
    /// <summary>Remembers where the windows are and puts them back.</summary>
    WindowPlacing Placing { get; }
    /// <summary>Saves session.json now, while the panes still answer what runs in them (the fallback if the new process can't start).</summary>
    void SaveSessionBeforeUpgrade();
    /// <summary>Ends the event loop: Run cleans up the windows (keeping their panes) and Program execs the new binary.</summary>
    void QuitForUpgrade();
    void Wake();
}

/// <summary>
/// Restarting into a new erikterm binary without losing the shells (Linux and macOS). The process execs the binary in
/// place, so its pid stays and every pane's program keeps its parent. What crosses over:
/// <list type="bullet">
/// <item>each pane's pty master: a copy without close-on-exec (Pty.DuplicateForHandoff); the original is closed first so
/// this process's readers stop and the output that follows waits in the pty for the new process;</item>
/// <item>the handoff file (<see cref="HandoffFile"/>, 0600, next to the control socket): every window, tab and split, and
/// per pane its descriptor, pid, id, launch command and terminal (screen, scrollback, cursor, modes);</item>
/// <item>the command line: <c>--handoff FILE --handoff-panes FD:PID,…</c> (<see cref="HandoffArguments"/>).</item>
/// </list>
/// The new process adopts the panes instead of starting shells and deletes the file; whatever it can't adopt it hangs
/// up as closing the pane would. The control socket (named after the pid) and the tmux shim come back at the same paths.
/// Before anything is touched the new binary must answer <c>--version</c> and <c>--handoff-format</c>
/// (<see cref="UpgradeProbe"/>); if exec fails anyway this process execs its own image with the same handoff, and only
/// if that fails too does it hang the shells up and exit. Windows has no way to hand a ConPTY session to another process:
/// there is no restart command and no offer.
/// <para>When the binary at the launch path changes (<see cref="BinaryWatch"/>, looked at when a window gains focus),
/// the focused window offers the restart on its info bar; nothing restarts without a click (update_restart = "never"
/// turns the offer off; the palette command stays).</para>
/// </summary>
internal sealed class UpgradeRestart(IUpgradeOwner owner)
{
    /// <summary>Only Unix ptys can be handed to the next process.</summary>
    public static bool Supported => !OperatingSystem.IsWindows();

    private readonly BinaryWatch _watch = new(Supported ? LaunchPath.Current : null, BinaryIdentity.Of);

    private static long Now => Environment.TickCount64;

    // ==== Offer and command ====================================================================

    /// <summary>Hook from App.AddSessionCommands: Restart erikterm (Keep Shells).</summary>
    public void AddCommands(List<Command> list, TermWindow w)
    {
        if (!Supported) return;
        list.Add(new Command
        {
            Id = "restart-keep-shells", Category = "Window", Title = "Restart erikterm (Keep Shells)", Icon = Icons.Refresh,
            Detail = _watch.DiffersNow ? "a new version is installed" : "shells and agents keep running",
            Action = new ActionSpec("RestartKeepShells", null),
            Run = () => Request(w),
        });
    }

    /// <summary>Hook from App.OnWindowFocused: a new binary at the launch path is offered once, in the window that has the focus.</summary>
    public void OnWindowFocused(TermWindow w)
    {
        if (!Supported || owner.Settings.UpdateRestart == UpdateRestartMode.Never || !_watch.CheckChanged(Now)) return;
        w.ShowUpgradeOffer("erikterm was updated", "Restart to update; shells keep running", () =>
        {
            w.HideUpgradeOffer();
            Request(w);
        }, w.HideUpgradeOffer);
    }

    /// <summary>The restart, asked for in window <paramref name="w"/> (palette, offer, RestartKeepShells): checks the binary, then hands over.</summary>
    public void Request(TermWindow w)
    {
        if (!Supported)
        {
            w.Toast(ToastKind.Info, "Not available on Windows", "A Windows console can't be handed to a new process");
            return;
        }
        if (Pending is not null) return;
        string? binary = _watch.Path ?? Environment.ProcessPath;
        if (binary is null)
        {
            w.Toast(ToastKind.Error, "Couldn't restart erikterm", "Its own path is unknown");
            return;
        }
        var probe = UpgradeProbe.Check(binary);
        if (!probe.Ok)
        {
            w.Toast(ToastKind.Error, "Couldn't restart erikterm", probe.Problem);
            return;
        }
        if (Prepare(binary) is { } problem) w.Toast(ToastKind.Error, "Couldn't restart erikterm", problem);
    }

    // ==== Handing over =========================================================================

    /// <summary>What Program execs once Run has cleaned up; null when no restart is under way.</summary>
    public static PendingExec? Pending { get; private set; }

    public sealed record PendingExec(string Binary, string File, List<(int Fd, int Pid)> Panes);

    /// <summary>
    /// Hands every pane over: copies of the pty masters, the originals closed, the handoff file written, then the loop
    /// ends. Returns why it couldn't (everything is as it was then), or null.
    /// </summary>
    private string? Prepare(string binary)
    {
        owner.SaveSessionBeforeUpgrade();
        var windows = new List<TermWindow>();
        for (int i = 0; i < owner.Windows.Count; i++) if (!owner.Windows[i].CloseRequested) windows.Add(owner.Windows[i]);
        var panes = windows.SelectMany(w => w.AllPanes()).ToList();

        var desktop = owner.Placing.Capture(windows); // while the panes still run as usual: it may take a moment
        var fds = new Dictionary<Pane, int>();
        try
        {
            foreach (var p in panes) fds[p] = p.Pty.DuplicateForHandoff();
        }
        catch (IOException ex)
        {
            foreach (int fd in fds.Values) ErikTerm.Pty.Pty.HangupProcess(0, fd); // just the copies
            return ex.Message;
        }
        // The originals go: each reader stops at its next read, and output that follows waits for the new process. A read
        // already under way finishes and feeds its terminal before the snapshot.
        foreach (var p in panes) if (fds[p] >= 0) p.Pty.Dispose();
        Thread.Sleep(30);

        string dir = IpcPaths.Directory();
        string path = HandoffStore.PathFor(dir, Environment.ProcessId);
        try
        {
            IpcPaths.EnsureDirectory(dir);
            HandoffStore.Write(path, Describe(windows, fds, desktop));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            HandoffStore.Delete(path); // it holds the scrollback: no half-written copy stays behind
            TakeBack(fds);
            return ex.Message;
        }
        Pending = new PendingExec(binary, path, [.. fds.Where(kv => kv.Value >= 0).Select(kv => (kv.Value, kv.Key.Pty.ProcessId))]);
        owner.QuitForUpgrade();
        return null;
    }

    private static HandoffFile Describe(List<TermWindow> windows, Dictionary<Pane, int> fds, HandoffDesktop? desktop)
    {
        var file = new HandoffFile { Pid = Environment.ProcessId };
        foreach (var w in windows)
            if (w.CaptureHandoff(fds) is { } saved) file.Windows.Add(new HandoffWindow { Window = saved, SavesSession = w.SavesSession });
        if (file.Windows.Count == windows.Count) file.Desktop = desktop; // its places go by the windows' order
        return file;
    }

    /// <summary>The handoff couldn't be written: every pane reads its pty again, through the copy.</summary>
    private void TakeBack(Dictionary<Pane, int> fds)
    {
        foreach (var (pane, fd) in fds)
        {
            if (fd < 0) continue;
            try { pane.TakeBack(ErikTerm.Pty.Pty.Adopt(fd, pane.Pty.ProcessId), owner.TerminalLock, owner.Wake); }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
            {
                ErikTerm.Pty.Pty.HangupProcess(pane.Pty.ProcessId, fd); // closed like any pane whose pty is gone
            }
        }
    }

    /// <summary>
    /// Called by Program after Run returned with a restart pending: execs the new binary (else this one's own image).
    /// Returns only when both fail, after hanging up the shells (exit code 1).
    /// </summary>
    public static int ExecPending(IReadOnlyList<string> originalArgs)
    {
        var p = Pending!;
        var env = HandoffArguments.ExecEnvironment();
        string error = ErikTerm.Pty.Pty.ExecReplace(p.Binary, HandoffArguments.ExecArgv(p.Binary, originalArgs, p.File, p.Panes), env);
        Console.Error.WriteLine($"erikterm: couldn't start {p.Binary}: {error}");
        string self = OperatingSystem.IsLinux() ? "/proc/self/exe" : Environment.ProcessPath ?? p.Binary;
        error = ErikTerm.Pty.Pty.ExecReplace(self, HandoffArguments.ExecArgv(self, originalArgs, p.File, p.Panes), env);
        Console.Error.WriteLine($"erikterm: couldn't start this version again either: {error}; closing the shells");
        foreach (var (fd, pid) in p.Panes) ErikTerm.Pty.Pty.HangupProcess(pid, fd);
        try { File.Delete(p.File); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in the runtime directory */ }
        return 1;
    }

    // ==== Taking over (the new process) ==========================================================

    /// <summary>--handoff FILE and --handoff-panes, from Program: this process was exec'd by the erikterm it replaces.</summary>
    public static (string File, List<(int Fd, int Pid)> Panes)? Incoming { get; set; }

    /// <summary>
    /// Startup, in Program: programs of panes closed before the restart that the previous erikterm hadn't collected yet
    /// are this process's children too (the pid stays), and nobody else will collect them.
    /// </summary>
    public static void CollectLeftovers()
    {
        if (Incoming is { } incoming) ErikTerm.Pty.Pty.CollectInherited([.. incoming.Panes.Select(p => p.Pid)]);
    }

    private static readonly HashSet<int> Handled = []; // descriptors adopted or hung up
    private static int _adopted;
    private static readonly List<string> Failures = [];

    /// <summary>Hook from TermWindow.AdoptPane: the pane runs on in this process.</summary>
    public static void NoteAdopted(HandoffPane live)
    {
        Handled.Add(live.Fd);
        _adopted++;
    }

    /// <summary>Hook from TermWindow.AdoptPane: the pane couldn't be adopted; its process is hung up, as a close would.</summary>
    public static void NoteFailed(HandoffPane live, string reason)
    {
        ErikTerm.Pty.Pty.HangupProcess(live.Pid, live.Fd);
        Handled.Add(live.Fd);
        Failures.Add(reason);
    }

    /// <summary>Startup: the windows to rebuild from the handoff file (read and deleted); null when there are none to use.</summary>
    public static HandoffFile? TakeIncoming()
    {
        if (Incoming is not { } incoming) return null;
        string? problem = $"{incoming.File} isn't this process's handoff file";
        var file = HandoffStore.IsExpected(incoming.File, IpcPaths.Directory(), Environment.ProcessId)
            ? HandoffStore.Take(incoming.File, out problem)
            : null;
        if (problem is not null)
        {
            Console.Error.WriteLine($"erikterm: couldn't take over the previous process's panes: {problem}");
            Failures.Add(problem);
        }
        if (file is null) return null;
        int maxPane = 0;
        foreach (var live in HandoffJson.LivePanes(file)) maxPane = Math.Max(maxPane, live.Id);
        Pane.ReserveIds(maxPane); // new panes never get a handed-over pane's id, whatever order they are adopted in
        return file.Windows.Count > 0 ? file : null;
    }

    /// <summary>
    /// Startup, once every window is open: hangs up what was handed over but not adopted (the file was unreadable, a
    /// window failed to open) and tells the first window how it went.
    /// </summary>
    public static void FinishIncoming(HandoffFile? file, TermWindow? first)
    {
        if (Incoming is not { } incoming) return;
        var leftovers = incoming.Panes.Where(p => !Handled.Contains(p.Fd)).ToList();
        if (file is not null)
            foreach (var live in HandoffJson.LivePanes(file).Where(l => !Handled.Contains(l.Fd) && !leftovers.Contains((l.Fd, l.Pid))))
                leftovers.Add((live.Fd, live.Pid));
        foreach (var (fd, pid) in leftovers) ErikTerm.Pty.Pty.HangupProcess(pid, fd);
        string version = AboutProbe.VersionText();
        Console.Error.WriteLine($"erikterm: restarted as {version}: {_adopted} panes kept, {leftovers.Count + Failures.Count} not");
        if (Failures.Count == 0 && leftovers.Count == 0)
            first?.Toast(ToastKind.Success, "erikterm restarted", $"{Plural(_adopted, "pane")} kept running · {version}");
        else
            first?.Toast(ToastKind.Error, "erikterm restarted, but not every pane came along",
                Failures.FirstOrDefault() ?? $"{Plural(leftovers.Count, "pane")} closed");
        Incoming = null;
    }

    /// <summary>
    /// This process stops without having taken the handover in (a bad argument, no display, a fatal error at startup):
    /// the file with the scrollback is deleted and every shell that wasn't adopted gets SIGHUP, so none is left
    /// running without a terminal. Nothing to do once <see cref="FinishIncoming"/> ran.
    /// </summary>
    public static void AbandonIncoming()
    {
        if (Incoming is not { } incoming) return;
        if (HandoffStore.IsExpected(incoming.File, IpcPaths.Directory(), Environment.ProcessId)) HandoffStore.Delete(incoming.File);
        foreach (var (fd, pid) in incoming.Panes)
            if (!Handled.Contains(fd)) ErikTerm.Pty.Pty.HangupProcess(pid, fd);
        Incoming = null;
    }

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}
