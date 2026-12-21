using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.Agents;

/// <summary>What <see cref="WindowAgentSessions"/> needs from its window: TermWindow implements it, tests use a fake.</summary>
internal interface IAgentSessionsWindow : IWindowChrome
{
    /// <summary>The agent's executable can be found the way a pane would start it.</summary>
    bool AgentProgramFound(string program);

    /// <summary>
    /// Starts <paramref name="argv"/> in <paramref name="directory"/>, in a new split next to the focused pane or in a new
    /// tab called <paramref name="title"/>; the pane's shell follows when it exits. Null when it started, else why not.
    /// </summary>
    string? ResumeSession(string[] argv, string directory, string title, bool newTab);
}

/// <summary>
/// The Agent Sessions browser of one window (palette: Agent Sessions…). Opening it starts a background scan of the agents'
/// session files (<see cref="AgentSessionCatalog"/>, shared by every window) and shows the last scan's list at once
/// while it runs. Enter resumes the selected session with the agent's own resume command (<see cref="AgentResume"/>) in
/// a split, Shift+Enter in a new tab; a session that is open in a pane right now is jumped to instead of started twice.
/// <para>
/// Keys: arrows move, <c>/</c> or any typed character filters by title or folder, Backspace edits the filter, <c>d</c>
/// shows the details, Tab switches between the focused pane's repository and every folder, Esc closes the details, then
/// the filter, then the browser. <see cref="WindowAgents{TPane}"/> forwards its overlay hooks here.
/// </para>
/// </summary>
internal sealed class WindowAgentSessions(IAgentSessionsWindow window, AgentSessionCatalog catalog, ResumedSessions? resumed = null,
    AgentModelUsageCatalog? models = null)
{
    private const ushort Shift = Sdl.KMOD_SHIFT;
    private const ushort Command = Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI;

    private readonly AgentSessionsOverlay _overlay = new();
    private Task<IReadOnlyList<PastSession>>? _scan;
    /// <summary>The details' session (its file) and the read of its models.</summary>
    private string? _modelsFile;
    private Task<ModelUsageSnapshot?>? _modelRead;
    private Func<string, double?>? _recorded;

    /// <summary>Shows the pane that has the session open right now; false when none has.</summary>
    public Func<string, bool>? JumpToOpen { get; set; }

    public AgentSessionBrowser Browser => _overlay.Browser;
    public bool IsOpen => _overlay.IsOpen;
    public bool IsAnimating(long now) => _overlay.IsAnimating(now);

    /// <summary>
    /// Opens the browser for the focused pane's <paramref name="directory"/> (null: unknown, then every session is shown).
    /// <paramref name="openIds"/> are the sessions running in panes now; <paramref name="recorded"/> looks up what
    /// erikterm recorded a session spending.
    /// </summary>
    public void Open(string? directory, IEnumerable<string> openIds, Func<string, double?> recorded, long now)
    {
        string? repo = directory is not null ? PastSessionFiles.RepoKey(directory) : null;
        Browser.Open(directory, repo, openIds);
        _overlay.Recorded = recorded;
        _recorded = recorded;
        ForgetModels();
        if (catalog.Last.Count > 0) Browser.Load(catalog.Last); // the last scan's list right away; this one refreshes it
        _scan = catalog.ScanAsync();
        _overlay.Loading = true;
        _overlay.Open(window.Theme, now);
        Poll();
    }

    public void Close(long now)
    {
        _overlay.Close(now);
        _overlay.Loading = false;
        _scan = null;
        ForgetModels();
    }

    private void ForgetModels()
    {
        _modelsFile = null;
        _modelRead = null;
        _overlay.DetailModels = null;
        _overlay.DetailSwitches = null;
        _overlay.ModelsLoading = false;
    }

    /// <summary>
    /// The details' models: a read starts when the details show a session they haven't read yet, and its result is taken
    /// once it is there. A Claude Code session's total (what erikterm recorded) is split over its models.
    /// </summary>
    private void PollModels()
    {
        if (models is null) return;
        if (Browser.Details && Browser.Current is { } s && s.File != _modelsFile)
        {
            _modelsFile = s.File;
            _overlay.DetailModels = null;
            _overlay.DetailSwitches = null;
            _overlay.ModelsLoading = true;
            _modelRead = models.ReadAsync(s.Agent, s.Id, s.File);
        }
        if (_modelRead is not { IsCompleted: true } read) return;
        _modelRead = null;
        _overlay.ModelsLoading = false;
        var current = Browser.Current;
        if (read.IsCompletedSuccessfully && read.Result is { } usage && current is not null && current.File == _modelsFile)
        {
            _overlay.DetailModels = ModelCosts.Of(current.Agent, usage, _recorded?.Invoke(current.Id));
            _overlay.DetailSwitches = ModelCosts.Switches(usage.Fusion, ModelCosts.Names(usage));
        }
        window.Redraw();
    }

    /// <summary>Takes the scan's result once it is there (called each frame while it runs: the spinner keeps frames coming).</summary>
    public void Poll()
    {
        if (_scan is not { IsCompleted: true } scan) return;
        _scan = null;
        _overlay.Loading = false;
        if (scan.IsCompletedSuccessfully) Browser.Load(scan.Result);
        else Browser.Load(Browser.Loaded ? Browser.Shown : []);
        window.Redraw();
    }

    public void Draw(DrawList dl, Theme th, RectF area, long now)
    {
        Poll();
        PollModels();
        _overlay.Draw(dl, th, area, now);
    }

    /// <summary>
    /// A key while the browser is open: all of them are taken. A printable key that isn't a command here is left to its
    /// text event (<see cref="Text"/>), which goes to the filter.
    /// </summary>
    public void Key(uint key, ushort mod, long now)
    {
        bool shift = (mod & Shift) != 0, command = (mod & Command) != 0;
        window.SuppressText = true;
        switch (key)
        {
            case Sdl.K_ESCAPE:
                if (Browser.Escape()) Close(now);
                break;
            case Sdl.K_UP: Move(-1, now); break;
            case Sdl.K_DOWN: Move(1, now); break;
            case Sdl.K_PAGEUP: Move(-AgentSessionBrowser.PageRows, now); break;
            case Sdl.K_PAGEDOWN: Move(AgentSessionBrowser.PageRows, now); break;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Resume(shift, now); break;
            case Sdl.K_TAB: Browser.ToggleScope(); _overlay.Moved(now); break;
            case Sdl.K_BACKSPACE: Browser.Backspace(); _overlay.Moved(now); break;
            case 'd' when !shift && !command && !Browser.Filtering: Browser.ToggleDetails(); break;
            case '/' when !command && !Browser.Filtering: Browser.StartFilter(); break;
            default: window.SuppressText = command; break; // typed text arrives as its own event
        }
        window.Redraw();
    }

    /// <summary>Typed text: the filter.</summary>
    public void Text(string text, long now)
    {
        if (text.Length == 0 || text.Any(char.IsControl)) return;
        if (text == "/" && !Browser.Filtering) Browser.StartFilter(); // a layout where / needs Shift
        else Browser.Type(text);
        _overlay.Moved(now);
        window.Redraw();
    }

    private void Move(int delta, long now)
    {
        Browser.Move(delta);
        _overlay.Moved(now);
    }

    public void MouseMove(float x, float y, long now)
    {
        int row = _overlay.RowAt(x, y);
        if (row < 0 || row == Browser.Selected) return;
        Browser.Select(row);
        _overlay.Moved(now);
        window.Redraw();
    }

    /// <summary>A click on a row resumes it (the pointer already selected it); one outside the panel closes the browser.</summary>
    public void MouseDown(float x, float y, long now)
    {
        int row = _overlay.RowAt(x, y);
        if (row >= 0)
        {
            Browser.Select(row);
            Resume(newTab: false, now);
        }
        else if (!_overlay.InPanel(x, y)) Close(now);
        window.Redraw();
    }

    /// <summary>The selected session: jumped to when a pane has it open, else started; the browser closes when it worked.</summary>
    private void Resume(bool newTab, long now)
    {
        if (Browser.Current is not { } session) return;
        if (JumpToOpen?.Invoke(session.Id) == true)
        {
            Close(now);
            return;
        }
        if (Start(session, newTab) is { } problem)
        {
            window.Toast(ToastKind.Error, "Couldn't resume the session", problem);
            return;
        }
        Close(now);
    }

    /// <summary>
    /// <paramref name="argv"/>, with the session's profile folder set (<see cref="PastSession.Home"/>) when it isn't the
    /// default one, so the agent finds it; null and why when that can't be done.
    /// </summary>
    internal static string[]? ResumeArgv(PastSession session, string[] argv, string? windowsErikterm, out string? error)
    {
        error = null;
        if (session.Home is not { } home) return argv;
        if (ErikTerm.Ui.AgentStatus.AgentProfile.HomeVariable(session.Agent) is not { } name)
        {
            error = $"{AgentSessionText.Agent(session.Agent)} can't resume from {home}";
            return null;
        }
        if (windowsErikterm is not null || home.Any(char.IsControl))
        {
            error = $"can't resume a session from {home} here";
            return null;
        }
        return ["env", $"{name}={home}", .. argv];
    }

    /// <summary>Starts the session's resume command; null when it started, else why it didn't.</summary>
    public string? Start(PastSession session, bool newTab)
    {
        if (!Directory.Exists(session.Directory)) return $"{session.Directory} no longer exists";
        if (AgentResume.Command(session.Agent, session.Id) is not { } argv) return $"{AgentSessionText.Agent(session.Agent)} has no resume command";
        if (!window.AgentProgramFound(argv[0])) return $"{argv[0]} isn't on PATH";
        if (ResumeArgv(session, argv, OperatingSystem.IsWindows() ? Environment.ProcessPath : null, out string? why) is not { } command) return why;
        argv = command;
        string title = AgentSessionText.Title(session);
        if (title.Length > 40) title = title[..39] + "…";
        if (window.ResumeSession(argv, session.Directory, title, newTab) is { } failure) return failure;
        resumed?.Add(session.Agent + "\n" + session.Id); // the "Resume N agents" pill won't start it a second time
        return null;
    }
}
