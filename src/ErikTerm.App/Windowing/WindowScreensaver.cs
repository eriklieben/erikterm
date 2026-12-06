using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.Windowing;

/// <summary>What the screensaver needs from its window.</summary>
internal interface IScreensaverWindow : IWindowChrome
{
    Settings Settings { get; }
    ColorScheme Scheme { get; }
    /// <summary>An agent waits for the user, or a question bar or a notification that needs the user is showing: no screensaver over that.</summary>
    bool NeedsAttention(long now);
    /// <summary>Minimized, hidden or covered: the rain stands still.</summary>
    bool IsHidden { get; }
    /// <summary>The window has the keyboard focus (screensaver_unfocused_only).</summary>
    bool IsFocused { get; }
    /// <summary>The computer runs on its battery: the rain moves at <see cref="DigitalRain.BatteryFrameMs"/>.</summary>
    bool OnBattery { get; }
    /// <summary>The character shown at window point (x, y), or 0 (screensaver_glyphs = "screen").</summary>
    int ScreenGlyphAt(float x, float y);
    /// <summary>The window's agents by state, for the line at the bottom of the rain.</summary>
    (int Working, int Done, int Idle) AgentCounts();
    /// <summary>
    /// Writes these top-level settings (TOML literals) into the user's config file, which then reloads; an error
    /// message, or null when it worked.
    /// </summary>
    string? SaveSettings(IReadOnlyList<(string Key, string Literal)> values);
    /// <summary>The shown panes whose agent finished a turn you haven't seen (window pixels): the rain over them turns the "done" color.</summary>
    void DonePanes(List<(RectF Rect, string Who)> into);
}

/// <summary>
/// The user's last input in any window: all windows share one idle time, so the rain starts in all of them together
/// and input in one ends it everywhere.
/// </summary>
internal sealed class ScreensaverClock
{
    public long LastInputAt = Environment.TickCount64;
}

/// <summary>The user input the screensaver watches (TermWindow translates SDL's events).</summary>
internal enum ScreensaverInput { KeyDown, KeyUp, Text, ButtonDown, ButtonUp, Motion, Wheel }

/// <summary>
/// screensaver_after: after that many minutes without a key, click, wheel or mouse move in the window, digital rain
/// (<see cref="DigitalRain"/>) covers it, at <see cref="DigitalRain.FrameMs"/> on a timer, so an idle window stays
/// cheap. Output from programs doesn't count as activity. Any key, click, wheel or mouse move ends it, and that input
/// is swallowed (with the key's text and release, or the button's release), so it doesn't reach the program. It
/// doesn't start, and stops, while something needs the user (<see cref="IScreensaverWindow.NeedsAttention"/>).
/// Reduce motion sets screensaver_after to 0 (Config/Accessibility.cs). Over the rain: a line with the window's agents
/// (<see cref="StatusText"/>), and with screensaver_clock the time; the rain over a pane whose agent finished turns the
/// "done" color. screensaver_glyphs picks what the rain is made of; screensaver_style = "dim" has no rain at all: a
/// black, opaque screen with nothing in a fixed place, only the captions, which move a little every minute (<see cref="Drift"/>).
/// </summary>
internal sealed class WindowScreensaver(IScreensaverWindow window, ScreensaverClock? sharedClock = null)
{
    /// <summary>A mouse move must go this far (pixels) to end it: a bumped desk shouldn't.</summary>
    public const float MoveSlop = 12;
    /// <summary>Mouse moves right after starting (from the palette) don't end it.</summary>
    public const int MoveGraceMs = 600;
    public const int FadeInMs = 800;

    /// <summary>How often the screen's characters are read again (screensaver_glyphs = "screen"): output goes on under the rain.</summary>
    public const int PinEveryMs = 1000;

    private DigitalRain _rain = new(Environment.TickCount);
    private readonly ScreensaverClock _clock = sharedClock ?? new ScreensaverClock();
    private long _startedAt, _frameAt, _steppedAt, _pinnedAt = long.MinValue;
    private bool _active;
    private int? _swallowScancode;
    private int _swallowButtons;
    private float _anchorX = float.NaN, _anchorY;

    public bool Active => _active;

    private bool UnfocusedOnlyAndFocused => window.Settings.ScreensaverUnfocusedOnly && window.IsFocused;

