using ErikTerm.App.Integrations;
using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Issues &amp; PRs: pull requests waiting for your review, your own pull requests with their checks, and the issues and
/// work items assigned to you, a section each, in the look of the Agents list; GitHub's and Azure DevOps' items side by
/// side, newest first, a team's marked "team". ↑/↓ move, <c>/</c> filters, Enter opens
/// (<see cref="Activate"/>), <c>n</c> starts a worktree (<see cref="NewWorktree"/>), <c>o</c> opens the browser
/// (<see cref="Browse"/>), <c>r</c> refreshes, Esc closes. The fetch runs elsewhere (WindowFeatures/WindowInbox.cs):
/// this shows a ring spinner while one runs, the items as each provider's come, and a quiet line per provider that couldn't.
/// </summary>
internal sealed class InboxOverlay
{
    /// <summary>A row: a section's heading (<see cref="Item"/> null; <see cref="WorkItems"/>: it holds work items) or an item.</summary>
    internal readonly record struct Line(InboxItem? Item, string Section, int Count, bool WorkItems = false);

    private const string Separator = "  ·  ";
    private const string TeamMark = "team", DraftMark = "draft";

    /// <summary>Each provider's last report, by <see cref="InboxReport.Provider"/>.</summary>
    private readonly Dictionary<string, InboxReport> _reports = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadingFor = new(StringComparer.Ordinal);
    private readonly List<Line> _lines = [];
    private int _selected = -1;
    private bool _open, _filtering;
    private string _filter = "";
    private Tween _visible = new(0), _highlight = new(0);
    private float _animMs = 160;
    private RectF _list;
    private int _first;
    private readonly List<(float Top, float Height, int Line)> _rowHits = [];

    /// <summary>Enter: a pull request in the review or the browser, an issue in New Agent Worktree.</summary>
    public Action<InboxItem>? Activate;
    /// <summary><c>n</c>: New Agent Worktree with <c>#N</c>.</summary>
    public Action<InboxItem>? NewWorktree;
    /// <summary><c>o</c>: the item's page in the browser.</summary>
    public Action<InboxItem>? Browse;
    /// <summary><c>r</c>: fetch again, past the cache.</summary>
    public Action? Refresh;
    /// <summary>The time "updated 3h ago" counts from (tests set it).</summary>
    public Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

    public bool IsOpen => _open;
    public bool IsAnimating(long now) => _open || _visible.IsAnimating(now) || _highlight.IsAnimating(now);
    public bool Loading => _loadingFor.Count > 0;
    public bool Filtering => _filtering;
    public string Filter => _filter;
    /// <summary>The rows shown, headings included (for tests).</summary>
    internal IReadOnlyList<Line> Lines => _lines;

    /// <summary>The row the selection highlight is drawn on at <paramref name="now"/> (between two while it moves).</summary>
    internal float HighlightRow(long now) => _highlight.Value(now);
    public InboxItem? Selected => _selected >= 0 && _selected < _lines.Count ? _lines[_selected].Item : null;

    /// <summary>The quiet lines: each provider's reason it couldn't fetch, or that there is nothing to look in.</summary>
    public IReadOnlyList<string> Messages
    {
        get
        {
            var lines = new List<string>();
            foreach (string provider in InboxProvider.All)
                if (_reports.TryGetValue(provider, out var report) && report.Error is { } error) lines.Add(error);
            if (lines.Count == 0 && _reports.Count > 0 && _reports.Values.All(r => r.IsEmptyScope))
                lines.Add("No repositories open: open a pane in one, or list some in inbox_repos or [[inbox_azure_devops]]");
            return lines;
        }
    }

    /// <summary>The quiet lines as one text (a line each); null when there is none.</summary>
    public string? Message => Messages is { Count: > 0 } lines ? string.Join('\n', lines) : null;

