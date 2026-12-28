using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Pty;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>One server as the list shows it (texts prepared by the caller). <paramref name="Reach"/>: from where it can be reached when that is more than this computer.</summary>
internal sealed record ServerRow(int PaneId, int Port, string Name, string Reach, string Place, string Directory, string Host = PanePort.Localhost)
{
    public string PortText { get; } = $"port {Port}";
}

/// <summary>
/// Running Servers…: the TCP ports the programs in every window's panes listen on, with the program, its tab and its
/// directory. Enter (or a click) opens one in the browser, g goes to its pane, c copies its address. Rows arrive from
/// the background; drawing never waits for them.
/// </summary>
internal sealed class ServersOverlay
{
    private static readonly string[] EnterKey = ["↵"], GoKey = ["g"], CopyKey = ["c"], RefreshKey = ["r"], EscKey = ["esc"];

    private List<ServerRow>? _rows; // null: nothing found out yet
    private bool _failed;
    private int _selected, _firstShown;
    private bool _open;
    private Tween _visible = new(0), _highlight = new(0);
    private float _animMs = 160;
    private RectF _list, _panel;
    private float _rowH;

    /// <summary>Enter or a click, g and c on a row; r.</summary>
    public Action<ServerRow>? Browse, Jump, Copy;
    public Action? Refresh;

    public bool IsOpen => _open;
    /// <summary>Not simply while open: nothing moves then, and <see cref="WindowFeatures.WindowServers.WakeMs"/> times the next look.</summary>
    public bool IsAnimating(long now) => _visible.IsAnimating(now) || _highlight.IsAnimating(now);
    public ServerRow? Selected => _rows is { } rows && _selected < rows.Count ? rows[_selected] : null;
    private int Count => _rows?.Count ?? 0;

    /// <summary>The line in place of rows: still looking, nothing found, or no answer from the system. Null with rows.</summary>
    public string? Message
    {
        get
        {
            if (_failed) return "Can't read this computer's listening ports";
            if (_rows is null) return "Looking for servers…";
            return _rows.Count == 0 ? "No program in your panes is listening on a port" : null;
        }
    }

    public void Open(Theme th, long now)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _rows = null;
        _failed = false;
        _selected = 0;
        _highlight.Snap(0);
        _visible.Set(1, now, _animMs);
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    /// <summary>What the last look found, keeping the selection on the same server; null: the system didn't answer.</summary>
    public void SetRows(List<ServerRow>? rows)
    {
        var current = Selected;
        _failed = rows is null;
        _rows = rows ?? [];
        int i = current is null ? -1 : _rows.FindIndex(r => r.PaneId == current.PaneId && r.Port == current.Port);
        int selected = Math.Clamp(i >= 0 ? i : _selected, 0, Math.Max(0, _rows.Count - 1));
        if (selected != _selected) _highlight.Snap(selected);
        _selected = selected;
    }

    /// <summary>Key handling: every key is consumed while open. <paramref name="plain"/>: no Ctrl, Alt or Super is held, so Ctrl+C isn't c.</summary>
    public void HandleKey(uint key, bool plain, long now)
    {
        switch (key)
        {
            case Sdl.K_ESCAPE: Close(now); break;
            case Sdl.K_UP: Select(_selected - 1, now); break;
            case Sdl.K_DOWN or Sdl.K_TAB: Select(_selected + 1, now); break;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Run(Browse); break;
            case var _ when plain: HandleLetter(key, now); break;
        }
    }

    private void HandleLetter(uint key, long now)
    {
        switch (key)
        {
            case 'k': Select(_selected - 1, now); break;
            case 'j': Select(_selected + 1, now); break;
            case 'g': Run(Jump); break;
            case 'c': Run(Copy); break;
            case 'r': Refresh?.Invoke(); break;
        }
    }

    private void Run(Action<ServerRow>? action)
    {
        if (Selected is { } row) action?.Invoke(row);
    }

    public void HandleMouseDown(float x, float y, long now)
    {
        if (!_panel.Contains(x, y)) { Close(now); return; }
        if (RowAt(x, y) is not { } i) return;
        Select(i, now);
        Run(Browse);
    }

    public void HandleMouseMove(float x, float y, long now)
    {
        if (RowAt(x, y) is { } i && i != _selected) Select(i, now);
    }

