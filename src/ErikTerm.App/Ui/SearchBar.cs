using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Vim;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

internal enum SearchKeyResult { Handled, NotHandled, Close, Previous, Next }

/// <summary>
/// The lines a search is limited to (SearchInCommand): one command, from its prompt to the end of its output, absolute
/// and inclusive. <see cref="Follows"/>: the command was still running, so its output ends where the next prompt
/// starts, once there is one.
/// </summary>
internal readonly record struct SearchScope(long First, long Last, bool Follows);

/// <summary>
/// Ctrl+Shift+F: a floating find bar in the top-right corner of a pane. Searches the scrollback and
/// screen as you type (incrementally, a bounded number of rows per frame), highlights every match
/// and outlines the current one; Enter/↑ goes to older matches, Shift+Enter/↓ to newer ones.
/// The bar moves to the bottom right while it would lie over the current match (Ui/SearchBarDock.cs).
/// <para>
/// SearchInCommand limits the search to one command's lines (<see cref="OpenIn"/>): a third chip shows that and
/// switches the limit off and on again (Alt+L).
/// </para>
/// <para>
/// Vim mode's / and ? use the same engine and highlights without the bar (<see cref="BeginVim"/>): vim draws its own
/// prompt, moves its cursor between matches and says which one is current; the highlights stay until :noh.
/// </para>
/// </summary>
internal sealed class SearchBar : IVimSearch<Pane>
{
    private enum Hit { None, Field, Case, Regex, Scope, Previous, Next, Close }

    public readonly TerminalSearch Engine = new();
    TerminalSearch IVimSearch<Pane>.Engine => Engine;

    private bool _open;
    private Tween _visible = new(0);
    private Tween _pulse = new(0);
    private float _animMs = 160;
    private string _query = "";
    // The bar opened with text already in the field (the last search, or a selection): all of it is selected, so typing
    // replaces it instead of adding to it, as a browser's or an editor's find box does.
    private bool _querySelected;
    private bool _caseSensitive, _regex;
    private long _caretResetAt;

    // The current match, by index and by value (indices shift when old lines drop off).
    private int _current = -1;
    private SearchMatch _currentMatch;
    private bool _hasCurrent, _userPicked, _revealPending;
    private bool _held; // the current match came from outside (the search across panes) and the scan hasn't reached it yet
    private int _seenRevision = -1;
    private long _anchorLine;
    private int _anchorCol;

    // Last layout, for hit-testing.
    private RectF _panel, _caseChip, _regexChip, _scopeChip, _prevButton, _nextButton, _closeButton;
    private Hit _hover;

    // Where the bar sits: top right, or bottom right while it would lie over the current match there. Off a match that
    // isn't the current one it only moves at rest: after the view settled on a match, or a moment after the last typing.
    private const int TypingRestMs = 400;
    private bool _atBottom, _viewSettled, _typed;
    private long _typedAt;
    private Tween _dock = new(0);
    private SearchBarDock.Layout _layout;

    // The command the search was opened in (SearchInCommand), and whether the search is limited to it right now.
    private SearchScope? _scope;
    private bool _limited;

    // Scrollbar markers, rebuilt when the matches or the history size change.

    // Vim mode's search (no bar): its own pattern, so the bar's query survives.
    private bool _vim;
    private string _vimPattern = "";
    private bool _vimCase;
    private bool _barShown = true; // the fade belongs to the bar (false: to vim's highlights, which have no bar)

    public Pane? Pane { get; private set; }
    public bool IsOpen => _open;
    /// <summary>Vim mode is searching (highlights showing, no bar).</summary>
    public bool IsVim => _vim;
    /// <summary>The bar is open or vim is searching: the engine scans and highlights draw.</summary>
    public bool IsActive => _open || _vim;
    public string Query => _query;
    /// <summary>The whole query is selected: what is typed or pasted next replaces it.</summary>
    public bool QuerySelected => _querySelected;
    public bool IsVisible(long now) => _open || _visible.Value(now) > 0.001f;
    public bool IsAnimating(long now) => _visible.IsAnimating(now) || _pulse.IsAnimating(now) || _dock.IsAnimating(now) || (IsActive && !Engine.Complete);

    /// <summary>The bar sits at the bottom right of its pane (it would cover a match at the top).</summary>
    public bool AtBottom => _atBottom;

    /// <summary>The lines the search is limited to right now, or null: the whole pane.</summary>
    public SearchScope? Scope => _limited ? _scope : null;

