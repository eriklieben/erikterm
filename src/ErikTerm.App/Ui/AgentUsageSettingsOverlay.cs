using ErikTerm.App.Agents;
using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>One profile in Agent Usage Settings: its id (null: the default one), where it lives, and what is set for it.</summary>
/// <param name="Name">The name set for it; "" keeps its folder's name.</param>
/// <param name="Color">The colour set for it (canonical); null: picked by erikterm.</param>
internal sealed record AgentProfileRow(string? Profile, string Where, string Name, string? Color);

/// <summary>
/// Agent Usage Settings (palette, <c>AgentUsageSettings</c>; <c>s</c> in Agent Usage): each Claude Code profile erikterm
/// has seen, with the name and colour Agent Usage shows it with. ↑/↓ (and Tab) move between the fields; on a name, typing
/// edits it and Backspace / Delete take letters away; on a colour, ←/→ (or Space, or a click) go through Auto and the
/// scheme's colours. Every change is saved at once (<see cref="Changed"/>). Esc or Enter closes it.
/// </summary>
internal sealed class AgentUsageSettingsOverlay
{
    /// <summary>The colours offered after Auto: the scheme's, by name, so they follow the theme.</summary>
    public static readonly string?[] ColorChoices =
        [null, .. TabColors.Offered, .. TabColors.Offered.Select(c => "bright-" + c)];

    private readonly List<AgentProfileRow> _rows = [];
    private List<string?> _order = [];
    private bool _open;
    private Tween _visible = new(0);
    private float _animMs = 160;
    private int _field; // row * 2 + 0 (name) or 1 (colour)
    private RectF _panel;
    private readonly List<(RectF Rect, int Field)> _hits = [];

    /// <summary>A profile's name or colour changed: save it (an error message back when that failed, else null).</summary>
    public Func<AgentProfileRow, string?>? Changed { get; set; }

    public bool IsOpen => _open;
    public bool IsAnimating(long now) => _visible.IsAnimating(now);
    public IReadOnlyList<AgentProfileRow> Rows => _rows;
    /// <summary>The selected field: twice the row, plus one on its colour.</summary>
    public int Field => _field;
    private string? _error;

    /// <summary>Opens with <paramref name="rows"/>, in the order Agent Usage colours them.</summary>
    public void Open(Theme th, List<AgentProfileRow> rows, long now)
    {
        _animMs = th.AnimationMs;
        _rows.Clear();
        _rows.AddRange(rows);
        _order = [.. rows.Select(r => r.Profile)];
        _field = 0;
        _error = null;
        _open = true;
        _visible.Set(1, now, _animMs);
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    /// <summary>A key; true when it was taken (all are, while open: it's modal).</summary>
    public bool Key(uint key, ushort mod, long now)
    {
        if (!_open) return false;
        int fields = _rows.Count * 2;
        bool shift = (mod & Sdl.KMOD_SHIFT) != 0, onName = _field % 2 == 0;
        switch (key)
        {
            case Sdl.K_ESCAPE or Sdl.K_RETURN or Sdl.K_KP_ENTER: Close(now); break;
            case Sdl.K_UP: Move(-1); break;
            case Sdl.K_DOWN: Move(1); break;
            case Sdl.K_TAB: Move(shift ? -1 : 1); break;
            case Sdl.K_LEFT when !onName: Cycle(-1); break;
            case Sdl.K_RIGHT or Sdl.K_SPACE when !onName: Cycle(1); break;
            case Sdl.K_BACKSPACE when onName && fields > 0:
                var r = _rows[_field / 2];
                if (r.Name.Length > 0) Apply(r with { Name = (mod & Sdl.KMOD_CTRL) != 0 ? "" : r.Name[..^1] });
                break;
            case Sdl.K_DELETE when fields > 0:
                var row = _rows[_field / 2];
                Apply(onName ? row with { Name = "" } : row with { Color = null }); // back to erikterm's own
                break;
        }
        return true;
    }

    /// <summary>Typed text: goes into the selected name. True when it was taken.</summary>
    public bool Text(string text)
    {
        if (!_open) return false;
        if (_rows.Count == 0 || _field % 2 != 0) return true;
        var r = _rows[_field / 2];
        string clean = new([.. text.Where(c => !char.IsControl(c))]);
        if (clean.Length == 0) return true;
        string name = (r.Name + clean).TrimStart();
        if (name.Length > AgentProfileSettings.MaxName) name = name[..AgentProfileSettings.MaxName];
        Apply(r with { Name = name });
        return true;
    }

    /// <summary>A click: false when outside the panel (that closes it); a name gets the focus, a colour moves on.</summary>
    public bool MouseDown(float x, float y)
    {
        if (!_panel.Contains(x, y)) return false;
        foreach (var (rect, field) in _hits)
        {
            if (!rect.Contains(x, y)) continue;
            bool again = field == _field;
            _field = field;
            if (field % 2 == 1 && again) Cycle(1);
            break;
        }
        return true;
    }

    private void Move(int step)
    {
        int n = _rows.Count * 2;
        if (n > 0) _field = (_field + step + n) % n;
    }

    private void Cycle(int step)
    {
        if (_rows.Count == 0) return;
        var r = _rows[_field / 2];
        int i = Math.Max(0, Array.IndexOf(ColorChoices, r.Color));
        Apply(r with { Color = ColorChoices[(i + step + ColorChoices.Length) % ColorChoices.Length] });
    }

    private void Apply(AgentProfileRow row)
    {
        _rows[_field / 2] = row;
        _error = Changed?.Invoke(row);
    }

    /// <summary>A profile's row: what is set for it, and where it lives ("~/.claude-work", "~/.claude (default)", "GitHub Copilot CLI").</summary>
    public static AgentProfileRow RowFor(AgentProfileSettings settings, string? profile, string? home) =>
        new(profile, Where(profile, home), settings.Name(profile) ?? "", settings.Color(profile));

    /// <summary>Where a profile lives, with the home folder as ~.</summary>
    public static string Where(string? profile, string? home)
    {
        if (profile is null) return "~/.claude (default)";
        if (profile == AgentProfile.Copilot) return "GitHub Copilot CLI";
        if (AgentProfile.IsCopilot(profile)) return "GitHub Copilot CLI, " + AgentProfile.Label(profile)["copilot · ".Length..];
        if (home is { Length: > 0 } && profile.StartsWith(home, StringComparison.Ordinal) && profile.Length > home.Length && profile[home.Length] is '/' or '\\')
            return "~" + profile[home.Length..];
        return profile;
    }

    /// <summary>"Green", "Bright Blue", or "Auto" for none.</summary>
    public static string ColorName(string? color) => color is null ? "Auto" : TabColors.DisplayName(color);

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f) return;
        dl.Rect(window, 0x000000, 0.28f * v);
        _hits.Clear();