    /// <summary>The wheel moves the selection, without going round at the ends.</summary>
    public void HandleWheel(int lines, long now)
    {
        if (Count > 0) Select(Math.Clamp(_selected - lines, 0, Count - 1), now);
    }

    private int? RowAt(float x, float y)
    {
        if (!_list.Contains(x, y) || _rowH <= 0) return null;
        int i = (int)((y - _list.Y) / _rowH) + _firstShown;
        return i >= 0 && i < Count ? i : null;
    }

    private void Select(int i, long now)
    {
        if (Count == 0) return;
        _selected = (i % Count + Count) % Count;
        _highlight.Set(_selected, now, _animMs * 0.6f);
    }

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f) return;
        dl.Rect(window, 0x000000, 0.28f * v);

        float px = th.UiPx;
        float rowH = MathF.Round(px * 3.2f), headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        float width = MathF.Round(Widgets.FitWidth(px * 48, th.S(420), window.W - th.S(48)));
        int shown = Math.Clamp(Count, 1, Math.Max(1, (int)((window.H * 0.7f - headerH - footerH) / rowH)));
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + window.H * 0.12f + slide), width, headerH + shown * rowH + th.S(12) + footerH);
        _panel = panel;
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18);
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(Icons.Server, x, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Running Servers", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);

        var list = new RectF(panel.X, panel.Y + headerH + th.S(6), panel.W, shown * rowH);
        _list = list;
        _rowH = rowH;
        dl.PushClip(list);
        if (Message is { } message)
        {
            string text = dl.Ellipsize(message, px, list.W - 2 * pad);
            dl.Text(text, list.X + (list.W - dl.Measure(text, px)) / 2, Widgets.Baseline(dl, px, list.Y, rowH), px, th.Muted, v);
        }
        else DrawRows(dl, th, list, shown, v, now);
        dl.PopClip();

        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, Widgets.Baseline(dl, px * 0.82f, fy, footerH), v, th.S(16));
        if (Count > 0)
        {
            hints.Add(EnterKey, "open in browser");
            hints.Add(GoKey, "go to pane");
            hints.Add(CopyKey, "copy address");
        }
        hints.Add(RefreshKey, "refresh");
        hints.Add(EscKey, "close");
    }

    private void DrawRows(DrawList dl, Theme th, RectF list, int shown, float v, long now)
    {
        _firstShown = Math.Clamp(_selected - shown + 1, 0, Math.Max(0, Count - shown));
        float hy = list.Y + (_highlight.Value(now) - _firstShown) * _rowH;
        dl.RoundRect(new RectF(list.X + th.S(8), hy + th.S(2), list.W - th.S(16), _rowH - th.S(4)), th.S(8), th.Accent, 0.14f * v);
        for (int i = _firstShown; i < Math.Min(Count, _firstShown + shown); i++)
            DrawRow(dl, th, _rows![i], new RectF(list.X, list.Y + (i - _firstShown) * _rowH, list.W, _rowH), v);
    }

    /// <summary>One server in <paramref name="rect"/> (the list's width): name and port, from where it can be reached on the right, then its tab and directory.</summary>
    private static void DrawRow(DrawList dl, Theme th, ServerRow row, RectF rect, float v)
    {
        float px = th.UiPx, small = px * 0.85f, pad = th.S(18);
        float l1 = MathF.Round(rect.Y + rect.H * 0.42f), l2 = MathF.Round(rect.Y + rect.H * 0.80f);
        float x = rect.X + pad + th.S(6), right = rect.Right - pad;

        float reachW = row.Reach.Length > 0 ? dl.Measure(row.Reach, small) : 0;
        if (reachW > 0) dl.Text(row.Reach, right - reachW, l1, small, th.Warning, v);
        float portW = dl.Measure(row.PortText, small);
        float nameW = dl.Text(dl.Ellipsize(row.Name, px, right - reachW - portW - th.S(26) - x), x, l1, px, th.PanelFg, v, FontStyle.Bold);
        dl.Text(row.PortText, x + nameW + th.S(10), l1, small, th.Accent, v);

        float sx = x + dl.Text(row.Place, x, l2, small, th.Muted, v);
        if (row.Directory.Length == 0) return;
        sx += dl.Text("  ·  ", sx, l2, small, th.Muted, v * 0.6f);
        dl.Text(dl.EllipsizeMiddle(row.Directory, small, right - sx), sx, l2, small, Colors.Mix(th.PanelFg, th.Muted, 0.35f), v); // the end tells worktrees apart
    }
}
