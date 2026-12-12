using ErikTerm.App.Integrations;
using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Issues &amp; PRs: pull requests waiting for your vote, bots' updates, your own pull requests with their checks, and the
/// issues and work items assigned to you, in groups (<see cref="InboxGrouping"/>) that fold, in the look of the Agents
/// list; GitHub's and Azure DevOps' items side by side, newest first, a team's marked "team". In "Bot updates" the
/// near-identical pull requests of one bot fold into one row. ↑/↓ move over groups and rows, ←/→ (or Space) fold and
/// unfold the group or fold under the cursor (on a pull request's row → and Space open its details, see
/// InboxOverlayDetails.cs), 1-9 jump to a group, <c>/</c> filters, Enter opens (<see cref="Activate"/>),
/// <c>n</c> starts a worktree (<see cref="NewWorktree"/>), <c>o</c> opens the browser (<see cref="Browse"/>), <c>r</c>
/// refreshes, Esc closes. The fetch runs elsewhere (WindowFeatures/WindowInbox.cs): this shows a ring spinner while one
/// runs, the items as each provider's come, and a quiet line per provider that couldn't.
/// </summary>
internal sealed partial class InboxOverlay
{
    internal enum LineKind { Group, Fold, Item }

    /// <summary>
    /// A row: a group's heading (<see cref="Count"/> items; <see cref="WorkItems"/>: it holds work items), a fold of a
    /// bot's near-identical pull requests (<see cref="Item"/> the newest, <see cref="Members"/> all), or an item
    /// (<see cref="Nested"/>: a member of an unfolded fold).
    /// </summary>
    internal readonly record struct Line(LineKind Kind, string Group, InboxItem? Item = null, int Count = 0, bool Folded = false,
        bool Nested = false, bool WorkItems = false, IReadOnlyList<InboxItem>? Members = null)
    {
        /// <summary>The same row in a rebuilt list has the same key.</summary>
        public string Key => Kind switch
        {
            LineKind.Group => "g " + Group,
            LineKind.Fold => "f " + InboxGrouping.FoldKey(Item!),
            _ => "i " + Item!.Key,
        };
    }

    private const string Separator = "  ·  ";
    private const string TeamMark = "team", DraftMark = "draft", BotMark = "bot";

    /// <summary>Each provider's last report, by <see cref="InboxReport.Provider"/>.</summary>
    private readonly Dictionary<string, InboxReport> _reports = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadingFor = new(StringComparer.Ordinal);
    private readonly List<Line> _lines = [];
    /// <summary>The groups folded away and the bot folds opened; kept while the window lives, so a fold stays as you left it.</summary>
    private readonly HashSet<string> _foldedGroups = new(StringComparer.Ordinal), _openFolds = new(StringComparer.OrdinalIgnoreCase);
    private InboxGrouping _grouping = InboxGrouping.Default;
    private InboxSummary _summary;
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
    /// <summary>The header's counts, of everything listed (the filter doesn't change them).</summary>
    internal InboxSummary Summary => _summary;

    /// <summary>The row the selection highlight is drawn on at <paramref name="now"/> (between two while it moves).</summary>
    internal float HighlightRow(long now) => _highlight.Value(now);
    /// <summary>The selected item; null on a group's heading or a fold.</summary>
    public InboxItem? Selected => SelectedLine is { Kind: LineKind.Item } line ? line.Item : null;
    private Line? SelectedLine => _selected >= 0 && _selected < _lines.Count ? _lines[_selected] : null;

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

    /// <param name="grouping">The repository you are in and the bot branches; the defaults without.</param>
    public void Open(Theme th, long now, InboxGrouping? grouping = null)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _filter = "";
        _filtering = false;
        _grouping = grouping ?? InboxGrouping.Default;
        CloseDetails();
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
    /// A provider's report came: its items replace that provider's, keeping the selection on the same row. A failure
    /// without items over items already shown keeps them, with the failure as the provider's quiet line.
    /// </summary>
    public void Show(InboxReport report)
    {
        _loadingFor.Remove(report.Provider);
        string? keep = SelectedLine?.Key;
        if (report.Error is not null && report.Items.Count == 0 && _reports.GetValueOrDefault(report.Provider) is { Error: null } shown && shown.Items.Count > 0)
            report = new InboxReport
            {
                Provider = shown.Provider, Repos = shown.Repos, Projects = shown.Projects, Items = shown.Items, Error = report.Error, FetchedAt = shown.FetchedAt,
            };
        _reports[report.Provider] = report;
        int before = _selected;
        Rebuild(keep);
        // The highlight jumps along: from the empty list's first row to the first item, or with the kept row when
        // the other provider's items arrived above it.
        if (_selected != before) _highlight.Snap(Math.Max(0, _selected));
    }