    private long IdleMs => window.Settings.ScreensaverAfterMinutes * 60_000L;

    /// <summary>Between rain frames: slower on battery.</summary>
    public int FrameMs => Style switch
    {
        "dim" => DimFrameMs,
        StarfieldStyle => window.OnBattery ? 100 : StarFrameMs,
        AquariumStyle => window.OnBattery ? 200 : FishFrameMs,
        _ => window.OnBattery ? DigitalRain.BatteryFrameMs : DigitalRain.FrameMs,
    };

    private string Style => window.Settings.ScreensaverStyle;

    private const string StyleKey = "screensaver_style", StarfieldStyle = "starfield", AquariumStyle = "aquarium";

    /// <summary>Starfield's and the aquarium's frames: the stars need it smooth, the fish move a cell at a time.</summary>
    public const int StarFrameMs = 33, FishFrameMs = 100;

    private readonly Starfield _stars = new(Environment.TickCount);
    private readonly Aquarium _tank = new(Environment.TickCount);

    /// <summary>screensaver_style = "dim": no rain, a slow fade to black with only the clock and the agents' line.</summary>
    public bool IsDim => window.Settings.ScreensaverStyle == "dim";

    /// <summary>Dim redraws once a second (the clock, the agents' line); it fades in over <see cref="DimFadeMs"/>.</summary>
    public const int DimFrameMs = 1000, DimFadeMs = 3000;

    /// <summary>
    /// Where the captions sit this minute, as an offset from the middle in points: a small step every minute, so nothing
    /// stays on the same pixels for hours (OLED screens). Within ±<paramref name="range"/> on each axis.
    /// </summary>
    public static (float X, float Y) Drift(long minute, float range = 24)
    {
        // Two coprime walks over 9 and 7 positions: the pair repeats only every 63 minutes.
        float x = (minute * 4 % 9 - 4) / 4f, y = (minute * 3 % 7 - 3) / 3f;
        return (x * range, y * range);
    }

    private readonly List<(RectF Rect, string Who)> _done = [];

    // ---- Picking one from the palette ----------------------------------------------------------

    /// <summary>A kind of screensaver the palette offers: what it sets, and whether the settings are it now.</summary>
    public sealed record Kind(string Title, string Detail, (string Key, string Literal)[] Values, Func<Settings, bool> IsCurrent);

    public static readonly Kind[] Kinds =
    [
        new("Digital Rain", "katakana falling down the window", [(StyleKey, "\"rain\""), ("screensaver_glyphs", "\"katakana\"")],
            s => s.ScreensaverStyle == "rain" && GlyphStyle(s.ScreensaverGlyphs) == RainGlyphs.Katakana),
        new("Binary Rain", "zeros and ones", [(StyleKey, "\"rain\""), ("screensaver_glyphs", "\"binary\"")],
            s => s.ScreensaverStyle == "rain" && GlyphStyle(s.ScreensaverGlyphs) == RainGlyphs.Binary),
        new("Rain of Your Own Text", "the drops reveal what the window shows", [(StyleKey, "\"rain\""), ("screensaver_glyphs", "\"screen\"")],
            s => s.ScreensaverStyle == "rain" && GlyphStyle(s.ScreensaverGlyphs) == RainGlyphs.Screen),
        new("Dim", "no motion: black, only the clock and the agents' line", [(StyleKey, "\"dim\"")],
            s => s.ScreensaverStyle == "dim"),
        new("Starfield", "stars flying toward you; your agents' ones in their colors", [(StyleKey, "\"starfield\"")],
            s => s.ScreensaverStyle == StarfieldStyle),
        new("Aquarium", "a fish for each agent: working ones dart, finished ones float up", [(StyleKey, "\"aquarium\"")],
            s => s.ScreensaverStyle == AquariumStyle),
    ];

    private Func<Settings, bool>? _previewWhen;
    private long _previewBy;

