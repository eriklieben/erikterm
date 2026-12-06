using ErikTerm.App.Agents;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Agent Sessions (palette): past Claude Code and Copilot CLI sessions, newest first, in the style of the Agents overview.
/// A row shows the title and when, then the agent, the folder, the model and what erikterm recorded it spending; <c>d</c>
/// swaps the list for the selected session's details. The state is <see cref="AgentSessionBrowser"/>; the keys and the
/// resuming are <see cref="WindowAgentSessions"/>'s. While a scan runs, a ring spinner turns in the header (or, before
/// anything is known, in the list).
/// </summary>
internal sealed class AgentSessionsOverlay
{
    private bool _open;
    private Tween _visible = new(0), _highlight = new(0);
    private float _animMs = 160;
    private RectF _panel, _list;
    private float _rowH;
    private int _first;

    public AgentSessionBrowser Browser { get; } = new();

    /// <summary>A scan is running: the spinner turns.</summary>
    public bool Loading { get; set; }

    /// <summary>What erikterm recorded a session spending (the agent-usage ledger), or null.</summary>
    public Func<string, (double CostUsd, double PremiumRequests)?>? Recorded { get; set; }

    /// <summary>The user's home folder, written as ~.</summary>
    public string Home { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public bool IsOpen => _open;

    public bool IsAnimating(long now) => (_open && Loading) || _visible.IsAnimating(now) || _highlight.IsAnimating(now);

    public void Open(Theme th, long now)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _first = 0;
        _visible.Set(1, now, _animMs);
        _highlight.Snap(0);
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    /// <summary>The selection moved (a key or the mouse): the highlight follows.</summary>
    public void Moved(long now) => _highlight.Set(Browser.Selected, now, _animMs * 0.6f);

    /// <summary>The row under the pointer, or -1.</summary>
    public int RowAt(float x, float y)
    {
        if (!_list.Contains(x, y) || _rowH <= 0 || Browser.Details) return -1;
        int i = _first + (int)((y - _list.Y) / _rowH);
        return i < Browser.Shown.Count ? i : -1;
    }

    public bool InPanel(float x, float y) => _panel.Contains(x, y);

    private string CostText(PastSession s) => AgentSessionText.Cost(Recorded?.Invoke(s.Id)) ?? "";

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f) return;
        dl.Rect(window, 0x000000, 0.28f * v);
        var b = Browser;

