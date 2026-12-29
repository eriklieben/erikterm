using ErikTerm.App.Automations;
using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>One agent pane as the overview lists it (texts prepared by the caller).</summary>
internal sealed record AgentRow<TPane>(TPane Pane, int TabIndex, uint WindowId, int TabId, AgentState State, string Title, string Detail, string Where, string Age, AgentUsage? Usage, bool Focused, long Since,
    AgentPrompt? Prompt = null)
    where TPane : class;

internal static class AgentRows
{
    /// <summary>
    /// The rows with the ones near you first: <paramref name="focused"/>'s own, then the others of window
    /// <paramref name="windowId"/>, then the rest; each part keeps its order.
    /// </summary>
    public static IEnumerable<AgentRow<TPane>> HereFirst<TPane>(IEnumerable<AgentRow<TPane>> rows, TPane focused, uint windowId) where TPane : class =>
        rows.OrderByDescending(r => ReferenceEquals(r.Pane, focused)).ThenByDescending(r => r.WindowId == windowId);
}

/// <summary>
/// Ctrl+Shift+A: every pane running a coding agent, across tabs, most urgent first (waiting, done, working, idle):
/// state, agent, directory, last message, time in state, cost and context use. Enter (or a click) jumps there.
/// A permission prompt that can be read off the screen (<see cref="AgentPrompts"/>) offers its one-time answers on the
/// row: Y / N for the selected row or a click, with what it asks about shown under the list. Under it all, the
/// Automations section: each [[automation]]'s schedule, next run, last run (when, how it went, cost), missed and enabled.
/// </summary>
internal sealed class AgentsOverlay<TPane> where TPane : class
{
    private List<AgentRow<TPane>> _rows = [];
    private int _selected;
    private bool _open;
    private Tween _visible = new(0), _highlight = new(0);
    private float _animMs = 160;
    private RectF _list;
    private float _rowH;
    private string _total = "";

    /// <summary>Rebuilds the rows (called on open and about twice a second while open).</summary>
    public Func<List<AgentRow<TPane>>>? Source;
    public Action<TPane>? Jump;
    /// <summary>The user picked one of a row's answers (<see cref="AgentRow{TPane}.Prompt"/>).</summary>
    public Action<AgentRow<TPane>, AgentAnswer>? Answer;
    /// <summary>The [[automation]]s, refreshed with the rows; none: no section.</summary>
    public Func<List<AutomationLine>>? Automations;
    private List<AutomationLine> _automations = [];
    /// <summary>Enter or a click on an automation: opens it in the Automations tab.</summary>
    public Action<string>? OpenAutomation;
    private readonly List<(RectF Rect, int Index)> _automationHits = [];
    /// <summary>The agents, then the automations: one list for the arrow keys.</summary>
    private int Count => _rows.Count + _automations.Count;
    private string EnterDoes => _selected < _rows.Count ? "jump to pane" : "open";

    private readonly List<(RectF Rect, int Row, AgentAnswer Answer)> _answerHits = [];
    private const int MaxBodyRows = 4;

    public bool IsOpen => _open;
    public bool IsAnimating(long now) => _open || _visible.IsAnimating(now) || _highlight.IsAnimating(now);

    public void Open(Theme th, long now)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _visible.Set(1, now, _animMs);
        Refresh();
        _selected = 0;
        _highlight.Snap(0);
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    public void Refresh()
    {
        var current = _selected < _rows.Count ? _rows[_selected].Pane : null;
        string? automation = current is null && _selected < Count ? _automations[_selected - _rows.Count].Name : null;
        _rows = Source?.Invoke() ?? [];
        _automations = Automations?.Invoke() ?? [];
        int i = current is null ? -1 : _rows.FindIndex(r => r.Pane == current);
        if (automation is not null && _automations.FindIndex(a => a.Name == automation) is >= 0 and var at) i = _rows.Count + at;
        _selected = Math.Clamp(i >= 0 ? i : _selected, 0, Math.Max(0, Count - 1));
        double total = 0;
        foreach (var r in _rows) total += r.Usage?.CostUsd ?? 0;
        _total = total > 0 ? $"{AgentUsage.Cost(total)} total" : "";
    }

    /// <param name="plain">No modifier is held: Ctrl+Y must not answer.</param>
    public void HandleKey(uint key, long now, bool plain = true)
    {
        switch (key)
        {
            case 'y' or 'n' when plain: AnswerSelected(key == 'y'); break;
            case Sdl.K_ESCAPE: Close(now); break;
            case Sdl.K_UP or 'k': Select(_selected - 1, now); break;
            case Sdl.K_DOWN or 'j' or Sdl.K_TAB: Select(_selected + 1, now); break;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Activate(_selected, now); break;
        }
    }