    // ---- Rows -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The rows for the reports and the filter; the selection stays on the row keyed <paramref name="keep"/> when it is
    /// still there, else goes to the first item. While filtering every group and fold is open, so nothing that matches hides.
    /// </summary>
    private void Rebuild(string? keep)
    {
        _lines.Clear();
        string[] words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var all = _grouping.Assign(InboxProvider.All.Where(_reports.ContainsKey).SelectMany(p => _reports[p].Items));
        _summary = InboxSummary.Of(all);
        foreach (var group in InboxGrouping.Groups(all.Where(i => Matches(i, words))))
            AddGroup(group, openAll: words.Length > 0);
        int found = keep is null ? -1 : _lines.FindIndex(l => l.Key == keep);
        _selected = found >= 0 ? found : FirstItem();
    }

    private void AddGroup(InboxGroupList group, bool openAll)
    {
        bool folded = !openAll && _foldedGroups.Contains(group.Group);
        bool workItems = group.Entries.Exists(e => e[0].IsAzureDevOps && !e[0].IsPullRequest);
        _lines.Add(new Line(LineKind.Group, group.Group, Count: group.Count, Folded: folded, WorkItems: workItems));
        if (folded) return;
        foreach (var entry in group.Entries)
        {
            if (entry.Count == 1)
            {
                _lines.Add(new Line(LineKind.Item, group.Group, entry[0]));
                continue;
            }
            bool open = openAll || _openFolds.Contains(InboxGrouping.FoldKey(entry[0]));
            _lines.Add(new Line(LineKind.Fold, group.Group, entry[0], entry.Count, Folded: !open, Members: entry));
            if (open) _lines.AddRange(entry.Select(item => new Line(LineKind.Item, group.Group, item, Nested: true)));
        }
    }

    /// <summary>The first item row; the first row when every group is folded; -1 when there is none.</summary>
    private int FirstItem()
    {
        int item = _lines.FindIndex(l => l.Kind == LineKind.Item);
        return item >= 0 ? item : Math.Min(0, _lines.Count - 1);
    }