    /// <summary>
    /// The palette's "Screensaver: …" entries: pick a kind (saved in the config file, then shown right away as a
    /// preview), turn the clock on or off, and start it.
    /// </summary>
    public void AddCommands(List<Command> list)
    {
        var s = window.Settings;
        foreach (var kind in Kinds)
        {
            bool current = kind.IsCurrent(s);
            list.Add(new Command
            {
                Id = "screensaver:" + kind.Title, Category = "Window", Icon = Icons.Eye,
                Title = "Screensaver: " + kind.Title + (current ? "  (current)" : ""),
                Detail = kind.Detail + (current ? "" : " · saved in the config, then a preview"),
                Run = () => Pick(kind.Values, kind.IsCurrent, $"Screensaver: {kind.Title}"),
            });
        }
        bool clock = s.ScreensaverShowsClock;
        list.Add(new Command
        {
            Id = "screensaver:clock", Category = "Window", Icon = Icons.History,
            Title = clock ? "Screensaver Clock: Off  (now on)" : "Screensaver Clock: On  (now off)",
            Detail = "the time in the middle of the screensaver · saved in the config",
            Run = () => Pick([("screensaver_clock", clock ? "false" : "true")], x => x.ScreensaverShowsClock != clock,
                clock ? "Screensaver clock off" : "Screensaver clock on"),
        });
    }

    private void Pick((string Key, string Literal)[] values, Func<Settings, bool> applied, string title)
    {
        if (window.SaveSettings(values) is { } error)
        {
            window.Toast(ToastKind.Error, "Couldn't save the screensaver setting", error);
            return;
        }
        string saved = string.Join(", ", values.Select(v => $"{v.Key} = {v.Literal}"));
        window.Toast(ToastKind.Success, title, $"Saved {saved}" + (window.Settings.ScreensaverAfterMinutes == 0 ? " · screensaver_after is 0: it only starts from the palette" : ""));
        PreviewWhen(applied, Environment.TickCount64);
    }

    /// <summary>Starts the screensaver once the settings say <paramref name="ready"/> (the config reloads a moment after it's written), at most 3 s on.</summary>
    public void PreviewWhen(Func<Settings, bool> ready, long now)
    {
        if (ready(window.Settings)) { Start(now); return; }
        (_previewWhen, _previewBy) = (ready, now + 3000);
    }

    /// <summary>screensaver_glyphs as the rain's style; anything unknown is katakana.</summary>
    public static RainGlyphs GlyphStyle(string? setting) => setting switch
    {
        "binary" => RainGlyphs.Binary,
        "screen" => RainGlyphs.Screen,
        _ => RainGlyphs.Katakana,
    };

    /// <summary>"3 agents · 2 working · 1 done" for the line under the rain; null without agents.</summary>
    public static string? StatusText(int working, int done, int idle)
    {
        int total = working + done + idle;
        if (total == 0) return null;
        var parts = new List<string>(4) { total == 1 ? "1 agent" : $"{total} agents" };
        if (working > 0) parts.Add($"{working} working");
        if (done > 0) parts.Add($"{done} done");
        if (idle > 0) parts.Add($"{idle} idle");
        return string.Join(" · ", parts);
    }

    /// <summary>Starts it now (the palette, or the idle timer).</summary>
    public void Start(long now)
    {
        if (_active) return;
        _active = true;
        _startedAt = _steppedAt = now;
        _stars.Reset();
        _frameAt = now + FrameMs; // this redraw is the first frame
        _anchorX = float.NaN;
        window.Redraw();
    }

    public void Stop(long now)
    {
        if (!_active) return;
        _active = false;
        _clock.LastInputAt = now;
        window.Redraw();
    }

    /// <summary>Hook from Tick: starts it after the idle time; while it runs, a frame every <see cref="FrameMs"/>.</summary>
    public void Tick(long now)
    {
        if (_previewWhen is { } ready && (ready(window.Settings) || now >= _previewBy))
        {
            _previewWhen = null;
            Start(now);
        }
        if (_active)
        {
            // Input in any window ends it in all of them; so does focusing a window that only rains unfocused.
            if (_clock.LastInputAt > _startedAt || window.NeedsAttention(now) || UnfocusedOnlyAndFocused) { Stop(now); return; }
            if (window.IsHidden || now < _frameAt) return;
            var (working, done, idle) = window.AgentCounts();
            switch (Style)
            {
                case StarfieldStyle: _stars.Agents(working, done, idle); _stars.Step(now - _steppedAt, _aspect); break;
                case AquariumStyle: _tank.Agents(working, done, idle); _tank.Step(now - _steppedAt); break;
                case "dim": break;
                default: _rain.Step(now - _steppedAt); break;
            }
            _steppedAt = now;
            _frameAt = now + FrameMs;
            window.Redraw();
            return;
        }
        if (IdleMs > 0 && now - _clock.LastInputAt >= IdleMs && !window.IsHidden && !UnfocusedOnlyAndFocused && !window.NeedsAttention(now)) Start(now);
    }

