using ErikTerm.App.Native;
using ErikTerm.App.Notifications;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// The Notifications panel (palette: Notifications…, or the bar's "N unread" chip): the last
/// <see cref="NotificationCenter.Capacity"/> notifications of every window, grouped by place (Notifications/NotificationGroups.cs):
/// "Needs you" on top, then this window, then the others, each pane with its team under it.
/// <list type="bullet">
/// <item>Enter (or a click) jumps to the pane, Delete dismisses one, Shift+Delete / "Clear all" empties what is listed;</item>
/// <item>W / T (or the All windows / This window / This tab control) narrow it to this window or the open tab;</item>
/// <item>← / → fold and unfold the selected row's window;</item>
/// <item>V (or the header's view button) switches to the detail view: a short list on the left, and on the right the
///   selected notification with a map of its window, its panes as they look now (Ui/NotificationsPanelDetail.cs).</item>
/// </list>
/// Closing it marks what it listed read. Texts are plain (cleaned by the center) and drawn as such.
/// </summary>
internal sealed class NotificationsPanel
{
    private static readonly INotificationPlaces NoPlaces = new Nowhere();

    private readonly List<NotificationItem> _scratch = [];
    private readonly NotificationsPanelDetail _detail = new();
    private NotificationGroups _groups = new(NoPlaces);
    private List<NotificationLine> _lines = [];
    private int _selected = -1, _version = -1;
    private bool _open;
    private Tween _visible = new(0), _highlight = new(0);
    private float _animMs = 160;
    private long _refreshAt;
    private string _count = "";
    private NotificationScope? _tabScope;
    private INotificationPlaces? _places;

    // Laid out by the last Draw (hit tests and scrolling).
    private RectF _panel, _list, _clearRect, _viewRect;
    private readonly RectF[] _scopeRects = new RectF[3];
    private float[] _tops = [];
    private float _scroll, _listH;
    private int _hover = -1; // header control under the pointer: 0..2 scope, 3 view, 4 clear

    public NotificationCenter? Center;
    /// <summary>The window drawing the panel.</summary>
    public uint Viewer;
    public Action<NotificationItem>? Jump;
    /// <summary>The view was switched (V or the header button): the window remembers it for the session.</summary>
    public Action<NotificationView>? ViewChanged;

    /// <summary>Where panes are now (Host/ProcessNotifications.cs); unset, every pane counts as closed.</summary>
    public INotificationPlaces? Places
    {
        get => _places;
        set
        {
            if (ReferenceEquals(_places, value)) return;
            _places = value;
            _groups = new NotificationGroups(value ?? NoPlaces);
            _version = -1;
        }
    }

    public bool IsOpen => _open;
    public NotificationView View { get; private set; }
    public NotificationRange Range => _groups.Range;
    public bool IsAnimating(long now) => _visible.IsAnimating(now) || _highlight.IsAnimating(now);

    /// <summary>The lines as listed now (tests, and the detail view's selection).</summary>
    internal IReadOnlyList<NotificationLine> Lines => _lines;
    internal NotificationLine? Selected => _selected >= 0 && _selected < _lines.Count ? _lines[_selected] : null;

    public void Open(Theme th, long now, NotificationView view = NotificationView.Grouped)
    {
        _animMs = th.AnimationMs;
        _open = true;
        View = view;
        _groups.Range = NotificationRange.All;
        _groups.Folded.Clear();
        _visible.Set(1, now, _animMs);
        _scroll = 0;
        _selected = -1;
        Refresh(now);
        _highlight.Snap(Math.Max(0, _selected));
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
        if (Range == NotificationRange.All) Center?.MarkAllRead(); // you've seen the list
        else foreach (var it in _groups.Items.ToList()) Center?.MarkRead(it.Id); // and only this much of it
    }

    /// <summary>Panes moved or the open tab changed: the rows are placed anew on the next tick.</summary>
    public void PlacesChanged(NotificationScope? tabScope)
    {
        _tabScope = tabScope;
        _version = -1;
    }

    /// <summary>Hook from the window's tick while open: rebuilds the rows when the history changed (ages once a minute), and the detail's pane lines once a second.</summary>
    public bool Tick(long now)
    {
        if (!_open || Center is null) return false;
        bool detail = View == NotificationView.Detail && _detail.Sync(_places, Selected?.Item, now);
        if (Center.Version == _version && now < _refreshAt) return detail;
        Refresh(now);
        return true;
    }