    /// <summary>
    /// Every word of the filter is in the title, the reference (repository or project, <c>#number</c>, <c>!number</c>, a
    /// work item's type), the author, the details (the vote), the source branch, "team", "bot" or "draft" when it is one,
    /// the group's name ("needs my vote", "approved by me") or the section's (any case).
    /// </summary>
    internal static bool Matches(InboxItem item, string[] words)
    {
        if (words.Length == 0) return true;
        string text = string.Join('\n', item.Title, InboxText.Reference(item), item.Author, InboxText.Detail(item), item.HeadBranch,
            item.Team ? TeamMark : null, item.Bot ? BotMark : null, item.IsDraft ? DraftMark : null,
            item.Group is { } group ? InboxGroup.Title(group, item.IsAzureDevOps) : null, InboxSection.Title(item.Section, item.IsAzureDevOps));
        return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private void Move(int step, long now)
    {
        if (_selected < 0 || _lines.Count == 0) return;
        _selected = ((_selected + step) % _lines.Count + _lines.Count) % _lines.Count;
        _highlight.Set(_selected, now, _animMs * 0.6f);
    }

    private void Select(int line, long now)
    {
        if (line < 0 || line >= _lines.Count || line == _selected) return;
        _selected = line;
        _highlight.Set(_selected, now, _animMs * 0.6f);
    }

    // ---- Folding ----------------------------------------------------------------------------------------------

    /// <summary>
    /// ←/→/Space/Enter: folds (<paramref name="fold"/> true), unfolds (false) or toggles (null) the group of a heading or
    /// the bot fold of a fold's row. On an item, ← and Space fold what it is in (its fold, else its group) and the cursor
    /// goes to that row. Nothing folds while filtering: then everything is open.
    /// </summary>
    private void SetFolded(bool? fold, long now)
    {
        if (_filter.Length > 0 || SelectedLine is not { } line) return;
        if (line.Kind == LineKind.Item)
        {
            if (fold == false) return;
            fold = true;
        }
        if (line.Kind == LineKind.Fold || line.Nested)
        {
            string key = InboxGrouping.FoldKey(line.Item!);
            Toggle(_openFolds, key, fold is { } f ? !f : !_openFolds.Contains(key));
            Rebuild("f " + key);
        }
        else
        {
            Toggle(_foldedGroups, line.Group, fold ?? !_foldedGroups.Contains(line.Group));
            Rebuild("g " + line.Group);
        }
        _highlight.Set(Math.Max(0, _selected), now, _animMs * 0.6f);
    }

    private static void Toggle(HashSet<string> set, string key, bool present)
    {
        if (present) set.Add(key);
        else set.Remove(key);
    }

    /// <summary>1-9: the cursor to the <paramref name="n"/>th group's heading.</summary>
    private void JumpToGroup(int n, long now)
    {
        int seen = 0;
        for (int i = 0; i < _lines.Count; i++)
            if (_lines[i].Kind == LineKind.Group && ++seen == n) { Select(i, now); return; }
    }

    // ---- Input ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A key while the overlay is open. True: it was used (its text event should be swallowed); false: it is text for the
    /// filter, which follows as <see cref="HandleText"/>. <paramref name="mod"/>: a held Ctrl or Alt keeps letters from acting.
    /// </summary>
    public bool HandleKey(uint key, ushort mod, long now)
    {
        if (DetailsOpen) return DetailsKey(key, mod);
        bool plain = (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI)) == 0;
        switch (key)
        {
            case Sdl.K_ESCAPE: Escape(now); return true;
            case Sdl.K_UP: Move(-1, now); return true;
            case Sdl.K_DOWN or Sdl.K_TAB: Move(1, now); return true;
            case Sdl.K_LEFT: SetFolded(true, now); return true;
            case Sdl.K_RIGHT: DetailsOrFold(false, now); return true;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Enter(now); return true;
            case Sdl.K_BACKSPACE when _filtering: Backspace(); return true;
        }
        if (_filtering || !plain) return _filtering && !plain;
        return PlainKey(key, (mod & Sdl.KMOD_SHIFT) != 0, now);
    }

    /// <summary>A key without Ctrl, Alt or the logo key while the filter isn't being edited; a shifted digit is text ("/" on some layouts).</summary>
    private bool PlainKey(uint key, bool shift, long now)
    {
        switch (key)
        {
            case 'k': Move(-1, now); return true;
            case 'j': Move(1, now); return true;
            case Sdl.K_SPACE: DetailsOrFold(null, now); return true;
            case >= '1' and <= '9' when !shift: JumpToGroup((int)(key - '0'), now); return true;
            case 'n': Run(NewWorktree); return true;
            case 'o': Run(Browse); return true;
            case 'r': Refresh?.Invoke(); return true;
            case '/': _filtering = true; return true;
            default: return false; // its text comes next: a "/" typed with Shift (some layouts) starts the filter there
        }
    }

    /// <summary>→ and Space: a pull request's details on its row; else they unfold (→) or toggle (Space) the fold.</summary>
    private void DetailsOrFold(bool? fold, long now)
    {
        if (Selected is { IsPullRequest: true } item) OpenDetailsOf(item);
        else SetFolded(fold, now);
    }

    /// <summary>Enter: opens an item; on a heading or a fold it folds or unfolds.</summary>
    private void Enter(long now)
    {
        if (SelectedLine is { Kind: LineKind.Item }) Run(Activate);
        else SetFolded(null, now);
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
        if (DetailsOpen) return;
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
        // An item stays selected through the filter; from a heading or a fold, the first item that matches is.
        string? keep = Selected is { } item ? "i " + item.Key : null;
        _filter = filter;
        Rebuild(keep);
        _highlight.Snap(Math.Max(0, _selected));
    }