    /// <summary>Hook from the loop's wake-up: the next rain frame, else when the idle time is up.</summary>
    public int WakeMs(long now)
    {
        if (_previewWhen is not null) return 50; // the reload that brings the picked kind
        if (_active) return window.IsHidden ? 1000 : (int)Math.Clamp(_frameAt - now, 1, FrameMs);
        if (IdleMs <= 0) return int.MaxValue;
        long left = _clock.LastInputAt + IdleMs - now;
        // Idle time up but held back (an agent waits): look again now and then, not on every pass.
        return left > 0 ? (int)Math.Min(left, int.MaxValue) : 1000;
    }

    /// <summary>
    /// Hook from Handle, before anything else: notes the user's activity and ends the screensaver. True: the event is
    /// the one that ended it (or the text, release or repeat that belongs to it) and goes no further.
    /// </summary>
    public bool Input(ScreensaverInput kind, long now, int scancode = 0, float x = 0, float y = 0)
    {
        switch (kind)
        {
            case ScreensaverInput.KeyDown:
                return KeyDown(now, scancode);

            case ScreensaverInput.KeyUp:
                if (_swallowScancode != scancode) return false;
                _swallowScancode = null;
                return true;

            case ScreensaverInput.Text:
                return _swallowScancode is not null;

            case ScreensaverInput.ButtonDown:
                _clock.LastInputAt = now;
                if (!_active) return false;
                Stop(now);
                _swallowButtons++;
                return true;

            case ScreensaverInput.ButtonUp:
                if (_swallowButtons == 0) return false;
                _swallowButtons--;
                return true;

            case ScreensaverInput.Wheel:
                _clock.LastInputAt = now;
                if (!_active) return false;
                Stop(now);
                return true;

            case ScreensaverInput.Motion:
                return Motion(now, x, y);
        }
        return false;
    }

    private bool KeyDown(long now, int scancode)
    {
        _clock.LastInputAt = now;
        if (_active)
        {
            Stop(now);
            _swallowScancode = scancode;
            return true;
        }
        if (_swallowScancode == scancode) return true; // the key that ended it, repeating while held
        _swallowScancode = null; // its release never came (focus moved): this is a new key
        return false;
    }

    private bool Motion(long now, float x, float y)
    {
        if (!_active)
        {
            _clock.LastInputAt = now;
            return false;
        }
        if (now - _startedAt < MoveGraceMs) return true;
        if (float.IsNaN(_anchorX)) (_anchorX, _anchorY) = (x, y);
        else if (MathF.Abs(x - _anchorX) + MathF.Abs(y - _anchorY) > MoveSlop * window.Theme.Scale) Stop(now);
        return true;
    }

    /// <summary>Hook from DrawOverlays, above everything: the rain over the whole window.</summary>
    public void Draw(DrawList dl, RectF area, long now)
    {
        if (!_active || area.W <= 0 || area.H <= 0) return;
        var th = window.Theme;
        var scheme = window.Scheme;
        var (bg, rainColor, head) = Palette(scheme, window.Settings.ScreensaverColor);
        _done.Clear();
        window.DonePanes(_done);
        uint doneColor = AgentBadge.Color(th, ErikTerm.Ui.AgentStatus.AgentState.Done), doneHead = Colors.Mix(doneColor, scheme.Foreground, 0.75f);
        if (IsDim)
        {
            DrawDim(dl, area, doneColor, now);
            return;
        }
        float fade = Math.Clamp((now - _startedAt) / (float)FadeInMs, 0, 1);
        if (Style == StarfieldStyle) { DrawStars(dl, area, fade); return; }
        if (Style == AquariumStyle) { DrawTank(dl, area, rainColor, fade, now); return; }
        dl.Rect(area, bg, 0.97f * fade);
        DrawRain(dl, area, new RainInk(rainColor, head, doneColor, doneHead), fade, now);
        DrawCaptions(dl, area, bg, rainColor, fade);
    }