    /// <summary>When the ages (or the detail's pane lines) need rewriting, for the event loop's sleep.</summary>
    public int WakeMs(long now)
    {
        if (!_open) return int.MaxValue;
        long at = View == NotificationView.Detail ? Math.Min(_refreshAt, _detail.RefreshAt) : _refreshAt;
        return (int)Math.Clamp(at - now, 1, int.MaxValue);
    }

    private void Refresh(long now)
    {
        if (Center is null) return;
        var current = Selected;
        _version = Center.Version;
        Center.Sorted(_scratch);
        _groups.Viewer = Viewer;
        _groups.TabScope = _tabScope;
        _refreshAt = now + _groups.Build(_scratch, now);
        _lines = [.. _groups.Lines];
        _selected = Reselect(current);
        _highlight.Snap(Math.Max(0, _selected));
        UpdateCount();
        if (View == NotificationView.Detail) _detail.Sync(_places, Selected?.Item, now);
    }

    /// <summary>The line to select after a rebuild: the same notification (or folded window), else the nearest selectable one.</summary>
    private int Reselect(NotificationLine? current)
    {
        int i = current is null ? -1 : _lines.FindIndex(l => l.Selectable && Same(l, current));
        if (i >= 0) return i;
        int from = Math.Clamp(_selected, 0, Math.Max(0, _lines.Count - 1));
        for (int d = 0; d < _lines.Count; d++)
        {
            if (from + d < _lines.Count && _lines[from + d].Selectable) return from + d;
            if (from - d >= 0 && _lines[from - d].Selectable) return from - d;
        }
        return -1;
    }

    private static bool Same(NotificationLine a, NotificationLine b) =>
        a.Item is not null ? ReferenceEquals(a.Item, b.Item) : b.Item is null && a.WindowId == b.WindowId;

    private void UpdateCount()
    {
        int waiting = _groups.Waiting, unread = _groups.Unread, listed = _groups.Listed;
        if (listed == 0) _count = "";
        else if (waiting == 0 && unread == 0) _count = $"{listed} read";
        else _count = NotificationText.Join(waiting > 0 ? $"{waiting} waiting" : "", unread > 0 ? $"{unread} unread" : "");
    }

    private void SetRange(NotificationRange range, long now)
    {
        if (_groups.Range == range) return;
        _groups.Range = range;
        Refresh(now);
    }

    private void ToggleRange(NotificationRange range, long now) => SetRange(Range == range ? NotificationRange.All : range, now);

    public void SwitchView(long now)
    {
        View = View == NotificationView.Grouped ? NotificationView.Detail : NotificationView.Grouped;
        ViewChanged?.Invoke(View);
        if (View == NotificationView.Detail) _detail.Sync(_places, Selected?.Item, now);
    }

    /// <summary>← folds the selected row's window; → (or Enter on a folded header) unfolds it.</summary>
    private void Fold(bool fold, long now)
    {
        if (Selected is not { } line) return;
        uint window = WindowOf(_selected);
        if (window == 0 || _groups.Folded.Contains(window) == fold) return;
        if (fold) _groups.Folded.Add(window);
        else _groups.Folded.Remove(window);
        Refresh(now);
        int header = _lines.FindIndex(l => l.WindowId == window);
        if (fold) _selected = header;
        else if (line.Item is null) _selected = header + 1 < _lines.Count ? _lines.FindIndex(header + 1, l => l.Selectable) : header;
        _highlight.Snap(Math.Max(0, _selected));
    }

    /// <summary>The window whose header the line is under (0: "Needs you").</summary>
    private uint WindowOf(int index)
    {
        for (int i = index; i >= 0; i--)
        {
            var l = _lines[i];
            if (l.WindowId != 0) return l.WindowId;
            if (l.Kind == NotificationLineKind.Section) return 0;
        }
        return 0;
    }