        float px = th.UiPx;
        float rowH = MathF.Round(px * 3.3f);
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        float filterH = b.Filtering || b.Filter.Length > 0 ? MathF.Round(px * 2.2f) : 0;
        float width = MathF.Round(Widgets.FitWidth(px * 56, th.S(420), window.W - th.S(48)));
        int fit = Math.Max(3, (int)((window.H * 0.7f - headerH - footerH - filterH) / rowH));
        int shown = Math.Clamp(b.Shown.Count, 1, fit);
        var details = b.Details && b.Current is { } selected ? DetailLines(selected) : null;
        float detailLineH = MathF.Round(px * 0.9f * 1.6f);
        float listH = details is null ? shown * rowH : details.Count * detailLineH + th.S(8);
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + window.H * 0.12f + slide), width,
            headerH + filterH + listH + th.S(12) + footerH);
        _panel = panel;
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18);
        DrawHeader(dl, th, panel, headerH, pad, v, now);
        if (filterH > 0) DrawFilter(dl, th, new RectF(panel.X, panel.Y + headerH, panel.W, filterH), pad, v, now);

        var list = new RectF(panel.X, panel.Y + headerH + filterH + th.S(6), panel.W, listH);
        _list = list;
        _rowH = rowH;
        dl.PushClip(list);
        if (details is not null) DrawDetails(dl, th, details, list, detailLineH, pad, v);
        else if (b.Shown.Count == 0) DrawEmpty(dl, th, list, rowH, v, now);
        else DrawRows(dl, th, list, shown, pad, v, now);
        dl.PopClip();

        DrawFooter(dl, th, panel, footerH, pad, v);
    }

    private void DrawFooter(DrawList dl, Theme th, RectF panel, float footerH, float pad, float v)
    {
        var b = Browser;
        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        float fb = Widgets.Baseline(dl, th.UiPx * 0.82f, fy, footerH);
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, fb, v, th.S(16));
        hints.Add(AgentSessionsKeys.Enter, "resume");
        hints.Add(AgentSessionsKeys.ShiftEnter, "in a new tab");
        if (!b.Filtering) hints.Add(AgentSessionsKeys.Details, b.Details ? "list" : "details");
        if (b.HasScope) hints.Add(AgentSessionsKeys.Tab, b.ShowAll ? b.ScopeName : "all");
        hints.Add(AgentSessionsKeys.Esc, "close");
    }

    private void DrawHeader(DrawList dl, Theme th, RectF panel, float headerH, float pad, float v, long now)
    {
        var b = Browser;
        float px = th.UiPx;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(Icons.History, x, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Agent Sessions", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        string scope = b.ShowAll ? "All folders" : b.ScopeName;
        string count = b.Loaded ? $"{b.Shown.Count}  ·  {scope}" : scope;
        float cw = dl.Measure(count, px * 0.85f);
        float right = panel.Right - pad;
        dl.Text(count, right - cw, hb, px * 0.85f, th.Muted, v);
        if (Loading && b.Loaded) Spinner.DrawEm(dl, th, right - cw - th.S(14), panel.Y + headerH / 2, px, new SpinnerInk(th.Muted, v, now));
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
    }

    private void DrawFilter(DrawList dl, Theme th, RectF area, float pad, float v, long now)
    {
        float px = th.UiPx * 0.92f;
        float fb = Widgets.Baseline(dl, px, area.Y, area.H);
        float x = area.X + pad;
        x += dl.Glyph(Icons.Search, x, fb, px, th.Muted, v) + th.S(10);
        if (Browser.Filter.Length == 0) dl.Text("Filter by title or folder", x, fb, px, th.Muted, 0.7f * v);
        else x += dl.Text(dl.Ellipsize(Browser.Filter, px, area.Right - pad - x), x, fb, px, th.PanelFg, v);
        if (Browser.Filtering && (now / 530) % 2 == 0) dl.Rect(new RectF(x + th.S(1), area.Y + area.H * 0.25f, MathF.Max(1, th.S(1.5f)), area.H * 0.5f), th.Accent, v);
        dl.Rect(new RectF(area.X + th.S(1), area.Bottom - 1, area.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, 0.6f * v);
    }

    private void DrawEmpty(DrawList dl, Theme th, RectF list, float rowH, float v, long now)
    {
        float px = th.UiPx;
        var b = Browser;
        string msg;
        if (!b.Loaded) msg = "Reading sessions…";
        else if (b.Filter.Length > 0) msg = "Nothing matches";
        else if (!b.ShowAll) msg = $"No sessions in {b.ScopeName}: tab shows all";
        else msg = "No Claude Code or Copilot CLI sessions found";
        float mw = dl.Measure(msg, px);
        float mx = list.X + (list.W - mw) / 2;
        float baseline = Widgets.Baseline(dl, px, list.Y, rowH);
        if (!b.Loaded) Spinner.DrawEm(dl, th, mx - th.S(14), list.Y + rowH / 2, px, new SpinnerInk(th.Accent, v, now));
        dl.Text(msg, mx, baseline, px, th.Muted, v);
    }

    private void DrawRows(DrawList dl, Theme th, RectF list, int shown, float pad, float v, long now)
    {
        var b = Browser;
        _first = Math.Clamp(_first, Math.Max(0, b.Selected - shown + 1), Math.Min(b.Selected, Math.Max(0, b.Shown.Count - shown)));
        float hy = list.Y + (_highlight.Value(now) - _first) * _rowH;
        dl.RoundRect(new RectF(list.X + th.S(8), hy + th.S(2), list.W - th.S(16), _rowH - th.S(4)), th.S(8), th.Accent, 0.14f * v);
        for (int i = _first; i < Math.Min(b.Shown.Count, _first + shown); i++)
            DrawRow(dl, th, i, new RectF(list.X, list.Y + (i - _first) * _rowH, list.W, _rowH), pad, v);
    }

    /// <summary>Title and when; then agent · folder · model, and the recorded cost on the right.</summary>
    private void DrawRow(DrawList dl, Theme th, int i, RectF rect, float pad, float v)
    {
        var s = Browser.Shown[i];
        float px = th.UiPx, small = px * 0.85f;
        float l1 = MathF.Round(rect.Y + rect.H * 0.40f), l2 = MathF.Round(rect.Y + rect.H * 0.78f);
        float left = rect.X + pad + th.S(6), right = rect.Right - pad;
        float alpha = s.DirectoryGone ? 0.55f * v : v;

        string when = AgentSessionText.When(s.UpdatedUtc, DateTime.Now);
        float whenW = dl.Measure(when, small);
        dl.Text(when, right - whenW, l1, small, th.Muted, alpha);
        float titleEnd = right - whenW - th.S(14);
        if (Browser.IsOpen(s))
        {
            const string open = "open";
            float ow = dl.Measure(open, small, FontStyle.Bold);
            dl.Text(open, titleEnd - ow, l1, small, th.Success, alpha, FontStyle.Bold);
            titleEnd -= ow + th.S(10);
        }
        uint titleColor = i == Browser.Selected ? th.PanelFg : Colors.Mix(th.PanelFg, th.Muted, 0.2f);
        dl.Text(dl.Ellipsize(AgentSessionText.Title(s), px, titleEnd - left), left, l1, px, titleColor, alpha, FontStyle.Bold);

        string cost = CostText(s);
        float costW = cost.Length > 0 ? dl.Measure(cost, small) : 0;
        if (cost.Length > 0) dl.Text(cost, right - costW, l2, small, Colors.Mix(th.PanelFg, th.Muted, 0.35f), alpha);
        string detail = $"{AgentSessionText.Agent(s.Agent)}  ·  {AgentSessionText.Folder(s.Directory, Home)}{(s.DirectoryGone ? " (gone)" : "")}";
        if (s.Model is { } model) detail += "  ·  " + model;
        dl.Text(dl.Ellipsize(detail, small, right - costW - th.S(14) - left), left, l2, small, th.Muted, alpha);
    }

    /// <summary>The selected session's id, folder, times, model and cost, one per line.</summary>
    private List<(string Label, string Value)> DetailLines(PastSession s)
    {
        var lines = new List<(string Label, string Value)>
        {
            ("Title", s.Title ?? "(none stored)"),
            ("Agent", AgentSessionText.Agent(s.Agent)),
            ("Session", s.Id),
            ("Folder", s.Directory + (s.DirectoryGone ? " (gone)" : "")),
            ("Started", AgentSessionText.Stamp(s.StartedUtc)),
            ("Last active", AgentSessionText.Stamp(s.UpdatedUtc)),
        };
        if (s.Model is { } model) lines.Add(("Model", model));
        if (CostText(s) is { Length: > 0 } cost) lines.Add(("Cost", cost + " (recorded by erikterm)"));
        lines.Add(("File", s.File));
        return lines;
    }

    private static void DrawDetails(DrawList dl, Theme th, List<(string Label, string Value)> lines, RectF list, float lineH, float pad, float v)
    {
        float px = th.UiPx * 0.9f;
        float labelW = th.S(96), x = list.X + pad, y = list.Y + th.S(4);
        foreach (var (label, value) in lines)
        {
            float baseline = Widgets.Baseline(dl, px, y, lineH);
            dl.Text(label, x, baseline, px, th.Muted, v);
            dl.Text(dl.Ellipsize(value, px, list.Right - pad - x - labelW), x + labelW, baseline, px, th.PanelFg, v);
            y += lineH;
        }
    }
}

/// <summary>Key names of the footer hints.</summary>
internal static class AgentSessionsKeys
{
    public static readonly string[] Enter = ["↵"], ShiftEnter = ["⇧", "↵"], Details = ["d"], Tab = ["tab"], Esc = ["esc"];
}