    /// <summary>screensaver_style = "dim": the window all but black, with only the captions on it.</summary>
    private void DrawDim(DrawList dl, RectF area, uint doneColor, long now)
    {
        float dimFade = Math.Clamp((now - _startedAt) / (float)DimFadeMs, 0, 1);
        // Opaque and nearly black (the theme's background darkened): nothing of the window (borders, tab bar, text)
        // stays lit underneath, and on an OLED screen the pixels are all but off. Nothing is drawn in a fixed place either: which agent finished is said in the
        // agents' line, which moves with the clock (Drift).
        uint night = Colors.Mix(window.Scheme.Background, 0x000000, 0.75f); // the theme's background, most of the way to black
        dl.Rect(area, night, dimFade);
        DrawCaptions(dl, area, night, doneColor, dimFade * DimTextAlpha, DoneNames(_done));
    }

    /// <summary>The rain's colors: its drops and their heads, and both over a pane whose agent is done.</summary>
    private readonly record struct RainInk(uint Rain, uint Head, uint Done, uint DoneHead);

    /// <summary>The digital rain itself, over the background <see cref="Draw"/> laid down.</summary>
    private void DrawRain(DrawList dl, RectF area, RainInk ink, float fade, long now)
    {
        var th = window.Theme;
        float px = MathF.Round(th.UiPx * 1.15f);
        var m = dl.MetricsFor(px);
        float cellW = MathF.Ceiling(MathF.Max(1, m.Advance) * 1.25f), cellH = MathF.Ceiling(MathF.Max(1, m.Height) * 1.05f);
        var style = GlyphStyle(window.Settings.ScreensaverGlyphs);
        if (_rain.Style != style) _rain = new DigitalRain(Environment.TickCount, style);
        int cols = _rain.Columns, rows = _rain.Rows;
        _rain.Resize((int)(area.W / cellW), (int)(area.H / cellH) + 1);

        float left = area.X + (area.W - _rain.Columns * cellW) / 2;
        // The screen's text under each cell's middle: read at the start, after a resize and every PinEveryMs.
        if (PinDue(style, cols, rows, now))
        {
            _pinnedAt = now;
            _rain.Pin((c, r) => window.ScreenGlyphAt(left + (c + 0.5f) * cellW, area.Y + (r + 0.5f) * cellH));
        }
        for (int c = 0; c < _rain.Columns; c++)
        {
            var (first, last) = _rain.LitRows(c);
            float x = left + c * cellW;
            for (int r = first; r <= last; r++)
            {
                float b = _rain.Brightness(c, r);
                if (b <= 0) continue;
                float baseline = area.Y + r * cellH + m.Ascender;
                bool overDone = _done.Count > 0 && InAny(_done, x + cellW / 2, area.Y + (r + 0.5f) * cellH);
                uint color = RainCellColor(_rain.IsHead(c, r), overDone, in ink);
                if (_rain.Glyph(c, r) is var glyph and not 0) dl.Glyph(glyph, x, baseline, px, color, b * fade);
            }
        }
    }

    /// <summary>Whether the rain of the screen's own text should read it again: at the start, after a resize and every PinEveryMs.</summary>
    private bool PinDue(RainGlyphs style, int cols, int rows, long now) =>
        style == RainGlyphs.Screen && (cols != _rain.Columns || rows != _rain.Rows || _pinnedAt < _startedAt || now - _pinnedAt >= PinEveryMs);

    private static uint RainCellColor(bool isHead, bool overDone, in RainInk ink)
    {
        if (isHead) return overDone ? ink.DoneHead : ink.Head;
        return overDone ? ink.Done : ink.Rain;
    }

    private float _aspect = 1;

    /// <summary>The state colors a star or fish takes; plain ones get <paramref name="plain"/>.</summary>
    private uint TintColor(int tint, uint plain)
    {
        var th = window.Theme;
        return tint switch
        {
            1 => AgentBadge.Color(th, ErikTerm.Ui.AgentStatus.AgentState.Working),
            2 => AgentBadge.Color(th, ErikTerm.Ui.AgentStatus.AgentState.Done),
            3 => AgentBadge.Color(th, ErikTerm.Ui.AgentStatus.AgentState.Idle),
            _ => plain,
        };
    }

