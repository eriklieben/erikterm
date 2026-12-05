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
    /// <summary>An agent waits for the user, or a notification or question bar is showing: no screensaver over that.</summary>
    bool NeedsAttention(long now);
    /// <summary>Minimized, hidden or covered: the rain stands still.</summary>
    bool IsHidden { get; }
    /// <summary>The window has the keyboard focus (screensaver_unfocused_only).</summary>
    bool IsFocused { get; }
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
/// Reduce motion sets screensaver_after to 0 (Config/Accessibility.cs).
/// </summary>
internal sealed class WindowScreensaver(IScreensaverWindow window, ScreensaverClock? sharedClock = null)
{
    /// <summary>A mouse move must go this far (pixels) to end it: a bumped desk shouldn't.</summary>
    public const float MoveSlop = 12;
    /// <summary>Mouse moves right after starting (from the palette) don't end it.</summary>
    public const int MoveGraceMs = 600;
    public const int FadeInMs = 800;

    private readonly DigitalRain _rain = new(Environment.TickCount);
    private readonly ScreensaverClock _clock = sharedClock ?? new ScreensaverClock();
    private long _startedAt, _frameAt, _steppedAt;
    private bool _active;
    private int? _swallowScancode;
    private int _swallowButtons;
    private float _anchorX = float.NaN, _anchorY;

    public bool Active => _active;

    private bool UnfocusedOnlyAndFocused => window.Settings.ScreensaverUnfocusedOnly && window.IsFocused;

    private long IdleMs => window.Settings.ScreensaverAfterMinutes * 60_000L;

    /// <summary>Starts it now (the palette, or the idle timer).</summary>
    public void Start(long now)
    {
        if (_active) return;
        _active = true;
        _startedAt = _steppedAt = now;
        _frameAt = now + DigitalRain.FrameMs; // this redraw is the first frame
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

    /// <summary>Hook from Tick: starts it after the idle time; while it runs, a frame every <see cref="DigitalRain.FrameMs"/>.</summary>
    public void Tick(long now)
    {
        if (_active)
        {
            // Input in any window ends it in all of them; so does focusing a window that only rains unfocused.
            if (_clock.LastInputAt > _startedAt || window.NeedsAttention(now) || UnfocusedOnlyAndFocused) { Stop(now); return; }
            if (window.IsHidden || now < _frameAt) return;
            _rain.Step(now - _steppedAt);
            _steppedAt = now;
            _frameAt = now + DigitalRain.FrameMs;
            window.Redraw();
            return;
        }
        if (IdleMs > 0 && now - _clock.LastInputAt >= IdleMs && !window.IsHidden && !UnfocusedOnlyAndFocused && !window.NeedsAttention(now)) Start(now);
    }

    /// <summary>Hook from the loop's wake-up: the next rain frame, else when the idle time is up.</summary>
    public int WakeMs(long now)
    {
        if (_active) return window.IsHidden ? 1000 : (int)Math.Clamp(_frameAt - now, 1, DigitalRain.FrameMs);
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
        return false;
    }

    /// <summary>Hook from DrawOverlays, above everything: the rain over the whole window.</summary>
    public void Draw(DrawList dl, RectF area, long now)
    {
        if (!_active || area.W <= 0 || area.H <= 0) return;
        var th = window.Theme;
        var scheme = window.Scheme;
        float fade = Math.Clamp((now - _startedAt) / (float)FadeInMs, 0, 1);
        var (bg, rainColor, head) = Palette(scheme, window.Settings.ScreensaverColor);
        dl.Rect(area, bg, 0.97f * fade);

        float px = MathF.Round(th.UiPx * 1.15f);
        var m = dl.MetricsFor(px);
        float cellW = MathF.Ceiling(MathF.Max(1, m.Advance) * 1.25f), cellH = MathF.Ceiling(MathF.Max(1, m.Height) * 1.05f);
        _rain.Resize((int)(area.W / cellW), (int)(area.H / cellH) + 1);

        float left = area.X + (area.W - _rain.Columns * cellW) / 2;
        for (int c = 0; c < _rain.Columns; c++)
        {
            var (first, last) = _rain.LitRows(c);
            float x = left + c * cellW;
            for (int r = first; r <= last; r++)
            {
                float b = _rain.Brightness(c, r);
                if (b <= 0) continue;
                float baseline = area.Y + r * cellH + m.Ascender;
                dl.Glyph(_rain.Glyph(c, r), x, baseline, px, _rain.IsHead(c, r) ? head : rainColor, b * fade);
            }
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