    private void AnswerSelected(bool yes)
    {
        if (_selected < _rows.Count && _rows[_selected] is { Prompt: { } prompt } row) Answer?.Invoke(row, yes ? prompt.Yes : prompt.No);
    }

    public void HandleMouseDown(float x, float y, long now)
    {
        foreach (var hit in _answerHits)
        {
            if (!hit.Rect.Contains(x, y) || hit.Row >= _rows.Count) continue;
            Answer?.Invoke(_rows[hit.Row], hit.Answer);
            return;
        }
        if (_list.Contains(x, y) && _rowH > 0)
        {
            int i = (int)((y - _list.Y) / _rowH);
            if (i >= 0 && i < _rows.Count) { Activate(i, now); return; }
        }
        if (AutomationAt(x, y) is { } automation) { Activate(automation, now); return; }
        Close(now);
    }

    private int? AutomationAt(float x, float y)
    {
        foreach (var (rect, index) in _automationHits)
            if (rect.Contains(x, y) && index < Count) return index;
        return null;
    }

    public void HandleMouseMove(float x, float y, long now)
    {
        if (AutomationAt(x, y) is { } automation && automation != _selected) Select(automation, now);
        if (!_list.Contains(x, y) || _rowH <= 0) return;
        int i = (int)((y - _list.Y) / _rowH);
        if (i >= 0 && i < _rows.Count && i != _selected) Select(i, now);
    }

    private void Select(int i, long now)
    {
        if (Count == 0) return;
        _selected = (i % Count + Count) % Count;
        if (_selected < _rows.Count) _highlight.Set(_selected, now, _animMs * 0.6f);
    }