    public void HandleKey(uint key, ushort mod, long now)
    {
        bool shift = (mod & Sdl.KMOD_SHIFT) != 0;
        switch (key)
        {
            case Sdl.K_ESCAPE: Close(now); break;
            case Sdl.K_UP or 'k': Step(-1, now); break;
            case Sdl.K_DOWN or 'j' or Sdl.K_TAB: Step(1, now); break;
            case Sdl.K_LEFT or 'h': Fold(true, now); break;
            case Sdl.K_RIGHT or 'l': Fold(false, now); break;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Activate(_selected, now); break;
            case Sdl.K_DELETE or Sdl.K_BACKSPACE or 'd' when shift: ClearAll(now); break;
            case Sdl.K_DELETE or Sdl.K_BACKSPACE or 'd': Dismiss(_selected, now); break;
            case 't': ToggleRange(NotificationRange.Tab, now); break;
            case 'w': ToggleRange(NotificationRange.Window, now); break;
            case 'v': SwitchView(now); break;
        }
    }

    public void HandleMouseDown(float x, float y, long now)
    {
        if (HeaderControl(x, y) is int control and >= 0) { ClickControl(control, now); return; }
        if (View == NotificationView.Detail && DetailButton(x, y, now)) return;
        if (LineAt(x, y) is int i and >= 0)
        {
            if (View == NotificationView.Grouped || !_lines[i].Selectable) Activate(i, now);
            else Select(i, now);
            return;
        }
        if (!_panel.Contains(x, y)) Close(now);
    }

    private bool DetailButton(float x, float y, long now)
    {
        if (_detail.OverJump(x, y)) { Activate(_selected, now); return true; }
        if (!_detail.OverDismiss(x, y)) return false;
        Dismiss(_selected, now);
        return true;
    }

    private void ClickControl(int control, long now)
    {
        switch (control)
        {
            case < 3: SetRange((NotificationRange)control, now); break;
            case 3: SwitchView(now); break;
            default:
                if (_groups.Listed > 0) ClearAll(now);
                break;
        }
    }

    public void HandleMouseMove(float x, float y, long now)
    {
        _hover = HeaderControl(x, y) ?? -1;
        _detail.Hover(x, y);
        if (View == NotificationView.Detail) return; // the selection stays while the pointer goes to the buttons
        if (LineAt(x, y) is int i and >= 0 && i != _selected && _lines[i].Selectable) Select(i, now);
    }

    private int? HeaderControl(float x, float y)
    {
        for (int i = 0; i < _scopeRects.Length; i++) if (_scopeRects[i].Contains(x, y)) return i;
        if (_viewRect.Contains(x, y)) return 3;
        return _clearRect.Contains(x, y) ? 4 : null;
    }

    /// <summary>The line under the pointer, from the last draw; -1 when none.</summary>
    private int LineAt(float x, float y)
    {
        if (!_list.Contains(x, y)) return -1;
        float cy = y - _list.Y + _scroll;
        for (int i = 0; i < _lines.Count && i + 1 < _tops.Length; i++)
            if (cy >= _tops[i] && cy < _tops[i + 1]) return i;
        return -1;
    }

    private void Step(int delta, long now)
    {
        int n = _lines.Count;
        if (n == 0) return;
        int i = _selected;
        if (i < 0) i = delta > 0 ? -1 : 0;
        for (int k = 0; k < n; k++)
        {
            i = ((i + delta) % n + n) % n;
            if (_lines[i].Selectable) { Select(i, now); return; }
        }
    }

    private void Select(int i, long now)
    {
        if (i < 0 || i >= _lines.Count) return;
        _selected = i;
        _highlight.Set(i, now, _animMs * 0.6f);
        if (View == NotificationView.Detail) _detail.Sync(_places, Selected?.Item, now);
    }

    private void Activate(int i, long now)
    {
        if (i < 0 || i >= _lines.Count) return;
        var line = _lines[i];
        if (line.Item is not { } item)
        {
            if (line.WindowId == 0) return;
            _selected = i;
            Fold(!line.Folded, now); // a window header: Enter or a click folds and unfolds it
            return;
        }
        Center?.MarkRead(item.Id);
        Close(now);
        Jump?.Invoke(item);
    }

    private void Dismiss(int i, long now)
    {
        if (i < 0 || i >= _lines.Count || Center is null || _lines[i].Item is not { } item) return;
        Center.Remove(item.Id);
        Refresh(now);
    }