    /// <summary>Runs <paramref name="action"/> on the selected item; the window decides whether the list closes.</summary>
    private void Run(Action<InboxItem>? action)
    {
        if (Selected is { } item) action?.Invoke(item);
    }

    /// <summary>
    /// A click on a row selects it and opens it (Enter); while the details are open beside the list, a pull request's
    /// row shows its details instead, another row goes back to the list. A click outside the list and the details closes.
    /// </summary>
    public void HandleMouseDown(float x, float y, long now)
    {
        if (LineAt(x, y) is { } line)
        {
            _selected = line;
            _highlight.Set(_selected, now, _animMs * 0.6f);
            if (!DetailsOpen) Enter(now);
            else if (Selected is { IsPullRequest: true } item) OpenDetailsOf(item);
            else CloseDetails();
            return;
        }
        if (!_list.Contains(x, y) && !_detailsArea.Contains(x, y)) Close(now);
    }

    public void HandleMouseMove(float x, float y, long now)
    {
        if (!DetailsOpen && LineAt(x, y) is { } line) Select(line, now);
    }

    /// <summary>The wheel moves the selection, or with the details open scrolls them (three lines a notch).</summary>
    public void HandleWheel(int lines, long now)
    {
        if (DetailsOpen) { ScrollDetails(-3 * lines); return; }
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
        var layout = Layout(th, window);
        float filterH = layout.ShowsList && (_filtering || _filter.Length > 0) ? MathF.Round(px * 2.2f) : 0;
        float maxList = MathF.Max(rowH, window.H * 0.72f - headerH - footerH - filterH);
        var sizes = new RowSizes(rowH, headingH);
        float bodyH = layout.ShowsList ? MathF.Min(maxList, ContentHeight(sizes)) : 0;
        if (DetailsOpen) bodyH = MathF.Max(bodyH, DetailsHeight(dl, th, layout.DetailsW, maxList));
        var messages = Messages;
        bool quietLines = layout.ShowsList && messages.Count > 0 && _lines.Count > 0;
        float quietLineH = MathF.Round(px * 1.4f);
        float quietH = quietLines ? MathF.Round(px * 0.4f) + quietLineH * messages.Count : 0;
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        float width = layout.ListW + layout.DetailsW;
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + window.H * 0.12f + slide), width,
            headerH + filterH + bodyH + quietH + th.S(12) + footerH);
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);
        float pad = th.S(18);

        DrawHeader(dl, th, panel, headerH, pad, v, now);
        if (filterH > 0) DrawFilter(dl, th, new RectF(panel.X + pad, panel.Y + headerH, layout.ListW - 2 * pad, filterH), v, now);

        float top = panel.Y + headerH + filterH + th.S(6);
        DrawBody(dl, th, new RectF(panel.X, top, width, bodyH), layout, new ListLook(sizes, messages, pad), v, now);
        if (quietLines)
        {
            float y = top + bodyH + th.S(4);
            foreach (string message in messages)
            {
                dl.Text(dl.Ellipsize(message, px * 0.85f, layout.ListW - 2 * pad), panel.X + pad, Widgets.Baseline(dl, px * 0.85f, y, quietLineH), px * 0.85f, th.Muted, v);
                y += quietLineH;
            }
        }

        DrawFooter(dl, th, panel, footerH, pad, v);
    }

    /// <summary>
    /// The list's and the details' widths: the list alone; with the details beside it when the window is wide enough
    /// (<see cref="IsWide"/>); else the details alone, in the list's width (<see cref="OverlayLayout.ShowsList"/> false).
    /// </summary>
    internal readonly record struct OverlayLayout(float ListW, float DetailsW, bool ShowsList);

    internal OverlayLayout Layout(Theme th, RectF window)
    {
        float room = window.W - th.S(48);
        float listW = MathF.Round(Widgets.FitWidth(th.UiPx * ListEms, th.S(440), room));
        if (!DetailsOpen) return new OverlayLayout(listW, 0, true);
        if (!IsWide(window.W, th)) return new OverlayLayout(0, listW, false);
        return new OverlayLayout(listW, MathF.Round(MathF.Min(th.UiPx * DetailsEms, room - listW)), true);
    }

    /// <summary>The list, the details, or both side by side (a thin line between them), in <paramref name="body"/>.</summary>
    private void DrawBody(DrawList dl, Theme th, RectF body, OverlayLayout layout, ListLook look, float v, long now)
    {
        if (layout.ShowsList) DrawList(dl, th, body with { W = layout.ListW }, look, v, now);
        else
        {
            _list = default;
            _rowHits.Clear();
        }
        if (!DetailsOpen) return;
        var area = new RectF(body.X + layout.ListW, body.Y, layout.DetailsW, body.H);
        if (layout.ShowsList) dl.Rect(new RectF(area.X, area.Y, MathF.Max(1, th.S(1)), area.H), th.Border, v);
        DrawDetails(dl, th, area, v, now);
    }

    /// <summary>The list's row sizes, the quiet lines and the padding.</summary>
    private readonly record struct ListLook(RowSizes Sizes, IReadOnlyList<string> Messages, float Pad);

    private void DrawList(DrawList dl, Theme th, RectF list, ListLook look, float v, long now)
    {
        _list = list;
        dl.PushClip(list);
        if (_lines.Count == 0) DrawEmpty(dl, th, list, look.Sizes.Row, look.Messages, v);
        else DrawLines(dl, th, list, look.Sizes, look.Pad, v, now);
        dl.PopClip();
    }

    private float ContentHeight(RowSizes sizes)
    {
        if (_lines.Count == 0) return sizes.Row;
        float h = 0;
        foreach (var line in _lines) h += sizes.Of(line);
        return h;
    }

    private void DrawHeader(DrawList dl, Theme th, RectF panel, float headerH, float pad, float v, long now)
    {
        float px = th.UiPx;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(RepoBadge.PullRequestIcon, x, hb, px * 1.1f, th.Accent, v) + th.S(12);
        x += dl.Text("Issues & PRs", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold) + th.S(14);
        float right = panel.Right - pad;
        if (Loading || _detailsLoading)
        {
            float em = px * 0.95f;
            Spinner.DrawEm(dl, th, right - em / 2, panel.Y + headerH / 2, em, new SpinnerInk(th.Accent, v, now));
            right -= em + th.S(8);
        }
        if (ScopeText() is { Length: > 0 } scope)
        {
            float tw = dl.Measure(scope, px * 0.85f);
            dl.Text(scope, right - tw, hb, px * 0.85f, th.Muted, v);
            right -= tw + th.S(14);
        }
        if (_summary.Text() is { Length: > 0 } summary && right > x)
            dl.Text(dl.Ellipsize(summary, px * 0.85f, right - x), x, hb, px * 0.85f, Colors.Mix(th.PanelFg, th.Muted, 0.35f), v);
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

    /// <summary>A row's and a group heading's heights.</summary>
    private readonly record struct RowSizes(float Row, float Heading)
    {
        public float Of(Line line) => line.Kind == LineKind.Group ? Heading : Row;
    }

    private void DrawLines(DrawList dl, Theme th, RectF list, RowSizes sizes, float pad, float v, long now)
    {
        _rowHits.Clear();
        ScrollToSelection(list.H, sizes);
        float y = list.Y;
        float highlight = _highlight.Value(now), hlY = list.Y - sizes.Row, hlH = sizes.Row;
        int under = (int)MathF.Floor(highlight);
        for (int i = _first; i < _lines.Count && y < list.Bottom; i++)
        {
            float h = sizes.Of(_lines[i]);
            if (i == under) (hlY, hlH) = (y + (highlight - i) * h, h);
            _rowHits.Add((y, h, i));
            y += h;
        }
        if (_selected >= 0) dl.RoundRect(new RectF(list.X + th.S(8), hlY + th.S(2), list.W - th.S(16), hlH - th.S(4)), th.S(8), th.Accent, 0.14f * v);
        int groupNumber = _lines.Take(_first).Count(l => l.Kind == LineKind.Group);
        foreach (var (top, h, i) in _rowHits)
        {
            var line = _lines[i];
            var rect = new RectF(list.X, top, list.W, h);
            switch (line.Kind)
            {
                case LineKind.Group: DrawHeading(dl, th, line, ++groupNumber, rect, pad, v); break;
                case LineKind.Fold: DrawFold(dl, th, line, i == _selected, rect, pad, v); break;
                default: DrawItem(dl, th, line, i == _selected, rect, pad, v); break;
            }
        }
    }

    /// <summary>Keeps the selected row in view: <see cref="_first"/> moves only as far as it has to.</summary>
    private void ScrollToSelection(float height, RowSizes sizes)
    {
        _first = Math.Clamp(_first, 0, Math.Max(0, _lines.Count - 1));
        if (_selected < 0) { _first = 0; return; }
        // A heading right above the selection comes along with it.
        int top = _selected > 0 && _lines[_selected - 1].Kind == LineKind.Group ? _selected - 1 : _selected;
        if (top < _first) _first = top;
        while (_first < _selected && Span(_first, _selected, sizes) > height) _first++;
    }

    private float Span(int from, int to, RowSizes sizes)
    {
        float h = 0;
        for (int i = from; i <= to; i++) h += sizes.Of(_lines[i]);
        return h;
    }

    /// <summary>A group's heading: its fold mark, name and count, and the digit that jumps to it (1-9).</summary>
    private static void DrawHeading(DrawList dl, Theme th, Line line, int number, RectF rect, float pad, float v)
    {
        float px = th.UiPx * 0.8f;
        float b = Widgets.Baseline(dl, px, rect.Y + th.S(2), rect.H);
        float x = rect.X + pad + th.S(2);
        x += dl.Glyph(line.Folded ? Icons.ChevronRight : Icons.ChevronDown, x, b, px, th.Muted, v * 0.8f) + th.S(6);
        x += dl.Text(InboxGroup.Title(line.Group, line.WorkItems).ToUpperInvariant(), x, b, px, th.Muted, v, FontStyle.Bold);
        dl.Text($"  {line.Count}", x, b, px, th.Muted, v * 0.7f);
        if (number > 9) return;
        string digit = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        dl.Text(digit, rect.Right - pad - dl.Measure(digit, px), b, px, th.Muted, v * 0.5f);
    }

    /// <summary>A fold of a bot's near-identical pull requests: the newest one's title, "×N", and how many repositories.</summary>
    private void DrawFold(DrawList dl, Theme th, Line line, bool selected, RectF rect, float pad, float v)
    {
        var item = line.Item!;
        var members = line.Members ?? [item];
        float px = th.UiPx, top = rect.Y, rowH = rect.H;
        float l1 = MathF.Round(top + rowH * 0.40f), l2 = MathF.Round(top + rowH * 0.78f);
        float dx = rect.X + pad + th.S(6);
        dl.Glyph(line.Folded ? Icons.ChevronRight : Icons.ChevronDown, dx - th.S(2), l1, px, th.Muted, v);
        float tx = dx + th.S(22);
        float right = rect.Right - pad;
        string age = InboxText.AgeText(item, Clock());
        float ageW = dl.Measure(age, px * 0.85f);
        dl.Text(age, right - ageW, l1, px * 0.85f, th.Muted, v);
        float titleEnd = right - ageW - th.S(16);
        titleEnd -= Pill(dl, th, $"×{members.Count}", titleEnd, new PillPlace(top + rowH * 0.32f, l1, th.Accent), v);
        uint titleColor = selected ? th.PanelFg : Colors.Mix(th.PanelFg, th.Muted, 0.2f);
        dl.Text(dl.Ellipsize(item.Title, px, titleEnd - tx), tx, l1, px, titleColor, v, FontStyle.Bold);

        int repos = members.Select(m => $"{m.Organization}/{m.Project}/{m.Repo}").Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string detail = Counted.Of(repos, "repository", "repositories") + (item.Author is { Length: > 0 } author ? Separator + author : "");
        int failing = members.Count(m => m.Checks == "fail");
        if (failing > 0) detail += Separator + $"{failing} with failed checks";
        dl.Text(dl.Ellipsize(detail, px * 0.85f, right - tx), tx, l2, px * 0.85f, th.Muted, v);
    }

    private void DrawItem(DrawList dl, Theme th, Line line, bool selected, RectF rect, float pad, float v)
    {
        var item = line.Item!;
        float px = th.UiPx, top = rect.Y, rowH = rect.H;
        float l1 = MathF.Round(top + rowH * 0.40f), l2 = MathF.Round(top + rowH * 0.78f);
        float dx = rect.X + pad + th.S(6) + (line.Nested ? th.S(16) : 0);
        uint iconColor = CheckColor(th, item.Checks) ?? (item.IsPullRequest ? th.Accent : th.Success);
        dl.Glyph(item.IsPullRequest ? RepoBadge.PullRequestIcon : Icons.Issue, dx - th.S(2), l1, px, iconColor, v);
        float tx = dx + th.S(22);
        string age = InboxText.AgeText(item, Clock());
        float ageW = dl.Measure(age, px * 0.85f);
        float right = rect.Right - pad;
        dl.Text(age, right - ageW, l1, px * 0.85f, th.Muted, v);
        float titleEnd = right - ageW - th.S(16);
        var pill = new PillPlace(top + rowH * 0.32f, l1, th.Muted);
        if (item.IsDraft) titleEnd -= Pill(dl, th, DraftMark, titleEnd, pill, v);
        if (item.Team) titleEnd -= Pill(dl, th, TeamMark, titleEnd, pill with { Color = th.Accent }, v);
        if (item.MyVote == InboxVote.Approved) titleEnd -= Pill(dl, th, "approved", titleEnd, pill with { Color = th.Success }, v);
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

    /// <summary>A small pill ("draft", "team", "×3"), right-aligned at <paramref name="right"/>; returns the width it took.</summary>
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

    /// <summary>What Enter does to the row under the cursor: a pull request opens in the review.</summary>
    internal string EnterHint => Selected is { IsPullRequest: true } ? "review" : "open";

    private void DrawFooter(DrawList dl, Theme th, RectF panel, float footerH, float pad, float v)
    {
        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        float fb = Widgets.Baseline(dl, th.UiPx * 0.82f, fy, footerH);
        dl.PushClip(new RectF(panel.X, fy, panel.W - th.S(10), footerH));
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, fb, v, th.S(14));
        if (DetailsOpen) DetailsHints(ref hints);
        else ListHints(ref hints);
        dl.PopClip();
    }

    private void ListHints(ref FooterHints hints)
    {
        hints.Add(InboxOverlayKeys.Arrows, "move");
        bool pullRequest = Selected is { IsPullRequest: true };
        if (_filtering)
        {
            hints.Add(InboxOverlayKeys.Enter, EnterHint);
            if (pullRequest) hints.Add(InboxOverlayKeys.Details, "details");
            hints.Add(InboxOverlayKeys.Esc, "clear filter");
        }
        else
        {
            if (pullRequest)
            {
                hints.Add(InboxOverlayKeys.Left, "fold");
                hints.Add(InboxOverlayKeys.Details, "details");
            }
            else hints.Add(InboxOverlayKeys.Fold, "fold");
            hints.Add(InboxOverlayKeys.Groups, "group");
            hints.Add(InboxOverlayKeys.Enter, EnterHint);
            hints.Add(InboxOverlayKeys.New, "worktree");
            hints.Add(InboxOverlayKeys.Browser, "browser");
            hints.Add(InboxOverlayKeys.Slash, "filter");
            hints.Add(InboxOverlayKeys.Refresh, "refresh");
            hints.Add(InboxOverlayKeys.Esc, "close");
        }
    }
}

/// <summary>Key names of the footer hints, one instance of each.</summary>
internal static class InboxOverlayKeys
{
    public static readonly string[] Arrows = ["↑", "↓"], Fold = ["←", "→"], Groups = ["1-9"], Enter = ["↵"], Esc = ["esc"], New = ["n"],
        Browser = ["o"], Slash = ["/"], Refresh = ["r"], Left = ["←"], Details = ["→"], Back = ["←", "esc"];
}