    public void Open(Theme th, long now)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _filter = "";
        _filtering = false;
        _reports.Clear();
        _loadingFor.Clear();
        _visible.Set(1, now, _animMs);
        Rebuild(null);
        _highlight.Snap(Math.Max(0, _selected));
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _filtering = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    /// <summary>A fetch of <paramref name="provider"/> runs until its report is shown (the spinner turns while any does).</summary>
    public void StartLoading(string provider) => _loadingFor.Add(provider);

    /// <summary>
    /// A provider's report came: its items replace that provider's, keeping the selection on the same item. A failure
    /// without items over items already shown keeps them, with the failure as the provider's quiet line.
    /// </summary>
    public void Show(InboxReport report)
    {
        _loadingFor.Remove(report.Provider);
        var keep = Selected;
        if (report.Error is not null && report.Items.Count == 0 && _reports.GetValueOrDefault(report.Provider) is { Error: null } shown && shown.Items.Count > 0)
            report = new InboxReport
            {
                Provider = shown.Provider, Repos = shown.Repos, Projects = shown.Projects, Items = shown.Items, Error = report.Error, FetchedAt = shown.FetchedAt,
            };
        _reports[report.Provider] = report;
        int before = _selected;
        Rebuild(keep);
        // The highlight jumps along: from the empty list's first row to the first item, or with the kept item when
        // the other provider's items arrived above it.
        if (_selected != before) _highlight.Snap(Math.Max(0, _selected));
    }

    // ---- Rows -------------------------------------------------------------------------------------------------

    /// <summary>The rows for the report and the filter; the selection stays on <paramref name="keep"/> when it is still there.</summary>
    private void Rebuild(InboxItem? keep)
    {
        _lines.Clear();
        string[] words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var all = InboxProviders.Ordered(InboxProvider.All.Where(_reports.ContainsKey).SelectMany(p => _reports[p].Items));
        foreach (string section in InboxSection.All)
        {
            var items = all.Where(i => i.Section == section && Matches(i, words)).ToList();
            if (items.Count == 0) continue;
            _lines.Add(new Line(null, section, items.Count, items.Exists(i => i.IsAzureDevOps)));
            foreach (var item in items) _lines.Add(new Line(item, section, 0));
        }
        int found = keep is null ? -1 : _lines.FindIndex(l => l.Item is { } i && i.Key == keep.Key);
        _selected = found >= 0 ? found : NextItem(-1, 1);
    }

    /// <summary>
    /// Every word of the filter is in the title, the reference (repository or project, <c>#number</c>, <c>!number</c>, a
    /// work item's type), the author, the details, "team" on a team's item, or the section's name (any case).
    /// </summary>
    internal static bool Matches(InboxItem item, string[] words)
    {
        if (words.Length == 0) return true;
        string text = string.Join('\n', item.Title, InboxText.Reference(item), item.Author, InboxText.Detail(item),
            item.Team ? TeamMark : null, InboxSection.Title(item.Section, item.IsAzureDevOps));
        return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The next item row from <paramref name="from"/> in <paramref name="step"/>'s direction, wrapping; -1 when there is none.</summary>
    private int NextItem(int from, int step)
    {
        int n = _lines.Count;
        for (int k = 1; k <= n; k++)
        {
            int i = ((from + step * k) % n + n) % n;
            if (_lines[i].Item is not null) return i;
        }
        return -1;
    }

    private void Move(int step, long now)
    {
        if (_selected < 0) return;
        int next = NextItem(_selected, step);
        if (next < 0) return;
        _selected = next;
        _highlight.Set(_selected, now, _animMs * 0.6f);
    }

    // ---- Input ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A key while the overlay is open. True: it was used (its text event should be swallowed); false: it is text for the
    /// filter, which follows as <see cref="HandleText"/>. <paramref name="mod"/>: a held Ctrl or Alt keeps n, o and r from acting.
    /// </summary>
    public bool HandleKey(uint key, ushort mod, long now)
    {
        bool plain = (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI)) == 0;
        switch (key)
        {
            case Sdl.K_ESCAPE: Escape(now); return true;
            case Sdl.K_UP: Move(-1, now); return true;
            case Sdl.K_DOWN or Sdl.K_TAB: Move(1, now); return true;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Run(Activate); return true;
            case Sdl.K_BACKSPACE when _filtering: Backspace(); return true;
        }
        if (_filtering || !plain) return _filtering && !plain;
        switch (key)
        {
            case 'k': Move(-1, now); return true;
            case 'j': Move(1, now); return true;
            case 'n': Run(NewWorktree); return true;
            case 'o': Run(Browse); return true;
            case 'r': Refresh?.Invoke(); return true;
            case '/': _filtering = true; return true;
            default: return false; // its text comes next: a "/" typed with Shift (some layouts) starts the filter there
        }
    }

