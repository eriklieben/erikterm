using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>What the repo pills draw with, from the window's frame (no calls back into the window while drawing).</summary>
internal readonly record struct RepoPillFrame(DrawList Dl, Theme Theme, bool GitStatus, bool WindowFocused);

/// <summary>What the repository scan runs on, shared by the integrations and the merge/rebase bar: the background jobs, the per-pane tracking and git status.</summary>
internal sealed record RepoScan(BackgroundJobs Jobs, PaneTracks Tracks, WindowGit Git);

/// <summary>
/// Developer-tool integrations, the shared part: per-pane tracking (<see cref="PaneTracks"/>: directory, finished
/// commands, focus), the scan that drives git status (<see cref="WindowGit"/>), GitHub (<see cref="WindowGitHub"/>), the
/// merge/rebase bar (<see cref="WindowGitOperations"/>) and dev containers (<see cref="WindowContainers"/>), and the
/// badge each pane gets from them: a compact one in its tab and a pill in its top-right corner.
///
/// Nothing here runs on the render path: a scan every 250 ms compares a few fields per pane (no allocation when
/// nothing changed), jobs run on the thread pool (<see cref="BackgroundJobs"/>), and a result only asks for a frame
/// when what's shown changed. The per-frame hooks take what they need as arguments.
/// </summary>
internal sealed class WindowIntegrations(
    IFeatureWindow window, RepoScan scan, WindowGitHub github, WindowCi ci, WindowGitOperations gitOps,
    WindowContainers containers, WindowEditor editor)
{
    private readonly Dictionary<int, RectF> _pillRects = [];
    private long _pruneAt;
    private Pane? _trackedFocus;
    private bool _trackedWindowFocus = true;
    private int _badgeEpoch;           // bumped when settings change every badge (WindowGitHub.AuthEpoch: gh availability)
    private long _spinnerFrameAt;
    private object? _integrationSettings; // the Settings instance the badges were built with
    private bool _spinnerTurns = true; // animations on: the pending-CI ring turns (else it stands still)

    private const int ScanMs = 250, PillMs = 4000;
    /// <summary>The pending-CI ring's frame time: about 30 frames a second, smooth for one turn a second.</summary>
    private const int SpinFrameMs = 33;

    private int BadgeEpoch => _badgeEpoch + github.AuthEpoch;

    // ==== Hooks ================================================================================

    /// <summary>Tick hook (main thread, once per loop iteration).</summary>
    public void Tick(long now, Settings settings, Pane focused, bool windowFocused, bool tabBarShown, float mouseX, float mouseY)
    {
        scan.Jobs.Drain();
        if (!ReferenceEquals(settings, _integrationSettings)) { _integrationSettings = settings; _badgeEpoch++; editor.SettingsChanged(); } // config reloaded
        bool focusMoved = !ReferenceEquals(_trackedFocus, focused) || _trackedWindowFocus != windowFocused;
        if (now >= scan.Tracks.ScanAt || focusMoved)
        {
            scan.Tracks.ScanAt = now + ScanMs;
            Scan(now);
        }
        TickPills(now, settings.GitStatus, mouseX, mouseY, settings.AnimationDurationMs);
        // Pending CI: the badge's and the status box's ring spinners turn at about 30 frames a second while on screen and
        // the window has focus; with animations off (or reduced motion) they stand still, so nothing is redrawn for them.
        _spinnerTurns = settings.AnimationDurationMs > 0;
        if (windowFocused && now >= _spinnerFrameAt && SpinStep(tabBarShown, settings.GitStatus, focused) is > 0 and var step)
        {
            _spinnerFrameAt = now + step;
            window.Redraw();
        }
    }

    /// <summary>Event-loop hook: how long it may sleep (results to collect, a pill to fade, a spinner step).</summary>
    public int WakeMs(long now, bool windowFocused, bool tabBarShown, bool gitStatus, Pane focused)
    {
        int ms = int.MaxValue;
        if (scan.Jobs.Busy) ms = 60;
        foreach (var tr in scan.Tracks.All.Values)
            if (tr.Pill.Target > 0 && tr.PillUntil > now) ms = (int)Math.Min(ms, tr.PillUntil - now + 1);
        if (windowFocused && SpinStep(tabBarShown, gitStatus, focused) > 0) ms = (int)Math.Min(ms, Math.Max(1, _spinnerFrameAt - now));
        return ms;
    }

    /// <summary>How far apart spinner frames are: the CI box's ring, else the badge's ring while it turns, else 0 (none).</summary>
    private int SpinStep(bool tabBarShown, bool gitStatus, Pane focused)
    {
        if (ci.Spins()) return WindowCi.SpinFrameMs;
        return _spinnerTurns && SpinnerVisible(tabBarShown, gitStatus, focused) ? SpinFrameMs : 0;
    }

    /// <summary>IsAnimating hook.</summary>
    public bool IsAnimating(long now)
    {
#pragma warning disable S3267 // IsAnimating runs every frame: no LINQ iterator or closure here.
        foreach (var tr in scan.Tracks.All.Values) if (tr.Pill.IsAnimating(now)) return true;
#pragma warning restore S3267
        return false;
    }

    // ==== Scan =================================================================================

    private void Scan(long now)
    {
        var focused = window.Focused;
        bool windowFocused = window.IsFocused;
        bool focusMoved = !ReferenceEquals(_trackedFocus, focused);
        var previousRepo = scan.Tracks.Of(_trackedFocus)?.Repo;
        bool regained = windowFocused && !_trackedWindowFocus;
        _trackedFocus = focused;
        _trackedWindowFocus = windowFocused;

        containers.Track(now); // before the directories, which follow a pane into its container
        TrackAllPanes(now);
        if ((focusMoved || regained) && focused is not null) NoteFocusedPane(focused, focusMoved, previousRepo, now);
        scan.Tracks.DropDead();
        if (now >= _pruneAt)
        {
            _pruneAt = now + 10_000;
            scan.Git.Prune();
            github.Prune();
        }
        gitOps.Tick(now);               // merge/rebase bar
        gitOps.TickConflictChecks(now); // tab conflict warning
        scan.Git.Schedule(now);
        github.Schedule(now);
        github.CheckRunWatches();
        ci.Scan(now); // the corner box's CI part
    }

    private void TrackAllPanes(long now)
    {
        foreach (var tr in scan.Tracks.All.Values) tr.Live = false;
        var tabs = window.Tabs;
        var items = tabs.Items;
        for (int i = 0; i < items.Count; i++)
        {
            bool active = ReferenceEquals(items[i], tabs.Active);
            var leaves = (active ? window.Layout : items[i].Layout).LeafList;
            for (int j = 0; j < leaves.Count; j++) TrackPane(leaves[j], now, active);
        }
        if (tabs.Count == 0) { var leaves = window.Layout.LeafList; for (int j = 0; j < leaves.Count; j++) TrackPane(leaves[j], now, true); }
    }

    private void NoteFocusedPane(Pane focused, bool focusMoved, RepoInfo? previousRepo, long now)
    {
        var tr = scan.Tracks.Track(focused);
        tr.FocusedAt = now;
        gitOps.FocusMoved(); // a merge or rebase may have started while the focus was elsewhere
        RequestRefresh(tr);
        // The pill says something new only when focus moved to another repository.
        if (focusMoved && !ReferenceEquals(previousRepo, tr.Repo)) FlashPill(tr, now);
    }

    private void TrackPane(Pane pane, long now, bool visible)
    {
        var tr = scan.Tracks.Track(pane);
        tr.Live = true;
        if (!window.Settings.GitStatus)
        {
            if (tr.Badge is not null) { tr.Badge = null; tr.Repo = null; tr.RepoVersion = -1; if (visible) window.Redraw(); }
            tr.Cwd = null;
            tr.OscSeen = false;
            return;
        }

        UpdateTrackedDirectory(pane, tr, now);

        // A command finished (OSC 133 D, or a new prompt): it may have changed the tree, pushed, checked out…
        long started = pane.Term.CommandsStarted;
        if (started != tr.CommandsSeen && !pane.Term.CommandRunning)
        {
            if (tr.CommandsSeen >= 0) RequestRefresh(tr);
            tr.CommandsSeen = started;
        }

        UpdateBadge(pane, tr, visible, now);
    }

    private void UpdateTrackedDirectory(Pane pane, PaneTrack tr, long now)
    {
        // Directory: OSC 7 (a new string instance each prompt), else /proc every few seconds.
        string? uri = pane.Term.WorkingDirectoryUri;
        string? cwd = tr.Cwd;
        if (!tr.OscSeen || !ReferenceEquals(uri, tr.OscUri))
        {
            tr.OscUri = uri;
            tr.OscSeen = true;
            tr.CwdPolledAt = now;
            cwd = PaneTracks.PaneDirectory(pane);
        }
        else if (uri is null && now - tr.CwdPolledAt >= 3000)
        {
            tr.CwdPolledAt = now;
            cwd = PaneTracks.PaneDirectory(pane); // no OSC 7: /proc
        }
        if (cwd != tr.Cwd)
        {
            tr.Cwd = cwd;
            tr.Repo = cwd is null ? null : scan.Git.RepoFor(cwd);
            if (tr.Repo is { } repo) RefreshPolicy.Request(ref repo.State);
            if (pane == window.Focused) FlashPill(tr, now);
        }
    }

    /// <summary>Asks for fresh git (and GitHub) status for the pane's repository.</summary>
    private static void RequestRefresh(PaneTrack tr)
    {
        if (tr.Repo is { } repo) RefreshPolicy.Request(ref repo.State);
        if (tr.Gh is { } gh) RefreshPolicy.Request(ref gh.State);
    }

    // ==== Badge ================================================================================

    /// <summary>Recomputes the pane's badge when its repo or GitHub state changed (cheap version checks otherwise).</summary>
    private void UpdateBadge(Pane pane, PaneTrack tr, bool visible, long now)
    {
        var repo = tr.Repo;
        bool changed = false;
        int version = repo?.Version ?? -1;
        int epoch = BadgeEpoch;
        if (version != tr.RepoVersion || tr.Epoch != epoch)
        {
            tr.RepoVersion = version;
            tr.Epoch = epoch;
            tr.Gh = github.InfoFor(repo);
            changed = true;
        }
        int ghVersion = tr.Gh?.Version ?? -1;
        if (ghVersion != tr.GhVersion) { tr.GhVersion = ghVersion; changed = true; }
        if (!changed) return;

        var model = RepoBadgeModel.From(repo?.Status, tr.Gh?.Status);
        if (model is not null && repo is not null) model = model with { RepoName = RepoNameOf(repo) };
        if (model is not null && gitOps.PredictsConflict(repo?.Root)) model = model with { WouldConflict = true };
        if (Equals(model, tr.Badge)) return;
        bool appeared = tr.Badge is null;
        tr.Badge = model;
        if (visible) window.Redraw();
        if (model is not null && pane == window.Focused && (appeared || tr.Pill.Target > 0)) FlashPill(tr, now);
    }

    /// <summary>
    /// The name to show for a repository: the GitHub repo's, which a worktree shares with its main checkout, else
    /// the work tree root's directory.
    /// </summary>
    private static string RepoNameOf(RepoInfo repo)
    {
        if (repo.Slug is { } slug && slug.LastIndexOf('/') is var i and >= 0 && i < slug.Length - 1) return slug[(i + 1)..];
        return repo.Root is { } root ? WorktreeLauncher.RepoName(root) : "";
    }

    /// <summary>Palette hook: Git and GitHub entries for the focused pane's repository.</summary>
    public void AddCommands(List<Command> list)
    {
        var tr = scan.Tracks.Of(window.Focused);
        scan.Git.AddCommands(list, tr);
        github.AddCommands(list, tr);
        ci.AddCommands(list);
    }

    /// <summary>The badge of a tab: its focused pane's (<paramref name="focused"/>; no allocation, called while drawing the tab bar).</summary>
    public RepoBadgeModel? TabBadge(Pane? focused, bool gitStatus) => gitStatus ? scan.Tracks.Of(focused)?.Badge : null;

    // ==== Pane pill ============================================================================

    /// <summary>Shows the pane's repo pill for a few seconds (focus, directory or status changed).</summary>
    private static void FlashPill(PaneTrack tr, long now)
    {
        if (tr.Badge is null && tr.Repo?.Status is null) return;
        tr.PillUntil = now + PillMs;
    }

    private void TickPills(long now, bool gitStatus, float mouseX, float mouseY, float anim)
    {
        foreach (var (id, tr) in scan.Tracks.All)
        {
            bool show = tr.Badge is not null && now < tr.PillUntil && gitStatus;
            // Keep it while the pointer rests on it, so it can be read.
            if (!show && tr.Pill.Target > 0 && tr.Badge is not null && _pillRects.TryGetValue(id, out var r) && r.Contains(mouseX, mouseY))
            {
                show = true;
                tr.PillUntil = now + 600;
            }
            float want = show ? 1 : 0;
#pragma warning disable S1244 // Target only ever holds a value set here, so exact comparison is the point.
            if (tr.Pill.Target != want) tr.Pill.Set(want, now, anim * (show ? 1.2f : 2.5f));
#pragma warning restore S1244
        }
    }

    private bool SpinnerVisible(bool tabBarShown, bool gitStatus, Pane focused)
    {
        if (tabBarShown)
        {
            var tabs = window.Tabs;
            var items = tabs.Items;
            for (int i = 0; i < items.Count; i++)
                if (RepoBadge.Spins(TabBadge(ReferenceEquals(items[i], tabs.Active) ? focused : items[i].Focused, gitStatus))) return true;
        }
        foreach (var tr in scan.Tracks.All.Values)
            if (tr.Pill.Target > 0 && RepoBadge.Spins(tr.Badge)) return true;
        return false;
    }

    /// <summary>The repo pill in each visible pane's top-right corner (while it is flashed or hovered).</summary>
    public void DrawPills(in RepoPillFrame f, List<Pane> visible, long now)
    {
        _pillRects.Clear();
        if (!f.GitStatus) return;
        var th = f.Theme;
        foreach (var pane in visible)
        {
            if (scan.Tracks.Of(pane) is not { Badge: { } badge } tr) continue;
            float a = tr.Pill.Value(now) * pane.Appear.Value(now);
            if (a <= 0.001f) continue;
            RectF pr = pane.Rect.Value(now);
            float margin = th.S(8);
            float slide = (1 - Ease.OutCubic(a)) * th.S(-6);
            float right = RepoPillRight(th, pane, pr) - margin;
            var prompt = pane.Term.ViewOffset == 0 ? pane.Term.PromptRows : null; // scrolled back: the prompt isn't on screen
            float top = PillTop(pr, pr.Y + margin, RepoBadge.PillHeight(th), th.S(4), prompt, window.CellHeight);
            float w = RepoBadge.DrawPill(f.Dl, th, badge, new RepoBadge.PillAnchor(right, top + slide, pr.W - margin * 2), a, f.WindowFocused ? now : 0);
            if (w > 0) _pillRects[pane.Id] = new RectF(right - w, top, w, RepoBadge.PillHeight(th));
        }
    }

    /// <summary>The pane whose repo pill is under the point, as it was drawn last; null when none is.</summary>
    public Pane? PillAt(float x, float y)
    {
        foreach (var (id, rect) in _pillRects)
            if (rect.Contains(x, y)) return window.FindPane(id);
        return null;
    }

    /// <summary>
    /// Where the repo pill's top goes: <paramref name="usual"/> (the pane's corner), or just below the prompt being typed
    /// at (<paramref name="prompt"/>: its screen rows) when the pill would lie over those rows. The prompt's first row
    /// reaches the pane's right edge (its right-hand segments), and in a new pane it is the first row: the pill would sit
    /// on it. The usual place too when there is no room below the prompt.
    /// </summary>
    internal static float PillTop(RectF pane, float usual, float height, float gap, (int First, int Last)? prompt, int cellHeight)
    {
        if (prompt is not var (first, last)) return usual;
        float promptTop = pane.Y + first * cellHeight, promptBottom = pane.Y + (last + 1) * cellHeight;
        if (usual >= promptBottom || usual + height <= promptTop) return usual;
        float below = promptBottom + gap;
        return below + height <= pane.Bottom ? below : usual;
    }

    /// <summary>
    /// Right edge for the repo pill (the caller keeps its margin from it): the pane's, or left of the agent status box and
    /// the curve that joins it to the pane's top edge, when the box is in the same corner. The box was drawn earlier in
    /// this frame (Agents/WindowAgents.cs, Ui/AgentCornerBox.cs).
    /// </summary>
    private static float RepoPillRight(Theme th, Pane pane, RectF paneRect)
    {
        if (pane.Agent.BoxRect is not { W: > 0 } box) return paneRect.Right;
        return box.X - AgentCornerBox.Radius(th) - th.S(4) + th.S(8);
    }
}