    /// <summary>The bar was opened in one command (the chip that switches the limit shows), limited to it or not.</summary>
    public bool HasScope => _scope is not null;

    /// <summary>The lines the open bar's search is limited to in <paramref name="pane"/> (a rail in its gutter shows them), or null.</summary>
    public SearchScope? ScopeIn(Pane pane) => _open && ReferenceEquals(pane, Pane) ? Scope : null;

    /// <summary>The caret blinks while open; this is when it next changes.</summary>
    public int MsUntilCaretChange(long now)
    {
        if (!_open) return int.MaxValue;
        int phase = (int)((now - _caretResetAt) % 1060);
        int caret = phase < 600 ? 600 - phase : 1060 - phase;
        // Sooner, when typing has just stopped: the bar then looks whether it hides a match (Dock).
        return _typed ? Math.Min(caret, (int)Math.Max(1, _typedAt + TypingRestMs - now)) : caret;
    }

    public SearchMatch? Current => _hasCurrent ? _currentMatch : null;

    public void Open(Pane pane, string? initialQuery, Theme th, long anchorLine, int anchorCol, long now)
    {
        _vim = false;
        _held = false;
        _barShown = true;
        if (!ReferenceEquals(Pane, pane)) Engine.Restart();
        Pane = pane;
        _animMs = th.AnimationMs;
        if (initialQuery is not null) _query = initialQuery;
        _querySelected = _query.Length > 0;
        _open = true;
        _visible.Set(1, now, _animMs);
        _caretResetAt = now;
        _anchorLine = anchorLine;
        _anchorCol = anchorCol;
        _hasCurrent = false;
        _userPicked = false;
        _revealPending = true;
        _seenRevision = -1;
        _hover = Hit.None;
        _scope = null;
        _limited = false;
        _atBottom = false;
        _viewSettled = false;
        _typed = _query.Length > 0; // the last search is searched again: as if it had just been typed
        _typedAt = now;
        _dock.Snap(0);
    }

    /// <summary>
    /// Opens the bar limited to one command's lines (SearchInCommand). The limit can be switched off and on from the
    /// bar; opening the bar the usual way searches the whole pane again.
    /// </summary>
    public void OpenIn(Pane pane, SearchScope scope, string? initialQuery, Theme th, long anchorLine, int anchorCol, long now)
    {
        Open(pane, initialQuery, th, anchorLine, anchorCol, now);
        _scope = scope;
        _limited = true;
    }

    /// <summary>Switches the limit to the command off or on again (the chip, Alt+L); nothing without one.</summary>
    public void ToggleScope(long now)
    {
        if (_scope is null) return;
        _limited = !_limited;
        _caretResetAt = now;
    }