    /// <summary>Esc leaves the filter (clearing it), then closes.</summary>
    private void Escape(long now)
    {
        if (_filtering || _filter.Length > 0)
        {
            _filtering = false;
            SetFilter("");
        }
        else Close(now);
    }

    private void Backspace()
    {
        if (_filter.Length == 0) { _filtering = false; return; }
        int cut = _filter.Length - 1;
        if (cut > 0 && char.IsLowSurrogate(_filter[cut])) cut--;
        SetFilter(_filter[..cut]);
    }

    /// <summary>Typed text: into the filter while it is being edited; otherwise a "/" starts the filter and anything else is ignored.</summary>
    public void HandleText(string text)
    {
        if (!_filtering)
        {
            if (!text.StartsWith('/')) return;
            _filtering = true;
            text = text[1..];
        }
        string clean = OneLine.Clean(text);
        if (clean.Length > 0 && _filter.Length < 100) SetFilter(_filter + clean);
    }

    private void SetFilter(string filter)
    {
        _filter = filter;
        Rebuild(Selected);
        _highlight.Snap(Math.Max(0, _selected));
    }

    /// <summary>Runs <paramref name="action"/> on the selected item; the window decides whether the list closes.</summary>
    private void Run(Action<InboxItem>? action)
    {
        if (Selected is { } item) action?.Invoke(item);
    }

    public void HandleMouseDown(float x, float y, long now)
    {
        if (LineAt(x, y) is { } line)
        {
            if (_lines[line].Item is null) return;
            _selected = line;
            Run(Activate);
            return;
        }
        if (!_list.Contains(x, y)) Close(now);
    }

    public void HandleMouseMove(float x, float y, long now)
    {
        if (LineAt(x, y) is { } line && _lines[line].Item is not null && line != _selected)
        {
            _selected = line;
            _highlight.Set(_selected, now, _animMs * 0.6f);
        }
    }

    public void HandleWheel(int lines, long now)
    {
        for (int i = 0; i < Math.Abs(lines); i++) Move(lines < 0 ? 1 : -1, now);
    }

    private int? LineAt(float x, float y)
    {
        if (!_list.Contains(x, y)) return null;
        foreach (var (top, height, line) in _rowHits)
            if (y >= top && y < top + height && line < _lines.Count) return line;
        return null;
    }