    private void Activate(int i, long now)
    {
        if (i < 0 || i >= Count) return;
        if (i >= _rows.Count)
        {
            string name = _automations[i - _rows.Count].Name;
            Close(now);
            OpenAutomation?.Invoke(name);
            return;
        }
        var pane = _rows[i].Pane;
        Close(now);
        Jump?.Invoke(pane);
    }

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f) return;
        dl.Rect(window, 0x000000, 0.28f * v);

        float px = th.UiPx;
        float rowH = MathF.Round(px * 3.3f);
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        float width = MathF.Round(Widgets.FitWidth(px * 48, th.S(420), window.W - th.S(48)));
        int shown = Math.Clamp(_rows.Count, 1, Math.Max(1, (int)((window.H * 0.7f - headerH - footerH) / rowH)));
        float listH = _rows.Count == 0 ? rowH : shown * rowH;
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var selectedPrompt = _selected < _rows.Count ? _rows[_selected].Prompt : null;
        float bodyLineH = MathF.Round(px * 1.35f);
        float bodyH = selectedPrompt is null ? 0 : BodyRowsWithMore(selectedPrompt) * bodyLineH + th.S(10);
        float autoLineH = MathF.Round(px * 2.7f);
        float autoH = _automations.Count == 0 ? 0 : MathF.Round(px * 2.2f) + _automations.Count * autoLineH;
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + window.H * 0.12f + slide), width,
            headerH + listH + bodyH + autoH + th.S(12) + footerH);
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18);
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(Icons.Sparkle, x, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Agents", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        if (_total.Length > 0)
        {
            float tw = dl.Measure(_total, px * 0.85f);
            dl.Text(_total, panel.Right - pad - tw, hb, px * 0.85f, th.Muted, v);
        }
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);

        var list = new RectF(panel.X, panel.Y + headerH + th.S(6), panel.W, listH);
        _list = list;
        _rowH = rowH;
        _answerHits.Clear();
        _automationHits.Clear();
        dl.PushClip(list);
        if (_rows.Count == 0)
        {
            const string msg = "No coding agents running";
            float mw = dl.Measure(msg, px);
            dl.Text(msg, list.X + (list.W - mw) / 2, Widgets.Baseline(dl, px, list.Y, rowH), px, th.Muted, v);
        }
        else
        {
            int first = Math.Clamp(Math.Min(_selected, _rows.Count - 1) - shown + 1, 0, Math.Max(0, _rows.Count - shown));
            float hy = list.Y + (_highlight.Value(now) - first) * rowH;
            var hl = new RectF(list.X + th.S(8), hy + th.S(2), list.W - th.S(16), rowH - th.S(4));
            if (_selected < _rows.Count) dl.RoundRect(hl, th.S(8), th.Accent, 0.14f * v);
            for (int i = first; i < Math.Min(_rows.Count, first + shown); i++)
                DrawRow(dl, th, i, new RectF(list.X, list.Y + (i - first) * rowH, list.W, rowH), pad, v, now);
        }
        dl.PopClip();
        if (selectedPrompt is not null) DrawPromptBody(dl, th, selectedPrompt, new RectF(panel.X + pad, list.Bottom + th.S(6), panel.W - 2 * pad, bodyH), bodyLineH, v);
        if (autoH > 0) DrawAutomations(dl, th, new RectF(panel.X + pad, list.Bottom + bodyH + th.S(6), panel.W - 2 * pad, autoH), autoLineH, v);

        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        float fb = Widgets.Baseline(dl, px * 0.82f, fy, footerH);
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, fb, v, th.S(18));
        hints.Add(AgentsOverlayKeys.Arrows, "navigate");
        hints.Add(AgentsOverlayKeys.Enter, EnterDoes);
        hints.Add(AgentsOverlayKeys.Esc, "close");
        if (selectedPrompt is null) return;
        hints.Add(AgentsOverlayKeys.Yes, "yes, once");
        hints.Add(AgentsOverlayKeys.No, "no");
    }

    /// <summary>Row <paramref name="i"/> in <paramref name="rect"/> (the list's width): the state dot, title, age and answers, then where and what.</summary>
    private void DrawRow(DrawList dl, Theme th, int i, RectF rect, float pad, float v, long now)
    {
        var row = _rows[i];
        float px = th.UiPx, top = rect.Y, rowH = rect.H;
        float l1 = MathF.Round(top + rowH * 0.40f), l2 = MathF.Round(top + rowH * 0.78f);
        float dx = rect.X + pad + th.S(6);
        AgentBadge.Dot(dl, th, row.State, new AgentBadge.DotSpot(dx, top + rowH * 0.32f, MathF.Round(th.S(9))), v, now);
        float tx = dx + th.S(18);
        float ageW = dl.Measure(row.Age, px * 0.85f);
        float right = rect.Right - pad;
        dl.Text(row.Age, right - ageW, l1, px * 0.85f, th.Muted, v);
        float titleEnd = right - ageW - th.S(16);
        if (row.Prompt is { } prompt)
        {
            var pillLine = new PillLine(top + rowH * 0.32f, l1, v);
            titleEnd = AnswerPill(dl, th, prompt.No, yes: false, i, titleEnd, in pillLine);
            titleEnd = AnswerPill(dl, th, prompt.Yes, yes: true, i, titleEnd, in pillLine);
        }
        string title = dl.Ellipsize(row.Title, px, titleEnd - tx);
        dl.Text(title, tx, l1, px, i == _selected ? th.PanelFg : Colors.Mix(th.PanelFg, th.Muted, 0.2f), v, FontStyle.Bold);
        float sx = dx + th.S(18);
        string where = dl.Ellipsize(row.Where, px * 0.85f, (right - sx) * 0.45f);
        sx += dl.Text(where, sx, l2, px * 0.85f, th.Muted, v);
        if (row.Detail.Length > 0)
        {
            sx += dl.Text("  ·  ", sx, l2, px * 0.85f, th.Muted, v * 0.6f);
            dl.Text(dl.Ellipsize(row.Detail, px * 0.85f, right - sx), sx, l2, px * 0.85f, Colors.Mix(th.PanelFg, th.Muted, 0.35f), v);
        }
    }

    private static int BodyRowsShown(AgentPrompt prompt) => Math.Min(prompt.Body.Length, MaxBodyRows);

    private static int BodyRowsWithMore(AgentPrompt prompt) => BodyRowsShown(prompt) + (prompt.Body.Length > MaxBodyRows ? 1 : 0);

    /// <summary>The answer pills' line in a row: centred on <see cref="CenterY"/>, text on <see cref="Baseline"/>, at <see cref="Alpha"/>.</summary>
    private readonly record struct PillLine(float CenterY, float Baseline, float Alpha);

    /// <summary>One answer (yes: "y", in green; no: "n", in red) as a small pill, right-aligned at <paramref name="right"/>; returns the x left of it.</summary>
    private float AnswerPill(DrawList dl, Theme th, AgentAnswer answer, bool yes, int row, float right, in PillLine line)
    {
        string key = yes ? "y" : "n";
        uint color = yes ? th.Success : th.Danger;
        float centerY = line.CenterY, baseline = line.Baseline, v = line.Alpha;
        float px = th.UiPx * 0.85f, h = MathF.Round(px * 1.5f);

        string text = $"{key}  {answer.Label}";
        float w = dl.Measure(text, px) + 2 * th.S(8);
        var r = new RectF(right - w, MathF.Round(centerY - h / 2), w, h);
        dl.RoundRect(r, h / 2, color, 0.18f * v);
        dl.Text(text, r.X + th.S(8), baseline, px, Colors.Mix(th.PanelFg, color, 0.45f), v, FontStyle.Bold);
        _answerHits.Add((r, row, answer));
        return r.X - th.S(6);
    }

    /// <summary>
    /// The Automations section: per automation its name and schedule with the next run on the right, then the last run
    /// and, when a slot passed without a run, "missed". A disabled one is dimmed.
    /// </summary>
    private void DrawAutomations(DrawList dl, Theme th, RectF area, float lineH, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        float headH = MathF.Round(px * 2.2f);
        dl.Rect(new RectF(area.X, area.Y + th.S(4), area.W, MathF.Max(1, th.S(1))), th.Border, v);
        dl.Text("Automations", area.X, Widgets.Baseline(dl, small, area.Y + th.S(4), headH), small, th.Muted, v, FontStyle.Bold);
        float y = area.Y + headH;
        for (int i = 0; i < _automations.Count; i++)
        {
            var line = _automations[i];
            var hit = new RectF(area.X - th.S(10), y, area.W + th.S(20), lineH);
            _automationHits.Add((hit, _rows.Count + i));
            if (_selected == _rows.Count + i) dl.RoundRect(hit with { Y = y + th.S(1) }, th.S(8), th.Accent, 0.14f * v);
            float l1 = MathF.Round(y + lineH * 0.42f), l2 = MathF.Round(y + lineH * 0.84f);
            float alpha = line.Enabled ? v : v * 0.55f;
            string next = AgentsOverlayKeys.Next(line);
            float nextW = dl.Measure(next, small);
            dl.Text(next, area.Right - nextW, l1, small, line.Running ? th.Accent : th.Muted, alpha);
            float x = area.X + dl.Text(line.Name, area.X, l1, px, th.PanelFg, alpha, FontStyle.Bold) + th.S(10);
            dl.Text(dl.Ellipsize(line.Schedule, small, area.Right - nextW - th.S(12) - x), x, l1, small, th.Muted, alpha);
            float mx = area.X;
            if (line.Missed.Length > 0) mx += dl.Text($"missed {line.Missed}  ·  ", mx, l2, small, th.Warning, alpha);
            dl.Text(dl.Ellipsize("last " + line.Last, small, area.Right - mx), mx, l2, small, Colors.Mix(th.PanelFg, th.Muted, 0.35f), alpha);
            y += lineH;
        }
    }

    /// <summary>What the selected row's prompt asks about, so an answer isn't given blind.</summary>
    private static void DrawPromptBody(DrawList dl, Theme th, AgentPrompt prompt, RectF area, float lineH, float v)
    {
        float px = th.UiPx * 0.85f;
        float y = area.Y;
        for (int i = 0; i < BodyRowsShown(prompt); i++, y += lineH)
            dl.Text(dl.Ellipsize(prompt.Body[i], px, area.W), area.X, Widgets.Baseline(dl, px, y, lineH), px, Colors.Mix(th.PanelFg, th.Muted, 0.2f), v);
        if (prompt.Body.Length > MaxBodyRows)
            dl.Text($"… {prompt.Body.Length - MaxBodyRows} more lines", area.X, Widgets.Baseline(dl, px, y, lineH), px, th.Muted, v);
    }

}

/// <summary>Key names of the footer hints, and texts others use too; outside the generic overlay so there is one instance of each.</summary>
internal static class AgentsOverlayKeys
{
    public static readonly string[] Arrows = ["↑", "↓"], Enter = ["↵"], Esc = ["esc"], Yes = ["y"], No = ["n"];

    /// <summary>When an automation runs next: "running now", "disabled", or "next" and the time.</summary>
    internal static string Next(AutomationLine line)
    {
        if (line.Running) return "running now";
        return line.Next == "disabled" ? "disabled" : "next " + line.Next;
    }
}
