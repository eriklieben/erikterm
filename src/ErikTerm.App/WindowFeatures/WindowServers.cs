using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Pty;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>What <see cref="WindowServers"/> needs from its window: TermWindow implements it, tests use a fake.</summary>
internal interface IServersWindow : IWindowChrome
{
    /// <summary>The key bindings: the list's own key closes it again.</summary>
    Dictionary<KeyChord, ActionSpec> ServerKeys { get; }
    string[] ShortcutFor(ActionSpec action);
    /// <summary>The list is opening: the menus and pop-ups it replaces close.</summary>
    void CloseOverlaysForServers(long now);
    /// <summary>Runs <paramref name="work"/> off the main thread, then <paramref name="then"/> on it (null when it threw).</summary>
    void RunInBackground<T>(Func<T?> work, Action<T?> then, bool wake = false) where T : class;
    /// <summary>The panes of every window whose program runs, with where each is.</summary>
    List<ServerPane> ServerPanes();
    /// <summary>Shows a pane, in whichever window has it now; false when it is gone.</summary>
    bool JumpToPane(int paneId);
    void OpenLink(string url);
    void CopyText(string text, string what);
}

/// <summary>
/// Running Servers… for one window (<see cref="ServersOverlay"/>): what the programs in every window's panes listen on
/// (<see cref="PaneServers"/>). It looks only while the list is open, in the background, one look at a time and
/// <see cref="RefreshMs"/> after the last one; closed, it costs nothing.
/// TermWindow forwards its hook points here: the action, keys, text, mouse, tick, drawing and the palette.
/// </summary>
internal sealed class WindowServers(IServersWindow window, Func<IReadOnlyList<PaneProcess>, List<PaneServer>?>? find = null)
{
    public const string Action = "RunningServers";
    internal const int RefreshMs = 2000;

    private readonly Func<IReadOnlyList<PaneProcess>, List<PaneServer>?> _find = find ?? PaneServers.Find;
    private readonly ServersOverlay _overlay = new();
    private bool _looking;
    private long _nextAt;

    private static long Now => Environment.TickCount64;

    public bool IsOpen => _overlay.IsOpen;
    public bool IsAnimating(long now) => _overlay.IsAnimating(now);
    internal ServersOverlay Overlay => _overlay;

    public void Draw(DrawList dl, Theme overlayTheme, RectF area, long now) => _overlay.Draw(dl, overlayTheme, area, now);

    public void Close(long now) => _overlay.Close(now);

    /// <summary>Hook from Execute: RunningServers. Its own key closes it again.</summary>
    public void Open(long now)
    {
        if (_overlay.IsOpen) { _overlay.Close(now); return; }
        window.CloseOverlaysForServers(now);
        _overlay.Browse ??= Browse;
        _overlay.Copy ??= row => window.CopyText(PaneServers.Url(row.Host, row.Port), "Copied address");
        _overlay.Jump ??= Jump;
        _overlay.Refresh ??= () => _nextAt = 0; // the next tick
        _overlay.Open(window.Theme, now);
        _nextAt = now;
        Tick(now);
        window.Redraw();
    }

    private void Browse(ServerRow row)
    {
        if (!PaneServers.CanBrowse(row.Host))
        {
            window.Toast(ToastKind.Error, "A browser can't open a link-local address", "c copies it");
            return;
        }
        _overlay.Close(Now);
        window.OpenLink(PaneServers.Url(row.Host, row.Port));
    }

    private void Jump(ServerRow row)
    {
        _overlay.Close(Now);
        if (!window.JumpToPane(row.PaneId)) window.Toast(ToastKind.Error, "That pane is closed");
    }

    /// <summary>Hook from Tick: while the list is open, another look once the last one is <see cref="RefreshMs"/> old.</summary>
    public void Tick(long now)
    {
        if (!_overlay.IsOpen || _looking || now < _nextAt) return;
        _looking = true;
        var panes = window.ServerPanes();
        var processes = panes.ConvertAll(p => p.Process);
        window.RunInBackground(() => _find(processes), found =>
        {
            _looking = false;
            _nextAt = Now + RefreshMs;
            if (!_overlay.IsOpen) return;
            _overlay.SetRows(found is null ? null : Rows(found, panes));
            window.Redraw();
        }, wake: true);
    }

    /// <summary>Hook from the event loop: when the next look is due.</summary>
    public int WakeMs(long now) => _overlay.IsOpen && !_looking ? (int)Math.Clamp(_nextAt - now, 0, RefreshMs) : int.MaxValue;

    internal static List<ServerRow> Rows(List<PaneServer> found, List<ServerPane> panes)
    {
        var places = new Dictionary<int, string>();
        foreach (var pane in panes) places[pane.Process.PaneId] = pane.Place;
        return found.ConvertAll(s => new ServerRow(s.Port.PaneId, s.Port.Port, s.Name, Reach(s.Port), places.GetValueOrDefault(s.Port.PaneId, ""), s.Directory, s.Port.Host));
    }

    /// <summary>From where a server can be reached, when that is more than this computer.</summary>
    internal static string Reach(PanePort port) => port.Scope switch
    {
        ListenScope.AllInterfaces => "all interfaces",
        ListenScope.OneAddress => $"on {port.Address}",
        _ => "",
    };

    // ---- Input --------------------------------------------------------------------------------------------------

    /// <summary>Hook from OnKeyDown. True: the list is open and took the key.</summary>
    public bool KeyDown(uint key, ushort mod, long now)
    {
        if (!_overlay.IsOpen) return false;
        if (KeyNames.Chord(key, mod) is { } chord && window.ServerKeys.TryGetValue(chord, out var action) && action.Name == Action) _overlay.Close(now);
        else _overlay.HandleKey(key, (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI)) == 0, now);
        window.SuppressText = true;
        window.Redraw();
        return true;
    }

    /// <summary>Hook from OnTextInput: the list has no text field.</summary>
    public bool TextInput() => _overlay.IsOpen;

    public bool MouseDown(float x, float y, long now)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleMouseDown(x, y, now);
        window.Redraw();
        return true;
    }

    public bool MouseMove(float x, float y, long now)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleMouseMove(x, y, now);
        window.Redraw();
        return true;
    }

    public bool Wheel(int lines, long now)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleWheel(lines, now);
        window.Redraw();
        return true;
    }

    /// <summary>Palette hook: Running Servers….</summary>
    public void AddCommands(List<Command> list)
    {
        if (!ListeningPorts.Supported || !ActionSpec.TryParse(Action, out var spec, out _)) return;
        list.Add(new Command
        {
            Id = Action, Category = "", Title = "Running Servers…", Icon = Icons.Server, Action = spec, Shortcut = window.ShortcutFor(spec),
            Detail = "ports the programs in your panes listen on",
        });
    }
}