        float px = th.UiPx, small = px * 0.85f;
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f), introH = MathF.Round(px * 2.6f);
        float titleH = MathF.Round(px * 2.2f), fieldH = MathF.Round(px * 2.1f), blockGap = MathF.Round(px * 0.8f);
        int n = Math.Max(1, _rows.Count);
        float blockH = titleH + 2 * fieldH + blockGap;
        float width = MathF.Round(Widgets.FitWidth(px * 40, th.S(380), window.W - th.S(48)));
        float height = headerH + introH + (_rows.Count == 0 ? fieldH * 2 : n * blockH) + footerH + th.S(6);
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + MathF.Max(th.S(12), window.H * 0.1f) + slide), width, height);
        _panel = panel;
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18), left = panel.X + pad, right = panel.Right - pad;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = left + dl.Glyph(Icons.Gear, left, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Agent Usage Settings", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);

        float y = panel.Y + headerH;
        string intro = _error is { } e ? "Couldn't save: " + e : "How Agent Usage names and colours each Claude Code profile it has seen.";
        dl.Text(dl.Ellipsize(intro, small, right - left), left, Widgets.Baseline(dl, small, y, introH), small, _error is null ? th.Muted : th.Danger, v);
        y += introH;

        dl.PushClip(panel);
        if (_rows.Count == 0)
        {
            const string none = "No profile has reported yet: start Claude Code with erikterm's status line.";
            dl.Text(dl.Ellipsize(none, small, right - left), left, Widgets.Baseline(dl, small, y, fieldH), small, th.Muted, v);
        }
        for (int i = 0; i < _rows.Count; i++) y = DrawRow(dl, th, i, new RectF(left, y, right - left, fieldH), titleH, v) + blockGap;
        dl.PopClip();

        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        var hints = new FooterHints(dl, th, left, fy + footerH / 2, Widgets.Baseline(dl, px * 0.82f, fy, footerH), v, th.S(18));
        hints.Add(AgentsOverlayKeys.Arrows, "move");
        hints.Add(ColorKeys, "colour");
        hints.Add(DeleteKey, "reset");
        hints.Add(AgentsOverlayKeys.Esc, "done");
    }

    /// <summary>A profile: its dot, name and folder in a title <paramref name="titleH"/> high, then its two fields, each as high as <paramref name="line"/>; returns the y under them.</summary>
    private float DrawRow(DrawList dl, Theme th, int index, RectF line, float titleH, float v)
    {
        var r = _rows[index];
        float px = th.UiPx, small = px * 0.85f, y = line.Y;
        uint color = RowColor(th, r);
        float tb = Widgets.Baseline(dl, px, y, titleH);
        float dot = MathF.Round(px * 0.55f);
        var m = dl.MetricsFor(px);
        dl.RoundRect(new RectF(line.X, MathF.Round(tb - m.Ascender / 2 - dot / 2 + th.S(1)), dot, dot), dot / 2, color, v);
        float lx = line.X + dot + th.S(10);
        float lw = dl.Text(Shown(r), lx, tb, px, Colors.Mix(th.PanelFg, color, 0.35f), v, FontStyle.Bold);
        dl.Text(dl.Ellipsize(r.Where, small, line.Right - lx - lw - th.S(12)), lx + lw + th.S(12), tb, small, th.Muted, v);
        y += titleH;
        y = FieldRow(dl, th, "Name", index * 2, line with { Y = y }, v, (rect, selected) => DrawNameField(dl, th, r, rect, selected, v));
        return FieldRow(dl, th, "Colour", index * 2 + 1, line with { Y = y }, v, (rect, selected) => DrawColorField(dl, th, r, rect, selected, v));
    }

    /// <summary>The name set for a profile, else its folder's or account's.</summary>
    private static string Shown(AgentProfileRow r) => r.Name.Length > 0 ? r.Name : AgentProfile.Label(r.Profile);

    private static void DrawNameField(DrawList dl, Theme th, AgentProfileRow r, RectF rect, bool selected, float v)
    {
        float px = th.UiPx, b = Widgets.Baseline(dl, px, rect.Y, rect.H);
        bool own = r.Name.Length > 0;
        float w = dl.Text(dl.Ellipsize(Shown(r), px, rect.W - th.S(20)), rect.X + th.S(10), b, px, own ? th.PanelFg : th.Muted, v);
        if (selected) dl.Rect(new RectF(rect.X + th.S(10) + (own ? w : 0) + th.S(1), MathF.Round(rect.Y + rect.H * 0.22f), MathF.Max(1, th.S(1.5f)), MathF.Round(rect.H * 0.56f)), th.Accent, v);
    }

    private void DrawColorField(DrawList dl, Theme th, AgentProfileRow r, RectF rect, bool selected, float v)
    {
        float px = th.UiPx, small = px * 0.85f, b = Widgets.Baseline(dl, px, rect.Y, rect.H);
        float sw = MathF.Round(px * 0.9f);
        dl.RoundRect(new RectF(rect.X + th.S(10), MathF.Round(rect.Y + (rect.H - sw) / 2), sw, sw), th.S(3), RowColor(th, r), v);
        string name = ColorName(r.Color) + (r.Color is null ? " (picked for you)" : "");
        dl.Text(name, rect.X + th.S(10) + sw + th.S(10), b, px, r.Color is null ? th.Muted : th.PanelFg, v);
        if (!selected) return;
        const string arrows = "◂ ▸";
        dl.Text(arrows, rect.Right - th.S(10) - dl.Measure(arrows, small), b, small, th.Muted, v);
    }

    private static readonly string[] ColorKeys = ["←", "→"], DeleteKey = ["del"];

    /// <summary>The colour a row is shown in: its own, else the one Agent Usage picks for its place.</summary>
    private uint RowColor(Theme th, AgentProfileRow r)
    {
        if (r.Color is { } c && TabColors.Resolve(c, th.Ansi, th.Brights) is { } rgb) return rgb;
        int i = _order.FindIndex(p => string.Equals(p, r.Profile, StringComparison.Ordinal));
        return AgentUsageOverlay.ProfileColor(th, Math.Max(0, i));
    }

    /// <summary>"Label  [ field ]": the field framed, accented when selected; returns the y under it.</summary>
    private float FieldRow(DrawList dl, Theme th, string label, int field, RectF r, float v, Action<RectF, bool> content)
    {
        float px = th.UiPx, lw = MathF.Round(px * 5.5f);
        bool selected = field == _field;
        dl.Text(label, r.X + th.S(18), Widgets.Baseline(dl, px, r.Y, r.H), px, Colors.Mix(th.PanelFg, th.Muted, 0.3f), v);
        var box = new RectF(r.X + lw, r.Y + th.S(3), r.W - lw, r.H - th.S(6));
        dl.Panel(box, th.S(6), Colors.Mix(th.PanelBg, th.PanelFg, selected ? 0.07f : 0.03f), v,
            selected ? th.Accent : Colors.Mix(th.PanelBg, th.PanelFg, 0.14f), v);
        _hits.Add((box, field));
        content(box, selected);
        return r.Bottom;
    }
}