    /// <summary>screensaver_style = "starfield": the theme's background, stars in its foreground streaking out of the middle; the agents' ones in their colors.</summary>
    private void DrawStars(DrawList dl, RectF area, float fade)
    {
        var th = window.Theme;
        _aspect = area.W / MathF.Max(1, area.H);
        uint sky = window.Scheme.Background;
        dl.Rect(area, sky, fade);
        float cx = area.X + area.W / 2, cy = area.Y + area.H / 2, hw = area.W / 2, hh = area.H / 2;
        uint white = window.Scheme.Foreground;
        foreach (ref readonly var s in _stars.Stars)
        {
            var (x0, y0) = Starfield.Project(new Starfield.Star { X = s.X, Y = s.Y, Z = s.PrevZ }, _aspect);
            var (x1, y1) = Starfield.Project(s, _aspect);
            float b = Starfield.Brightness(s);
            float width = MathF.Max(1, th.S(0.6f + 2.4f * b));
            uint color = TintColor((int)s.Tint, white);
            if (s.Tint != Starfield.Tint.Plain) width *= 1.6f;
            dl.Capsule(cx + x0 * hw, cy + y0 * hh, cx + x1 * hw, cy + y1 * hh, width, color, b * fade);
        }
        DrawCaptions(dl, area, sky, white, fade);
    }

    /// <summary>
    /// screensaver_style = "aquarium": an opaque tank (deep water darkening downward, faint light from the surface, sand
    /// and swaying weed) with fish in it, one per agent in its state's color plus a few plain ones in the scheme's.
    /// </summary>
    private void DrawTank(DrawList dl, RectF area, uint accent, float fade, long now)
    {
        var th = window.Theme;
        var scheme = window.Scheme;
        float t = (now - _startedAt) / 1000f;
        // Everything from the theme: the water is its background tinted with its blue, the sand its yellow, the weed its
        // green, the light and the bubbles its foreground.
        uint deep = Colors.Mix(scheme.Background, scheme.Ansi[4], 0.08f), shallow = Colors.Mix(scheme.Background, scheme.Ansi[4], 0.35f);

        // Water: top to bottom in bands, so it darkens with depth.
        const int Bands = 32;
        float bandH = area.H / Bands;
        for (int i = 0; i < Bands; i++)
            dl.Rect(area.X, area.Y + i * bandH, area.X + area.W, area.Y + (i + 1) * bandH + 1, Colors.Mix(shallow, deep, i / (float)(Bands - 1)), fade);

        // Light from the surface: a few wide, faint slanted beams that drift slowly.
        for (int i = 0; i < 4; i++)
        {
            float x = area.X + area.W * (0.15f + 0.24f * i) + MathF.Sin(t * 0.15f + i * 1.7f) * area.W * 0.04f;
            // From above the window to below it, so the beams' rounded ends never show.
            float w = area.W * 0.05f;
            dl.Capsule(x + w, area.Y - w, x - area.H * 0.45f, area.Y + area.H + w, w, scheme.Foreground, 0.03f * fade);
        }

        float px = MathF.Round(th.UiPx * 1.6f);
        var m = dl.MetricsFor(px);
        float cellW = MathF.Max(1, m.Advance), cellH = MathF.Ceiling(MathF.Max(1, m.Height) * 1.1f);
        _tank.Resize((int)(area.W / cellW), (int)(area.H / cellH));
        float sandTop = area.Y + area.H - cellH * 1.2f;
        var g = new TankGrid(area, cellW, cellH, sandTop, m.Ascender, deep, t, fade);
        DrawSand(dl, g);
        DrawWeed(dl, g);
        DrawBubbles(dl, g);
        DrawFish(dl, g, px);
        DrawCaptions(dl, area, deep, accent, fade);
    }

    /// <summary>
    /// The tank's cells as one draw lays them out: the area, a cell's size, where the sand starts and the font's ascender;
    /// and what every part shares: the deep water's color, the seconds since it started and the fade.
    /// </summary>
    private readonly record struct TankGrid(RectF Area, float CellW, float CellH, float SandTop, float Ascender, uint Deep, float T, float Fade);