    /// <summary>"Clear all": the whole history, or just what is listed in the This window / This tab views.</summary>
    private void ClearAll(long now)
    {
        if (Range == NotificationRange.All) Center?.Clear();
        else foreach (var it in _groups.Items.ToList()) Center?.Remove(it.Id);
        Refresh(now);
    }

    // ---- Drawing ----------------------------------------------------------------------------------

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f) return;
        dl.Rect(window, 0x000000, 0.28f * v);

        float px = th.UiPx;
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        bool detail = View == NotificationView.Detail;
        float width = MathF.Round(Widgets.FitWidth(px * (detail ? 92 : 66), th.S(420), window.W - th.S(48)));
        float maxList = MathF.Max(px * 4, window.H * (detail ? 0.78f : 0.72f) - headerH - footerH);
        float contentH = Layout(th);
        _listH = detail ? MathF.Min(maxList, MathF.Max(px * 30, contentH)) : MathF.Min(maxList, MathF.Max(px * 2.5f, contentH));
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + window.H * (detail ? 0.08f : 0.1f) + slide), width,
            headerH + _listH + th.S(14) + footerH);
        _panel = panel;
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18);
        DrawHeader(dl, th, panel, headerH, pad, v);
        var body = new RectF(panel.X, panel.Y + headerH + th.S(7), panel.W, _listH);
        if (detail)
        {
            float listW = MathF.Round(MathF.Min(MathF.Max(px * 26, panel.W * 0.36f), panel.W * 0.45f));
            _list = new RectF(body.X, body.Y, listW, body.H);
            dl.Rect(new RectF(body.X + listW, body.Y - th.S(7), MathF.Max(1, th.S(1)), body.H + th.S(14)), th.Border, v);
            _detail.Draw(dl, th, new RectF(body.X + listW + th.S(22), body.Y + th.S(4), body.W - listW - th.S(22) - pad, body.H - th.S(4)), Selected, Viewer, v);
        }
        else _list = body;
        DrawLines(dl, th, _list, detail ? th.S(14) : pad, v, now);
        DrawFooter(dl, th, panel, footerH, pad, v);
    }

    /// <summary>Each line's top in the list (<see cref="_tops"/>, one more for the end); returns the whole height.</summary>
    private float Layout(Theme th)
    {
        if (_tops.Length != _lines.Count + 1) _tops = new float[_lines.Count + 1];
        float y = 0;
        for (int i = 0; i < _lines.Count; i++)
        {
            _tops[i] = y;
            y += NotificationsPanelLines.Height(th, _lines[i], i == 0);
        }
        _tops[_lines.Count] = y;
        return y;
    }

    /// <summary>Keeps the selected line in view, with the headers right above it when they fit.</summary>
    private void ScrollToSelected()
    {
        float total = _tops[^1];
        if (_selected >= 0 && _selected < _lines.Count)
        {
            int head = _selected;
            while (head > 0 && !_lines[head - 1].Selectable && _tops[_selected + 1] - _tops[head - 1] <= _listH) head--;
            if (_tops[head] < _scroll) _scroll = _tops[head];
            if (_tops[_selected + 1] > _scroll + _listH) _scroll = _tops[_selected + 1] - _listH;
        }
        _scroll = Math.Clamp(_scroll, 0, MathF.Max(0, total - _listH));
    }

    private void DrawLines(DrawList dl, Theme th, RectF list, float pad, float v, long now)
    {
        dl.PushClip(list);
        if (_lines.Count == 0) DrawEmpty(dl, th, list, v);
        else
        {
            ScrollToSelected();
            DrawHighlight(dl, th, list, v, now);
            bool compact = View == NotificationView.Detail;
            for (int i = 0; i < _lines.Count; i++)
            {
                float top = list.Y + _tops[i] - _scroll, h = _tops[i + 1] - _tops[i];
                if (top + h < list.Y || top > list.Bottom) continue;
                NotificationsPanelLines.Draw(dl, th, _lines[i], new RectF(list.X, top, list.W, h), pad, v, compact);
            }
        }
        dl.PopClip();
    }

    /// <summary>The selection, sliding between lines of different heights; waiting rows in the attention color.</summary>
    private void DrawHighlight(DrawList dl, Theme th, RectF list, float v, long now)
    {
        if (_selected < 0) return;
        float f = Math.Clamp(_highlight.Value(now), 0, _lines.Count - 1);
        int a = (int)f;
        int b = Math.Min(a + 1, _lines.Count - 1);
        float t = f - a;
        float top = _tops[a] + (_tops[b] - _tops[a]) * t;
        float h = (_tops[a + 1] - _tops[a]) + ((_tops[b + 1] - _tops[b]) - (_tops[a + 1] - _tops[a])) * t;
        var r = new RectF(list.X + th.S(8), list.Y + top - _scroll + th.S(1), list.W - th.S(16), h - th.S(2));
        uint color = _lines[_selected].Attention ? NotificationsPanelLines.Attention(th) : th.Accent;
        dl.RoundRect(r, th.S(7), color, 0.15f * v);
        if (View == NotificationView.Detail) dl.RoundedOutline(r, th.S(7), MathF.Max(1, th.S(1)), color, 0.6f * v);
    }

    private void DrawEmpty(DrawList dl, Theme th, RectF list, float v)
    {
        float px = th.UiPx;
        string msg = Range switch
        {
            NotificationRange.Tab => "No notifications on this tab",
            NotificationRange.Window => "No notifications in this window",
            _ => "No notifications",
        };
        float mw = dl.Measure(msg, px);
        dl.Text(msg, list.X + (list.W - mw) / 2, Widgets.Baseline(dl, px, list.Y, MathF.Min(list.H, px * 2.5f)), px, th.Muted, v);
    }

    private void DrawHeader(DrawList dl, Theme th, RectF panel, float headerH, float pad, float v)
    {
        float px = th.UiPx;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(Icons.Bell, x, hb, px * 1.1f, th.Accent, v) + th.S(12);
        x += dl.Text("Notifications", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold) + th.S(12);
        if (_count.Length > 0) x += dl.Text(_count, x, hb, px * 0.85f, th.Muted, v) + th.S(12);

        // On the right: Clear all, the view button, the All windows / This window / This tab control.
        float sp = px * 0.85f;
        float ch = MathF.Round(dl.MetricsFor(sp).Height * 1.5f), cy = MathF.Round(panel.Y + (headerH - ch) / 2);
        var row = new ControlRow(cy, ch, sp, v);
        float right = DrawClearButton(dl, th, panel.Right - pad, row);
        right = DrawViewButton(dl, th, x, right, row);
        DrawScopeControl(dl, th, x, right, cy, ch, v);
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
    }

    /// <summary>Where the header's buttons sit: their top and height, their text size and the panel's opacity.</summary>
    private readonly record struct ControlRow(float Cy, float Ch, float Sp, float Alpha);

    /// <summary>Returns where the header's right side continues.</summary>
    private float DrawClearButton(DrawList dl, Theme th, float right, ControlRow row)
    {
        var (cy, ch, sp, v) = row;
        if (_groups.Listed == 0)
        {
            _clearRect = default;
            return right;
        }
        string clear = Range switch { NotificationRange.Tab => "Clear tab", NotificationRange.Window => "Clear window", _ => "Clear all" };
        float cw = MathF.Round(dl.Measure(clear, sp) + th.S(20));
        _clearRect = new RectF(right - cw, cy, cw, ch);
        Button(dl, th, _clearRect, clear, _hover == 4, v);
        return _clearRect.X - th.S(10);
    }

    /// <summary>The switch to the other view; left out when the header is too narrow (V still switches).</summary>
    private float DrawViewButton(DrawList dl, Theme th, float left, float right, ControlRow row)
    {
        var (cy, ch, sp, v) = row;
        string label = View == NotificationView.Grouped ? "Detail view" : "List view";
        float w = MathF.Round(dl.Measure(label, sp) + th.S(20) + sp * 1.3f);
        if (right - w <= left) { _viewRect = default; return right; }
        _viewRect = new RectF(right - w, cy, w, ch);
        Button(dl, th, _viewRect, "", _hover == 3, v);
        float b = Widgets.Baseline(dl, sp, cy, ch);
        float x = _viewRect.X + th.S(10);
        x += dl.Glyph(View == NotificationView.Grouped ? Icons.Layout : Icons.SelectAll, x, b, sp, th.Muted, v) + sp * 0.4f;
        dl.Text(label, x, b, sp, th.PanelFg, v);
        return _viewRect.X - th.S(10);
    }

    private static void Button(DrawList dl, Theme th, RectF r, string label, bool hover, float v)
    {
        float sp = th.UiPx * 0.85f;
        dl.Panel(r, th.S(6), Colors.Mix(th.PanelBg, th.PanelFg, hover ? 0.15f : 0.07f), v, th.Border, v);
        if (label.Length > 0) dl.Text(label, r.X + th.S(10), Widgets.Baseline(dl, sp, r.Y, r.H), sp, th.PanelFg, v);
    }

    /// <summary>All windows / This window / This tab, right-aligned at <paramref name="right"/> when they fit after <paramref name="left"/>.</summary>
    private void DrawScopeControl(DrawList dl, Theme th, float left, float right, float cy, float ch, float v)
    {
        float sp = th.UiPx * 0.85f, total = 0;
        Span<float> widths = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            widths[i] = MathF.Round(dl.Measure(ScopeLabels[i], sp) + th.S(20));
            total += widths[i];
        }
        if (right - total <= left)
        {
            Array.Clear(_scopeRects); // a narrow window: W and T still narrow it
            return;
        }
        float x = right - total;
        dl.Panel(new RectF(x, cy, total, ch), th.S(6), Colors.Mix(th.PanelBg, th.PanelFg, 0.05f), v, th.Border, v);
        for (int i = 0; i < 3; i++)
        {
            _scopeRects[i] = new RectF(x, cy, widths[i], ch);
            ScopeSegment(dl, th, _scopeRects[i], ScopeLabels[i], (int)Range == i, _hover == i, v);
            x += widths[i];
        }
    }

    private void DrawFooter(DrawList dl, Theme th, RectF panel, float footerH, float pad, float v)
    {
        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        float fb = Widgets.Baseline(dl, th.UiPx * 0.82f, fy, footerH);
        dl.PushClip(new RectF(panel.X, fy, panel.W - pad, footerH));
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, fb, v, th.S(16));
        hints.Add(Arrows, "move");
        hints.Add(FoldKeys, "fold");
        hints.Add(Enter, "jump");
        hints.Add(Del, "dismiss");
        hints.Add(WindowKey, Range == NotificationRange.Window ? "all windows" : "this window");
        hints.Add(TabKey, Range == NotificationRange.Tab ? "all windows" : "this tab");
        hints.Add(ViewKey, View == NotificationView.Grouped ? "detail view" : "list view");
        hints.Add(Esc, "close");
        dl.PopClip();
    }

    private static readonly string[] ScopeLabels = ["All windows", "This window", "This tab"];
    private static readonly string[] Arrows = ["↑", "↓"], FoldKeys = ["←", "→"], Enter = ["↵"], Del = ["del"], Esc = ["esc"],
        TabKey = ["t"], WindowKey = ["w"], ViewKey = ["v"];

    /// <summary>One segment of the scope control: filled when <paramref name="on"/>, lighter on <paramref name="hover"/>.</summary>
    private static void ScopeSegment(DrawList dl, Theme th, RectF r, string label, bool on, bool hover, float a)
    {
        float px = th.UiPx * 0.85f;
        if (on) dl.RoundRect(r, th.S(6), Colors.Mix(th.PanelBg, th.Accent, 0.32f), a);
        else if (hover) dl.RoundRect(r, th.S(6), Colors.Mix(th.PanelBg, th.PanelFg, 0.12f), a);
        dl.Text(label, r.X + th.S(10), Widgets.Baseline(dl, px, r.Y, r.H), px, on ? th.PanelFg : th.Muted, a);
    }

    /// <summary>Without <see cref="Places"/>: no pane is anywhere (every row counts as closed).</summary>
    private sealed class Nowhere : INotificationPlaces
    {
        public int TabOf(int paneId) => 0;
        public int LeadOf(int paneId) => 0;
        public PanePlace? PlaceOf(int paneId) => null;
        public string WindowNote(uint windowId) => "";
        public bool WindowOpen(uint windowId) => false;
        public PaneMap? MapOf(int paneId) => null;
    }
}