    // ---- Drawing ----------------------------------------------------------------------------------------------

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f) return;
        dl.Rect(window, 0x000000, 0.28f * v);

        float px = th.UiPx;
        float rowH = MathF.Round(px * 3.3f), headingH = MathF.Round(px * 2.0f);
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        float filterH = _filtering || _filter.Length > 0 ? MathF.Round(px * 2.2f) : 0;
        float width = MathF.Round(Widgets.FitWidth(px * 56, th.S(440), window.W - th.S(48)));
        float maxList = MathF.Max(rowH, window.H * 0.72f - headerH - footerH - filterH);
        float listH = MathF.Min(maxList, ContentHeight(rowH, headingH));
        var messages = Messages;
        bool quietLines = messages.Count > 0 && _lines.Count > 0;
        float quietLineH = MathF.Round(px * 1.4f);
        float quietH = quietLines ? MathF.Round(px * 0.4f) + quietLineH * messages.Count : 0;
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + window.H * 0.12f + slide), width,
            headerH + filterH + listH + quietH + th.S(12) + footerH);
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);
        float pad = th.S(18);

        DrawHeader(dl, th, panel, headerH, pad, v, now);
        if (filterH > 0) DrawFilter(dl, th, new RectF(panel.X + pad, panel.Y + headerH, panel.W - 2 * pad, filterH), v, now);

        var list = new RectF(panel.X, panel.Y + headerH + filterH + th.S(6), panel.W, listH);
        _list = list;
        dl.PushClip(list);
        if (_lines.Count == 0) DrawEmpty(dl, th, list, rowH, messages, v);
        else DrawLines(dl, th, list, new RowSizes(rowH, headingH), pad, v, now);
        dl.PopClip();
        if (quietLines)
        {
            float y = list.Bottom + th.S(4);
            foreach (string message in messages)
            {
                dl.Text(dl.Ellipsize(message, px * 0.85f, panel.W - 2 * pad), panel.X + pad, Widgets.Baseline(dl, px * 0.85f, y, quietLineH), px * 0.85f, th.Muted, v);
                y += quietLineH;
            }
        }

        DrawFooter(dl, th, panel, footerH, pad, v);
    }

    private float ContentHeight(float rowH, float headingH)
    {
        if (_lines.Count == 0) return rowH;
        float h = 0;
        foreach (var line in _lines) h += line.Item is null ? headingH : rowH;
        return h;
    }

    private void DrawHeader(DrawList dl, Theme th, RectF panel, float headerH, float pad, float v, long now)
    {
        float px = th.UiPx;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(RepoBadge.PullRequestIcon, x, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Issues & PRs", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        float right = panel.Right - pad;
        if (Loading)
        {
            float em = px * 0.95f;
            Spinner.DrawEm(dl, th, right - em / 2, panel.Y + headerH / 2, em, new SpinnerInk(th.Accent, v, now));
            right -= em + th.S(8);
        }
        if (ScopeText() is { Length: > 0 } scope)
        {
            float tw = dl.Measure(scope, px * 0.85f);
            dl.Text(scope, right - tw, hb, px * 0.85f, th.Muted, v);
        }
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
    }

    /// <summary>What the header says was looked in: "3 repositories", "2 projects", or both.</summary>
    internal string ScopeText()
    {
        int repos = _reports.GetValueOrDefault(InboxProvider.GitHub)?.Repos.Count ?? 0;
        int projects = _reports.GetValueOrDefault(InboxProvider.AzureDevOps)?.Projects.Count ?? 0;
        var parts = new List<string>(2);
        if (repos > 0) parts.Add(Counted.Of(repos, "repository", "repositories"));
        if (projects > 0) parts.Add(Counted.Of(projects, "project", "projects"));
        return string.Join(Separator, parts);
    }

    private void DrawFilter(DrawList dl, Theme th, RectF area, float v, long now)
    {
        float px = th.UiPx;
        float b = Widgets.Baseline(dl, px, area.Y, area.H);
        float x = area.X + dl.Text("/ ", area.X, b, px, th.Accent, v, FontStyle.Bold);
        x += dl.Text(dl.Ellipsize(_filter, px, area.W - (x - area.X) - th.S(8)), x, b, px, th.PanelFg, v);
        if (_filtering && now / 530 % 2 == 0) dl.Rect(new RectF(x + th.S(1), area.Y + area.H * 0.25f, MathF.Max(1, th.S(2)), area.H * 0.5f), th.Accent, v);
    }

    private void DrawEmpty(DrawList dl, Theme th, RectF list, float rowH, IReadOnlyList<string> messages, float v)
    {
        float px = th.UiPx;
        string text = messages.Count > 0 ? string.Join(Separator, messages) : EmptyText();
        text = dl.Ellipsize(text, px, list.W - th.S(36));
        float mw = dl.Measure(text, px);
        dl.Text(text, list.X + (list.W - mw) / 2, Widgets.Baseline(dl, px, list.Y, rowH), px, th.Muted, v);
    }

    private string EmptyText()
    {
        if (_filter.Length > 0) return $"Nothing matches \"{_filter}\"";
        return Loading && _reports.Values.All(r => r.Items.Count == 0) ? "Looking for what waits for you…" : "Nothing waiting for you";
    }

    /// <summary>A row's and a section heading's heights.</summary>
    private readonly record struct RowSizes(float Row, float Heading);

    private void DrawLines(DrawList dl, Theme th, RectF list, RowSizes sizes, float pad, float v, long now)
    {
        _rowHits.Clear();
        ScrollToSelection(list.H, sizes);
        float y = list.Y;
        float highlight = _highlight.Value(now), hlY = list.Y - sizes.Row;
        int under = (int)MathF.Floor(highlight);
        for (int i = _first; i < _lines.Count && y < list.Bottom; i++)
        {
            float h = _lines[i].Item is null ? sizes.Heading : sizes.Row;
            if (i == under) hlY = y + (highlight - i) * h;
            _rowHits.Add((y, h, i));
            y += h;
        }
        if (_selected >= 0) dl.RoundRect(new RectF(list.X + th.S(8), hlY + th.S(2), list.W - th.S(16), sizes.Row - th.S(4)), th.S(8), th.Accent, 0.14f * v);
        foreach (var (top, h, i) in _rowHits)
        {
            var line = _lines[i];
            if (line.Item is { } item) DrawItem(dl, th, item, i == _selected, new RectF(list.X, top, list.W, h), pad, v);
            else DrawHeading(dl, th, line, new RectF(list.X, top, list.W, h), pad, v);
        }
    }

    /// <summary>Keeps the selected row in view: <see cref="_first"/> moves only as far as it has to.</summary>
    private void ScrollToSelection(float height, RowSizes sizes)
    {
        _first = Math.Clamp(_first, 0, Math.Max(0, _lines.Count - 1));
        if (_selected < 0) { _first = 0; return; }
        // A heading right above the selection comes along with it.
        int top = _selected > 0 && _lines[_selected - 1].Item is null ? _selected - 1 : _selected;
        if (top < _first) _first = top;
        while (_first < _selected && Span(_first, _selected, sizes) > height) _first++;
    }

    private float Span(int from, int to, RowSizes sizes)
    {
        float h = 0;
        for (int i = from; i <= to; i++) h += _lines[i].Item is null ? sizes.Heading : sizes.Row;
        return h;
    }

    private static void DrawHeading(DrawList dl, Theme th, Line line, RectF rect, float pad, float v)
    {
        float px = th.UiPx * 0.8f;
        float b = Widgets.Baseline(dl, px, rect.Y + th.S(2), rect.H);
        float x = rect.X + pad + th.S(6);
        x += dl.Text(InboxSection.Title(line.Section, line.WorkItems).ToUpperInvariant(), x, b, px, th.Muted, v, FontStyle.Bold);
        dl.Text($"  {line.Count}", x, b, px, th.Muted, v * 0.7f);
    }

    private void DrawItem(DrawList dl, Theme th, InboxItem item, bool selected, RectF rect, float pad, float v)
    {
        float px = th.UiPx, top = rect.Y, rowH = rect.H;
        float l1 = MathF.Round(top + rowH * 0.40f), l2 = MathF.Round(top + rowH * 0.78f);
        float dx = rect.X + pad + th.S(6);
        uint iconColor = CheckColor(th, item.Checks) ?? (item.IsPullRequest ? th.Accent : th.Success);
        dl.Glyph(item.IsPullRequest ? RepoBadge.PullRequestIcon : Icons.Issue, dx - th.S(2), l1, px, iconColor, v);
        float tx = dx + th.S(22);
        string age = InboxText.Age(item.UpdatedAt, Clock());
        float ageW = dl.Measure(age, px * 0.85f);
        float right = rect.Right - pad;
        dl.Text(age, right - ageW, l1, px * 0.85f, th.Muted, v);
        float titleEnd = right - ageW - th.S(16);
        if (item.IsDraft) titleEnd -= Pill(dl, th, DraftMark, titleEnd, new PillPlace(top + rowH * 0.32f, l1, th.Muted), v);
        if (item.Team) titleEnd -= Pill(dl, th, TeamMark, titleEnd, new PillPlace(top + rowH * 0.32f, l1, th.Accent), v);
        uint titleColor = selected ? th.PanelFg : Colors.Mix(th.PanelFg, th.Muted, 0.2f);
        dl.Text(dl.Ellipsize(item.Title, px, titleEnd - tx), tx, l1, px, titleColor, v, FontStyle.Bold);

        float sx = tx;
        sx += dl.Text(InboxText.Reference(item), sx, l2, px * 0.85f, th.Muted, v);
        string checks = InboxText.ChecksText(item.Checks);
        if (checks.Length > 0 && CheckColor(th, item.Checks) is { } color)
        {
            sx += dl.Text(Separator, sx, l2, px * 0.85f, th.Muted, v * 0.6f);
            sx += dl.Text(checks, sx, l2, px * 0.85f, Colors.Mix(th.PanelFg, color, 0.6f), v);
        }
        string detail = InboxText.Detail(item);
        if (detail.Length == 0) return;
        sx += dl.Text(Separator, sx, l2, px * 0.85f, th.Muted, v * 0.6f);
        dl.Text(dl.Ellipsize(detail, px * 0.85f, right - sx), sx, l2, px * 0.85f, Colors.Mix(th.PanelFg, th.Muted, 0.35f), v);
    }

    /// <summary>Where a pill goes on the title's line, and its color.</summary>
    private readonly record struct PillPlace(float CenterY, float Baseline, uint Color);

    /// <summary>A small pill ("draft", "team"), right-aligned at <paramref name="right"/>; returns the width it took.</summary>
    private static float Pill(DrawList dl, Theme th, string text, float right, PillPlace at, float v)
    {
        float px = th.UiPx * 0.8f, h = MathF.Round(px * 1.5f);
        float w = dl.Measure(text, px) + 2 * th.S(7);
        var r = new RectF(right - w, MathF.Round(at.CenterY - h / 2), w, h);
        dl.RoundRect(r, h / 2, at.Color, 0.18f * v);
        dl.Text(text, r.X + th.S(7), at.Baseline, px, at.Color, v);
        return w + th.S(6);
    }

    private static uint? CheckColor(Theme th, string? checks) => checks switch
    {
        "pass" => th.Success,
        "fail" => th.Danger,
        "pending" => th.Warning,
        _ => null,
    };

    private void DrawFooter(DrawList dl, Theme th, RectF panel, float footerH, float pad, float v)
    {
        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        float fb = Widgets.Baseline(dl, th.UiPx * 0.82f, fy, footerH);
        dl.PushClip(new RectF(panel.X, fy, panel.W - th.S(10), footerH));
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, fb, v, th.S(14));
        hints.Add(InboxOverlayKeys.Arrows, "move");
        if (_filtering)
        {
            hints.Add(InboxOverlayKeys.Enter, "open");
            hints.Add(InboxOverlayKeys.Esc, "clear filter");
        }
        else
        {
            hints.Add(InboxOverlayKeys.Enter, "open");
            hints.Add(InboxOverlayKeys.New, "worktree");
            hints.Add(InboxOverlayKeys.Browser, "browser");
            hints.Add(InboxOverlayKeys.Slash, "filter");
            hints.Add(InboxOverlayKeys.Refresh, "refresh");
            hints.Add(InboxOverlayKeys.Esc, "close");
        }
        dl.PopClip();
    }
}

/// <summary>Key names of the footer hints, one instance of each.</summary>
internal static class InboxOverlayKeys
{
    public static readonly string[] Arrows = ["↑", "↓"], Enter = ["↵"], Esc = ["esc"], New = ["n"], Browser = ["o"], Slash = ["/"], Refresh = ["r"];
}