    /// <summary>Sand: a lighter strip along the bottom with a few pebbles.</summary>
    private void DrawSand(DrawList dl, in TankGrid g)
    {
        var th = window.Theme;
        var scheme = window.Scheme;
        var (area, cellW, cellH, sandTop, _, deep, _, fade) = g;
        uint sand = Colors.Mix(scheme.Ansi[3], deep, 0.6f);
        dl.Rect(area.X, sandTop, area.X + area.W, area.Y + area.H, sand, fade);
        dl.Rect(area.X, sandTop, area.X + area.W, sandTop + th.S(2), Colors.Mix(sand, scheme.Foreground, 0.15f), 0.6f * fade);
        for (int c = 0; c < _tank.Columns; c += 3)
        {
            float r = th.S(2 + (c * 13 % 5));
            float x = area.X + c * cellW + (c * 37 % 11), y = sandTop + cellH * (0.3f + (c * 17 % 7) / 10f);
            dl.RoundRect(new RectF(x, y, r * 2.2f, r * 1.6f), r, Colors.Mix(sand, c % 2 == 0 ? deep : scheme.Foreground, 0.25f), 0.8f * fade);
        }
    }

    /// <summary>Weed: strands of short segments that sway, more at the tip than at the root.</summary>
    private void DrawWeed(DrawList dl, in TankGrid g)
    {
        var th = window.Theme;
        var scheme = window.Scheme;
        var (area, cellW, cellH, sandTop, _, deep, t, fade) = g;
        uint weedDark = Colors.Mix(scheme.Ansi[2], deep, 0.4f), weedLight = Colors.Mix(scheme.Brights[2], deep, 0.1f);
        for (int c = 0; c < _tank.Columns; c++)
        {
            int h = Aquarium.WeedHeight(c);
            if (h == 0) continue;
            float height = h * cellH * 1.6f, x0 = area.X + (c + 0.5f) * cellW;
            const int Segments = 8;
            float px0 = x0, py0 = sandTop + cellH * 0.2f;
            for (int sgm = 1; sgm <= Segments; sgm++)
            {
                float k = sgm / (float)Segments;
                float x = x0 + MathF.Sin(t * 0.9f + c * 0.7f + k * 2.2f) * cellW * 1.6f * k * k;
                float y = sandTop + cellH * 0.2f - height * k;
                dl.Capsule(px0, py0, x, y, th.S(5.5f - 3.5f * k), Colors.Mix(weedDark, weedLight, k), fade);
                (px0, py0) = (x, y);
            }
        }
    }

    /// <summary>Bubbles: small rings that wobble as they rise and grow toward the surface.</summary>
    private void DrawBubbles(DrawList dl, in TankGrid g)
    {
        var th = window.Theme;
        var (area, cellW, cellH, _, _, deep, t, fade) = g;
        uint bubble = Colors.Mix(window.Scheme.Foreground, deep, 0.3f);
        foreach (var b in _tank.Bubbles)
        {
            float r = th.S(2.5f + 3f * (1 - b.Y / MathF.Max(1, _tank.Rows)));
            float x = area.X + (b.X + 0.5f) * cellW + MathF.Sin(t * 3 + b.X) * th.S(3);
            float y = area.Y + (b.Y + 0.5f) * cellH;
            dl.RoundedOutline(new RectF(x - r, y - r, r * 2, r * 2), r, MathF.Max(1, th.S(1.2f)), bubble, 0.55f * fade);
        }
    }

    /// <summary>Fish: the plain ones in the scheme's colors, a little dimmer; the agents' bold in their state's color.</summary>
    private void DrawFish(DrawList dl, in TankGrid g, float px)
    {
        var th = window.Theme;
        var scheme = window.Scheme;
        var (area, cellW, cellH, _, ascender, _, t, fade) = g;
        float Base(float row) => area.Y + row * cellH + ascender;
        uint[] plain = [scheme.Brights[3], scheme.Brights[1], scheme.Brights[5], scheme.Brights[6], scheme.Brights[2]];
        for (int i = 0; i < _tank.AllFish.Count; i++)
        {
            var f = _tank.AllFish[i];
            bool agent = f.Kind != Aquarium.Kind.Plain;
            uint color = TintColor((int)f.Kind, plain[i % plain.Length]);
            float y = Base(f.Y) + MathF.Sin(t * 2 + i) * th.S(2);
            float x = area.X + f.X * cellW;
            if (agent) dl.Shadow(new RectF(x - th.S(4), y - ascender, f.Text.Length * cellW + th.S(8), cellH), cellH / 2, th.S(10), 0.35f * fade, color);
            foreach (char ch in f.Text)
            {
                dl.Glyph(ch, x, y, px, color, (agent ? 1f : 0.8f) * fade, agent ? FontStyle.Bold : FontStyle.Regular);
                x += cellW;
            }
        }
    }