    /// <summary>
    /// Opens the bar on a match found elsewhere (search across panes) with its query: that match is current and outlined
    /// straight away, while the scan of this pane catches up.
    /// </summary>
    public void OpenAt(Pane pane, string query, bool caseSensitive, bool regex, SearchMatch match, Theme th, long now)
    {
        Open(pane, query, th, match.StartLine, match.StartCol, now);
        _caseSensitive = caseSensitive;
        _regex = regex;
        Engine.SetQuery(query, caseSensitive, regex);
        _revealPending = false;
        _userPicked = true;
        _held = true;
        _hasCurrent = false;
        SetCurrent(match, now);
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.8f);
    }

    /// <summary>Drops the pane reference once it is gone (closed, or its tab closed).</summary>
    /// <summary>
    /// The pane reflowed: matches are re-found by the engine (it watches Terminal.ReflowCount), but the current match
    /// and the scrollbar marks refer to old line numbers. Pick a match afresh, without moving the view.
    /// </summary>
    public void OnReflow()
    {
        Engine.Restart();
        _current = -1;
        _hasCurrent = false;
        _userPicked = false;
        _revealPending = false;
        _held = false;
        _seenRevision = -1;
        _scope = null; // its lines were renumbered too, like a selection's
        _limited = false;
        if (Pane is { } p) { _anchorLine = p.Term.ViewTopLine + p.Term.Rows - 1; _anchorCol = p.Term.Columns; }
    }

    // ---- Vim mode ---------------------------------------------------------------------------

    /// <summary>
    /// Vim's search: highlights every match of <paramref name="pattern"/> (vim syntax, smartcase) in
    /// <paramref name="pane"/> without showing the bar (closing it if it was open).
    /// </summary>
    public void BeginVim(Pane pane, string pattern, Theme th, long now)
    {
        _open = false;
        _barShown = false;
        if (!ReferenceEquals(Pane, pane)) Engine.Restart();
        Pane = pane;
        _animMs = th.AnimationMs;
        if (!_vim || _vimPattern != pattern) { _hasCurrent = false; _current = -1; }
        _vim = true;
        _vimPattern = ErikTerm.Ui.VimMode.VimSearch.ToRegex(pattern);
        _vimCase = ErikTerm.Ui.VimMode.VimSearch.CaseSensitive(pattern);
        _userPicked = true;
        _revealPending = false;
        _visible.Set(1, now, _animMs);
    }

    /// <summary>:noh, leaving vim mode, or an empty / prompt: no more highlights.</summary>
    public void EndVim(long now)
    {
        if (!_vim) return;
        _vim = false;
        _hasCurrent = false;
        _visible.Set(0, now, _animMs * 0.8f);
    }

    /// <summary>Scans the rest of the terminal now (vim's n / Enter need every match), within a time budget.</summary>
    public void CompleteScan(Terminal t, double budgetMs = 60)
    {
        if (!IsActive) return;
        ApplyScope(t);
        Engine.SetQuery(_vim ? _vimPattern : _query, _vim ? _vimCase : _caseSensitive, _vim || _regex);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!Engine.Complete && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < budgetMs) Engine.Step(t, 4000);
    }

    /// <summary>The match vim's cursor is on (outlined), or none.</summary>
    public void SetCurrent(SearchMatch? match, long now)
    {
        if (match is not { } m) { _hasCurrent = false; return; }
        if (_hasCurrent && m == _currentMatch) return;
        _currentMatch = m;
        _hasCurrent = true;
        _current = Engine.IndexOf(m);
        _pulse.Snap(1);
        _pulse.Set(0, now, 420);
    }

    /// <summary>The vim pattern's regex error, if any.</summary>
    public string? VimError => _vim ? Engine.Error : null;

    public void Detach(Pane pane)
    {
        if (!ReferenceEquals(Pane, pane)) return;
        _vim = false;
        _open = false;
        _visible.Snap(0);
        Pane = null;
        Engine.Restart();
    }

    // ---- Per-frame update (terminal locked) --------------------------------------------------

    /// <summary>
    /// Advances the scan within a time budget and keeps the current match. Returns the match to
    /// scroll to when the view should move (the first result while you type, if it's off screen).
    /// </summary>
    public SearchMatch? Update(Terminal t, long now)
    {
        if (!IsActive || Pane is null) return null;
        if (_vim)
        {
            UpdateVim(t);
            return null;
        }
        var reveal = UpdateMatches(t, now);
        Dock(t, now);
        return reveal;
    }

    /// <summary>
    /// The engine's limit follows the bar's: the command's lines while limited, else everything (vim's search too).
    /// True when it changed.
    /// </summary>
    private bool ApplyScope(Terminal t)
    {
        if (_vim || !_limited || _scope is not { } scope) return Engine.ClearScope();
        if (scope.Follows && t.PromptLine > scope.First && t.FindPrompt(scope.First, 1) is { } next)
        {
            // The command has ended: its block stops before the prompt that came after it (looked up this once).
            scope = scope with { Last = next - 1, Follows = false };
            _scope = scope;
        }
        return Engine.SetScope(scope.First, scope.Follows ? long.MaxValue : scope.Last);
    }

    /// <summary>Moves the bar to the other place when it lies over a match where it is (Ui/SearchBarDock.cs).</summary>
    private void Dock(Terminal t, long now)
    {
        bool typingRests = _typed && now - _typedAt >= TypingRestMs && Engine.Complete;
        bool settled = (_viewSettled || typingRests) && _hover == Hit.None; // not from under the pointer for a match that isn't the current one
        _viewSettled = false;
        if (typingRests) _typed = false;
        if (!_open) return;
        var view = new SearchBarDock.View(t.ViewTopLine, t.Rows, t.Columns);
        if (!SearchBarDock.ShouldMove(_atBottom, in _layout, in view, Current, Engine, settled)) return;
        _atBottom = !_atBottom;
        _dock.Set(_atBottom ? 1 : 0, now, _animMs);
    }

    /// <summary>The view came to rest on a match (WindowSearch): the bar may move off another match it hides.</summary>
    public void ViewSettled() => _viewSettled = true;

    /// <summary>Where the bar's two places and the pane's cells are on screen (set when drawn; tests set it directly).</summary>
    internal void SetLayout(in SearchBarDock.Layout layout) => _layout = layout;

    private SearchMatch? UpdateMatches(Terminal t, long now)
    {
        bool rescoped = ApplyScope(t);
        if (Engine.SetQuery(_query, _caseSensitive, _regex) || rescoped)
        {
            _typed = true;
            _typedAt = now;
            _hasCurrent = false;
            _userPicked = false;
            _revealPending = true;
            _held = false;
            _seenRevision = -1;
        }

        ScanForAFrame(t);

        if (_held && Engine.Complete) { _held = false; _seenRevision = -1; }
        if (Engine.Revision == _seenRevision) return null;
        _seenRevision = Engine.Revision;
        if (_held) return null;

        if (Engine.Matches.Count == 0) { _current = -1; _hasCurrent = false; return null; }
        KeepCurrentMatch(now);

        // Reveal the auto-picked match once, when it's off screen; never fight the user's scrolling.
        if (_revealPending && !_userPicked && (Engine.Complete || !IsVisibleIn(t, _currentMatch)))
        {
            _revealPending = false;
            return IsVisibleIn(t, _currentMatch) ? null : _currentMatch;
        }
        return null;
    }

    /// <summary>Vim moves its own cursor between matches; just keep scanning.</summary>
    private void UpdateVim(Terminal t)
    {
        ApplyScope(t);
        Engine.SetQuery(_vimPattern, _vimCase, true);
        ScanForAFrame(t);
        if (_hasCurrent && Engine.IndexOf(_currentMatch) < 0) _hasCurrent = false;
    }

    private void ScanForAFrame(Terminal t)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        do Engine.Step(t, 1500);
        while (!Engine.Complete && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < 4);
    }

    /// <summary>After the matches changed: the same match again if it is still there, else the nearest one, pulsing when it changed.</summary>
    private void KeepCurrentMatch(long now)
    {
        var matches = Engine.Matches;
        int previous = _current;
        int index = CurrentMatchIndex();
        bool changed = !_hasCurrent || matches[index] != _currentMatch;
        _current = index;
        _currentMatch = matches[index];
        _hasCurrent = true;
        if (changed && previous != index) _pulse.Snap(1);
        if (changed) _pulse.Set(0, now, 420);
    }

    private int CurrentMatchIndex()
    {
        int index = _hasCurrent ? Engine.IndexOf(_currentMatch) : -1;
        if (index >= 0) return index;
        if (_hasCurrent && _userPicked) index = Engine.LastAtOrBefore(_currentMatch.StartLine, _currentMatch.StartCol);
        else index = Engine.LastAtOrBefore(_anchorLine, _anchorCol);
        return index < 0 ? 0 : index;
    }

    private static bool IsVisibleIn(Terminal t, SearchMatch m) =>
        m.StartLine >= t.ViewTopLine && m.EndLine < t.ViewTopLine + t.Rows;

    /// <summary>Steps to an older (-1) or newer (+1) match, wrapping. Returns it so the caller can scroll there.</summary>
    public SearchMatch? Step(int delta, long now)
    {
        var matches = Engine.Matches;
        if (matches.Count == 0) return null;
        int i = _hasCurrent ? Engine.IndexOf(_currentMatch) : -1;
        if (i < 0) i = Math.Clamp(_current, 0, matches.Count - 1);
        else i = ((i + delta) % matches.Count + matches.Count) % matches.Count;
        _current = i;
        _currentMatch = matches[i];
        _hasCurrent = true;
        _userPicked = true;
        _revealPending = false;
        _held = false;
        _pulse.Snap(1);
        _pulse.Set(0, now, 420);
        return _currentMatch;
    }

    // ---- Input ------------------------------------------------------------------------------

    public void HandleText(string text, long now)
    {
        if (!_open) return;
        if (_querySelected) ClearQuery();
        _query += text.Replace("\n", " ").Replace("\r", "");
        _caretResetAt = now;
    }

    public SearchKeyResult HandleKey(uint key, ushort mod, long now)
    {
        if (!_open) return SearchKeyResult.NotHandled;
        bool ctrl = (mod & Sdl.KMOD_CTRL) != 0, shift = (mod & Sdl.KMOD_SHIFT) != 0, alt = (mod & Sdl.KMOD_LALT) != 0;
        _caretResetAt = now;
        switch (key)
        {
            case Sdl.K_ESCAPE: return SearchKeyResult.Close;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: return shift ? SearchKeyResult.Next : SearchKeyResult.Previous;
            case Sdl.K_UP: return SearchKeyResult.Previous;
            case Sdl.K_DOWN: return SearchKeyResult.Next;
            case Sdl.K_BACKSPACE: DeleteBack(ctrl); return SearchKeyResult.Handled;
            // The caret is at the end already: these keep the text, so the next key adds to it.
            case Sdl.K_RIGHT or Sdl.K_END when _querySelected: _querySelected = false; return SearchKeyResult.Handled;
        }
        if (alt && !ctrl) return HandleAltKey(key, now);
        return ctrl && !shift ? HandleCtrlKey(key, now) : SearchKeyResult.NotHandled;
    }

    /// <summary>Backspace: one character, or with Ctrl the last word; all of it while it is selected.</summary>
    private void DeleteBack(bool word)
    {
        if (_query.Length == 0) return;
        if (_querySelected) ClearQuery();
        else if (word)
        {
            string trimmed = _query.TrimEnd();
            int cut = trimmed.LastIndexOf(' ');
            _query = cut < 0 ? "" : trimmed[..(cut + 1)];
        }
        else _query = _query[..^(char.IsLowSurrogate(_query[^1]) && _query.Length > 1 ? 2 : 1)];
    }

    private SearchKeyResult HandleAltKey(uint key, long now)
    {
        switch (key)
        {
            case 'c': ToggleCase(now); return SearchKeyResult.Handled;
            case 'r': ToggleRegex(now); return SearchKeyResult.Handled;
            case 'l' when _scope is not null: ToggleScope(now); return SearchKeyResult.Handled;
            default: return SearchKeyResult.NotHandled;
        }
    }

    private SearchKeyResult HandleCtrlKey(uint key, long now)
    {
        switch (key)
        {
            case 'r': CycleMode(now); return SearchKeyResult.Handled; // wezterm: cycle match mode
            case 'u': ClearQuery(); return SearchKeyResult.Handled;
            case 'n': return SearchKeyResult.Next;
            case 'p': return SearchKeyResult.Previous;
            default: return SearchKeyResult.NotHandled;
        }
    }

    private void ClearQuery()
    {
        _query = "";
        _querySelected = false;
    }

    public void ToggleCase(long now) { _caseSensitive = !_caseSensitive; _caretResetAt = now; }
    public void ToggleRegex(long now) { _regex = !_regex; _caretResetAt = now; }

    private void CycleMode(long now)
    {
        // insensitive → case-sensitive → regex → insensitive
        if (_regex) { _regex = false; _caseSensitive = false; }
        else if (_caseSensitive) _regex = true;
        else _caseSensitive = true;
        _caretResetAt = now;
    }

    public void Paste(string text, long now) => HandleText(text, now);

    private Hit HitTest(float x, float y)
    {
        if (!_open || !_panel.Contains(x, y)) return Hit.None;
        if (_caseChip.Contains(x, y)) return Hit.Case;
        if (_regexChip.Contains(x, y)) return Hit.Regex;
        if (_scope is not null && _scopeChip.Contains(x, y)) return Hit.Scope;
        if (_prevButton.Contains(x, y)) return Hit.Previous;
        if (_nextButton.Contains(x, y)) return Hit.Next;
        if (_closeButton.Contains(x, y)) return Hit.Close;
        return Hit.Field;
    }

    public bool Contains(float x, float y) => _open && _panel.Contains(x, y);

    /// <summary>Returns true when the pointer is over the bar (so the caller shows a pointer cursor).</summary>
    public bool HandleMouseMove(float x, float y)
    {
        _hover = HitTest(x, y);
        return _hover != Hit.None;
    }

    /// <summary>Clicks on the bar's buttons; null when the click wasn't on the bar.</summary>
    public SearchKeyResult? HandleMouseDown(float x, float y, long now)
    {
        switch (HitTest(x, y))
        {
            case Hit.None: return null;
            case Hit.Case: ToggleCase(now); return SearchKeyResult.Handled;
            case Hit.Regex: ToggleRegex(now); return SearchKeyResult.Handled;
            case Hit.Scope: ToggleScope(now); return SearchKeyResult.Handled;
            case Hit.Previous: return SearchKeyResult.Previous;
            case Hit.Next: return SearchKeyResult.Next;
            case Hit.Close: return SearchKeyResult.Close;
            default: _querySelected = false; _caretResetAt = now; return SearchKeyResult.Handled; // a click in the field puts the caret at the end
        }
    }

    // ---- Drawing ----------------------------------------------------------------------------

    /// <summary>Where the visible terminal lines are, for drawing the matches on them.</summary>
    private readonly record struct HighlightGrid(float Ox, float Oy, long Top, long Bottom, int Columns, int CellW, int CellH, float Radius, float Alpha);

    /// <summary>Match highlights for <paramref name="pane"/>, under the glyphs (the scrollbar's markers: ScrollbarRenderer.cs).</summary>
    public void DrawHighlights(DrawList dl, Pane pane, float ox, float oy, Theme th, float appear)
    {
        if (!ReferenceEquals(pane, Pane)) return;
        long now = Environment.TickCount64;
        float v = _visible.Value(now) * appear;
        if (v <= 0.002f || (Engine.Matches.Count == 0 && !_held)) return;

        var t = pane.Term;
        var matches = Engine.Matches;
        int ch = dl.Fonts.CellHeight;
        long top = t.ViewTopLine, bottom = top + t.Rows - 1;
        var grid = new HighlightGrid(ox, oy, top, bottom, t.Columns, dl.Fonts.CellWidth, ch, MathF.Max(2, MathF.Round(ch * 0.18f)), v);

        for (int i = Engine.LowerBound(top - 16); i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.StartLine > bottom) break;
            if (m.EndLine >= top) DrawMatch(dl, th, m, grid, now);
        }
        // The scan may not have reached the held match yet; once it has, the loop above drew it.
        if (_held && _hasCurrent && Engine.IndexOf(_currentMatch) < 0 && _currentMatch.EndLine >= top && _currentMatch.StartLine <= bottom)
            DrawMatch(dl, th, _currentMatch, grid, now);
    }

    private void DrawMatch(DrawList dl, Theme th, SearchMatch m, in HighlightGrid g, long now)
    {
        bool current = _hasCurrent && m == _currentMatch;
        for (long line = Math.Max(m.StartLine, g.Top); line <= Math.Min(m.EndLine, g.Bottom); line++)
        {
            int c0 = line == m.StartLine ? m.StartCol : 0;
            int c1 = line == m.EndLine ? m.EndCol : g.Columns - 1;
            var r = new RectF(g.Ox + c0 * g.CellW, g.Oy + (line - g.Top) * g.CellH, (c1 - c0 + 1) * g.CellW, g.CellH);
            if (current) DrawCurrentMatchLine(dl, th, r, g, now);
            else dl.RoundRect(r.Inset(MathF.Max(0, th.S(0.5f))), g.Radius, th.Accent, 0.26f * g.Alpha);
        }
    }

    private void DrawCurrentMatchLine(DrawList dl, Theme th, RectF r, in HighlightGrid g, long now)
    {
        float pulse = Ease.OutCubic(_pulse.Value(now));
        var outer = Grow(r, th.S(1.5f) + pulse * th.S(3));
        dl.Shadow(outer, g.Radius + th.S(2), th.S(6), 0.35f * g.Alpha);
        dl.RoundRect(r, g.Radius, th.Accent, 0.46f * g.Alpha);
        Outline(dl, outer, g.Radius + th.S(1.5f), MathF.Max(1.5f, th.S(1.5f)), th.Accent, g.Alpha * (1 - 0.4f * pulse));
    }

    private static RectF Grow(RectF r, float d) => new(r.X - d, r.Y - d, r.W + 2 * d, r.H + 2 * d);

    /// <summary>A rounded outline: the filled shape clipped to four bands along its edges.</summary>
    public static void Outline(DrawList dl, RectF r, float radius, float thickness, uint rgb, float a)
    {
        ReadOnlySpan<RectF> bands =
        [
            new(r.X, r.Y, r.W, thickness),
            new(r.X, r.Bottom - thickness, r.W, thickness),
            new(r.X, r.Y + thickness, thickness, r.H - 2 * thickness),
            new(r.Right - thickness, r.Y + thickness, thickness, r.H - 2 * thickness),
        ];
        foreach (var band in bands)
        {
            dl.PushClip(band);
            dl.RoundRect(r, radius, rgb, a);
            dl.PopClip();
        }
    }

    public void Draw(DrawList dl, Theme th, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f || Pane is null || !_barShown) return;
        RectF pr = Pane.Rect.Value(now);

        float px = th.UiPx * 0.95f;
        float h = MathF.Round(px * 2.6f);
        float width = MathF.Round(MathF.Min(th.S(440), pr.W - th.S(24)));
        if (width < th.S(160)) return;
        // Top right, or bottom right while it would cover a match there: it slides in from the edge it sits at.
        float left = MathF.Round(pr.Right - th.S(14) - width), top = MathF.Round(pr.Y + th.S(10)), bottom = MathF.Round(pr.Bottom - th.S(10) - h);
        float air = th.S(4); // around the bar: the current match's outline is a little larger than its cells
        _layout = new SearchBarDock.Layout(new RectF(left - air, top - air, width + 2 * air, h + 2 * air), new RectF(left - air, bottom - air, width + 2 * air, h + 2 * air),
            MathF.Round(pr.X), MathF.Round(pr.Y), dl.Fonts.CellWidth, dl.Fonts.CellHeight);
        float dock = _dock.Value(now);
        float slide = (1 - Ease.OutCubic(v)) * th.S(-10) * (_atBottom ? -1 : 1);
        var panel = new RectF(left, MathF.Round(top + (bottom - top) * dock + slide), width, h);
        _panel = panel;
        Widgets.FloatingPanel(dl, th, panel, th.S(12), v);

        float pad = th.S(12);
        float baseline = Widgets.Baseline(dl, px, panel.Y, h);
        float x = panel.X + pad;
        x += dl.Glyph(Icons.Search, x, baseline, px * 1.05f, th.Accent, v) + th.S(10);

        // Right side, laid out right-to-left: close, next, previous | regex, case | counter.
        float btn = MathF.Round(h - th.S(14));
        float right = panel.Right - th.S(7);
        _closeButton = new RectF(right - btn, panel.Y + (h - btn) / 2, btn, btn);
        right -= btn + th.S(2);
        _nextButton = _closeButton with { X = right - btn };
        right -= btn + th.S(2);
        _prevButton = _closeButton with { X = right - btn };
        right -= btn + th.S(8);
        bool hasMatches = Engine.Matches.Count > 0;
        IconButton(dl, th, _closeButton, Icons.Close, _hover == Hit.Close, true, v);
        IconButton(dl, th, _nextButton, Icons.ArrowDown, _hover == Hit.Next, hasMatches, v);
        IconButton(dl, th, _prevButton, Icons.ArrowUp, _hover == Hit.Previous, hasMatches, v);
        dl.Rect(new RectF(right, panel.Y + th.S(10), MathF.Max(1, th.S(1)), h - th.S(20)), th.Border, v);
        right -= th.S(8);

        _regexChip = Chip(dl, th, Hit.Regex, right, panel, v);
        right = _regexChip.X - th.S(4);
        _caseChip = Chip(dl, th, Hit.Case, right, panel, v);
        right = _caseChip.X - th.S(10);
        // Opened in one command: lit while limited to it, a click widens the search and limits it again. A narrow bar
        // has no room for it next to the query: the rail in the gutter still shows the limit, and Alt+L switches it.
        _scopeChip = default;
        if (_scope is not null && panel.W >= th.S(290))
        {
            _scopeChip = Chip(dl, th, Hit.Scope, _caseChip.X - th.S(4), panel, v);
            right = _scopeChip.X - th.S(10);
        }

        // Counter.
        string counter = Counter();
        uint counterRgb = th.Muted;
        if (Engine.Error is not null) counterRgb = th.Danger;
        else if (_query.Length > 0 && !hasMatches && Engine.Complete) counterRgb = Colors.Mix(th.Danger, th.Muted, 0.35f);
        float counterPx = px * 0.85f;
        float counterW = counter.Length > 0 ? dl.Measure(counter, counterPx) : 0;
        if (right - counterW < x) counterW = 0; // a narrow bar: no counter rather than one that runs out of the bar
        if (counterW > 0) dl.Text(counter, right - counterW, baseline, counterPx, counterRgb, v);
        right -= counterW + th.S(10);

        DrawQuery(dl, th, new RectF(x, panel.Y, MathF.Max(0, right - x), h), baseline, v, now);
    }

    /// <summary>The query field: scrolls so the end (and caret) stays visible, and shows the text selected while it is (<see cref="QuerySelected"/>).</summary>
    private void DrawQuery(DrawList dl, Theme th, RectF field, float baseline, float v, long now)
    {
        float px = th.UiPx * 0.95f, x = field.X;
        float typedW = dl.Measure(_query, px);
        float shift = MathF.Max(0, typedW + th.S(4) - field.W);
        var m = dl.MetricsFor(px);
        dl.PushClip(field);
        if (_querySelected && _open)
            dl.RoundRect(new RectF(x - shift - th.S(2), baseline - m.Ascender, typedW + th.S(4), m.Height), th.S(3), th.Accent, 0.32f * v);
        if (_query.Length == 0) dl.Text(_limited ? "Find in this command" : "Find in scrollback", x, baseline, px, th.Muted, v);
        else dl.Text(_query, x - shift, baseline, px, Engine.Error is null ? th.PanelFg : th.Danger, v);
        if (_open && (now - _caretResetAt) % 1060 < 600)
        {
            dl.Rect(new RectF(x - shift + typedW + th.S(1), baseline - m.Ascender + th.S(1), MathF.Max(1, th.S(2)), m.Height - th.S(2)), th.Accent, v);
        }
        dl.PopClip();
    }

    private string _counter = "";
    private (int Current, int Count, bool Complete, bool Truncated, bool Error, bool Empty, bool Has) _counterKey;

    /// <summary>"3 of 17", rebuilt only when it changes (no per-frame strings).</summary>
    private string Counter()
    {
        (int Current, int Count, bool Complete, bool Truncated, bool Error, bool Empty, bool Has) key =
            (_current, Engine.Matches.Count, Engine.Complete, Engine.Truncated, Engine.Error is not null, _query.Length == 0, _hasCurrent);
        if (key == _counterKey && _counter.Length > 0) return _counter;
        _counterKey = key;
        if (key.Error) _counter = "Invalid regex";
        else if (key.Empty) _counter = "";
        else if (key.Count == 0) _counter = key.Complete ? "No results" : "Searching…";
        else
        {
            string total = key.Truncated ? $"{key.Count}+" : key.Count.ToString();
            _counter = (key.Has ? $"{key.Current + 1} of {total}" : total) + (key.Complete ? "" : "…");
        }
        return _counter;
    }

    /// <summary>
    /// The regex (".*"), case ("Aa") or command ("In command", "cmd" in a narrow bar) toggle, right-aligned at
    /// <paramref name="right"/> and centred in the bar's height.
    /// </summary>
    private RectF Chip(DrawList dl, Theme th, Hit which, float right, RectF bar, float v)
    {
        string label = which switch { Hit.Regex => ".*", Hit.Case => "Aa", _ => bar.W >= th.S(400) ? "In command" : "cmd" };
        bool on = which switch { Hit.Regex => _regex, Hit.Case => _caseSensitive, _ => _limited }, hover = _hover == which;
        float px = th.UiPx * 0.95f * 0.82f, top = bar.Y, h = bar.H;
        float tw = dl.Measure(label, px, FontStyle.Bold);
        float ch = MathF.Round(h - th.S(16));
        float w = MathF.Round(MathF.Max(ch * 1.25f, tw + th.S(12)));
        var r = new RectF(right - w, MathF.Round(top + (h - ch) / 2), w, ch);
        if (on) dl.Panel(r, th.S(6), Colors.Mix(th.PanelBg, th.Accent, 0.28f), v, th.Accent, 0.8f * v);
        else if (hover) dl.RoundRect(r, th.S(6), th.PanelFg, 0.09f * v);
        var m = dl.MetricsFor(px);
        uint labelRgb = hover ? th.PanelFg : th.Muted;
        if (on) labelRgb = th.Accent;
        dl.Text(label, r.X + (w - tw) / 2, MathF.Round(r.Y + (ch - m.Height) / 2 + m.Ascender), px, labelRgb, v, FontStyle.Bold);
        return r;
    }

    private static void IconButton(DrawList dl, Theme th, RectF r, int icon, bool hover, bool enabled, float v)
    {
        float px = th.UiPx * 0.95f * 0.95f;
        float a
 = v * (enabled ? 1 : 0.4f);
        if (hover && enabled) dl.RoundRect(r, th.S(6), th.PanelFg, 0.10f * v);
        var g = dl.Atlas.Get(icon, FontStyle.Regular, px);
        var m = dl.MetricsFor(px);
        float gx = r.X + (r.W - g.Advance) / 2;
        dl.Glyph(icon, gx, MathF.Round(r.Y + (r.H - m.Height) / 2 + m.Ascender), px, hover && enabled ? th.PanelFg : th.Muted, a);
    }
}