    private static bool InAny(List<(RectF Rect, string Who)> panes, float x, float y)
    {
#pragma warning disable S3267 // asked for every lit cell of the rain, every frame: no LINQ iterator or closure here
        foreach (var p in panes) if (p.Rect.Contains(x, y)) return true;
#pragma warning restore S3267
        return false;
    }

    /// <summary>Dim's captions are drawn at this alpha: readable, and easier on the pixels they light.</summary>
    public const float DimTextAlpha = 0.6f;

    /// <summary>"ready: Claude in erikterm, Codex in api" for dim's agents' line (two at most, then "+N"); null without any.</summary>
    public static string? DoneNames(IReadOnlyList<(RectF Rect, string Who)> done)
    {
        if (done.Count == 0) return null;
        string names = string.Join(", ", done.Take(2).Select(d => d.Who));
        return "ready: " + names + (done.Count > 2 ? $" +{done.Count - 2}" : "");
    }

    /// <summary>The time in the middle (screensaver_clock) and the agents' line near the bottom, each on a quiet backing.</summary>
    private void DrawCaptions(DrawList dl, RectF area, uint bg, uint rainColor, float fade, string? more = null)
    {
        var th = window.Theme;
        uint text = window.Scheme.Foreground;
        var (dx, dy) = Drift(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60, th.S(24));
        area = area.Offset(MathF.Round(dx), MathF.Round(dy));
        if (window.Settings.ScreensaverShowsClock)
        {
            string time = DateTime.Now.ToString("t", System.Globalization.CultureInfo.CurrentCulture);
            float px = MathF.Round(th.UiPx * 4), w = dl.Measure(time, px);
            var m = dl.MetricsFor(px);
            float padX = th.S(28), padY = th.S(12);
            var box = new RectF(MathF.Round(area.X + (area.W - w) / 2 - padX), MathF.Round(area.Y + (area.H - m.Height) / 2 - padY), MathF.Round(w + 2 * padX), MathF.Round(m.Height + 2 * padY));
            dl.RoundRect(box, th.S(14), bg, 0.85f * fade);
            dl.Text(time, box.X + padX, box.Y + padY + m.Ascender, px, text, 0.9f * fade);
        }
        var (working, done, idle) = window.AgentCounts();
        if (StatusText(working, done, idle) is { } status)
        {
            if (more is not null) status += " · " + more;
            status = dl.Ellipsize(status, th.UiPx, area.W * 0.8f); // a long line is cut short, never off the edge
            float px = th.UiPx, w = dl.Measure(status, px);
            var m = dl.MetricsFor(px);
            float padX = th.S(12), padY = th.S(6);
            var box = new RectF(MathF.Round(area.X + (area.W - w) / 2 - padX), MathF.Round(area.Bottom - th.S(28) - m.Height - 2 * padY), MathF.Round(w + 2 * padX), MathF.Round(m.Height + 2 * padY));
            dl.Panel(box, box.H / 2, bg, 0.88f * fade, rainColor, 0.5f * fade, MathF.Max(1, MathF.Round(th.Scale)));
            dl.Text(status, box.X + padX, box.Y + padY + m.Ascender, px, text, 0.85f * fade);
        }
    }

    /// <summary>
    /// The colors: the scheme's own background; the rain in screensaver_color, else whichever of the scheme's two greens
    /// stands out more against that background (dark and light schemes alike); heads toward the scheme's text color.
    /// </summary>
    public static (uint Background, uint Rain, uint Head) Palette(ColorScheme scheme, uint? configured)
    {
        uint bg = scheme.Background;
        uint rain = configured ?? MoreContrast(scheme.Ansi[2], scheme.Brights[2], bg);
        return (bg, rain, Colors.Mix(rain, scheme.Foreground, 0.75f));
    }

    private static uint MoreContrast(uint a, uint b, uint against) =>
        MathF.Abs(Luma(b) - Luma(against)) > MathF.Abs(Luma(a) - Luma(against)) ? b : a;

    private static float Luma(uint rgb) => 0.2126f * (rgb >> 16 & 0xFF) + 0.7152f * (rgb >> 8 & 0xFF) + 0.0722f * (rgb & 0xFF);
}
