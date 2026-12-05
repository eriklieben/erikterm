using ErikTerm.App.Ui;
using ErikTerm.App.Windowing;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>The digital rain model (Ui/DigitalRain.cs).</summary>
public class DigitalRainTests
{
    [Test]
    public async Task DropsStartAboveTheWindow()
    {
        // Arrange
        var rain = new DigitalRain(seed: 1);

        // Act
        rain.Resize(20, 10);

        // Assert
        bool anyLit = false;
        for (int c = 0; c < 20; c++)
            for (int r = 0; r < 10; r++)
                anyLit |= rain.Brightness(c, r) > 0;
        await Assert.That(anyLit).IsFalse();
    }

    [Test]
    public async Task RainFallsIn()
    {
        // Arrange
        var rain = new DigitalRain(seed: 1);
        rain.Resize(20, 10);

        // Act
        for (int i = 0; i < 40; i++) rain.Step(DigitalRain.FrameMs);

        // Assert
        int lit = 0, heads = 0;
        for (int c = 0; c < 20; c++)
            for (int r = 0; r < 10; r++)
            {
                if (rain.Brightness(c, r) > 0) lit++;
                if (rain.IsHead(c, r)) heads++;
            }
        await Assert.That(lit).IsGreaterThan(0);
        await Assert.That(heads).IsGreaterThan(0).And.IsLessThanOrEqualTo(20);
    }

    [Test]
    public async Task HeadIsBrightestAndTheTailFades()
    {
        // Arrange
        var rain = new DigitalRain(seed: 3);
        rain.Resize(1, 40);
        int head = -1;

        // Act
        for (int i = 0; i < 400 && head < 20; i++)
        {
            rain.Step(DigitalRain.FrameMs);
            head = Enumerable.Range(0, 40).FirstOrDefault(r => rain.IsHead(0, r), -1);
        }

        // Assert
        await Assert.That(head).IsGreaterThanOrEqualTo(4);
        await Assert.That(rain.Brightness(0, head)).IsEqualTo(1f);
        await Assert.That(rain.Brightness(0, head - 1)).IsLessThan(1f);
        await Assert.That(rain.Brightness(0, head - 1)).IsGreaterThanOrEqualTo(rain.Brightness(0, head - 2));
        await Assert.That(rain.Brightness(0, head + 1)).IsEqualTo(0f);
    }

    [Test]
    public async Task LitRowsCoverEveryBrightCell()
    {
        // Arrange
        var rain = new DigitalRain(seed: 7);
        rain.Resize(30, 15);

        // Act
        for (int i = 0; i < 100; i++) rain.Step(DigitalRain.FrameMs);

        // Assert
        for (int c = 0; c < 30; c++)
        {
            var (first, last) = rain.LitRows(c);
            for (int r = 0; r < 15; r++)
                if (rain.Brightness(c, r) > 0)
                    await Assert.That(r >= first && r <= last).IsTrue();
        }
    }

    [Test]
    public async Task ResizeToNothingDrawsNothing()
    {
        // Arrange
        var rain = new DigitalRain(seed: 1);

        // Act
        rain.Resize(0, 0);
        rain.Step(1000);

        // Assert
        await Assert.That((rain.Columns, rain.Rows, rain.Brightness(0, 0))).IsEqualTo((0, 0, 0f));
    }

    [Test]
    public async Task BinaryRainIsOnlyZerosAndOnes()
    {
        // Arrange
        var rain = new DigitalRain(seed: 3, RainGlyphs.Binary);

        // Act
        rain.Resize(20, 10);
        rain.Step(5000);

        // Assert
        var glyphs = Enumerable.Range(0, 10).SelectMany(r => Enumerable.Range(0, 20).Select(c => rain.Glyph(c, r))).Distinct().Order().ToArray();
        await Assert.That(glyphs).IsEquivalentTo(new[] { (int)'0', '1' });
    }

    [Test]
    public async Task PinnedScreenTextStaysAndBlanksStayDark()
    {
        // Arrange
        var rain = new DigitalRain(seed: 4, RainGlyphs.Screen);
        rain.Resize(3, 1);

        // Act
        rain.Pin((c, _) => c switch { 0 => 'A', 1 => 'b', _ => ' ' });
        for (int i = 0; i < 50; i++) rain.Step(1000);

        // Assert
        await Assert.That((rain.Glyph(0, 0), rain.Glyph(1, 0))).IsEqualTo(('A', 'b'));
        await Assert.That(rain.Glyph(2, 0)).IsEqualTo(0);
    }

    [Test]
    public async Task AScreenWithHardlyAnyTextKeepsTheRainsCharacters()
    {
        // Arrange: one character in 100 cells, under MinTextShare
        var rain = new DigitalRain(seed: 4, RainGlyphs.Screen);
        rain.Resize(10, 10);

        // Act
        rain.Pin((c, r) => c == 0 && r == 0 ? 'A' : ' ');

        // Assert
        await Assert.That(rain.Glyph(0, 0)).IsEqualTo('A');
        await Assert.That(rain.Glyph(5, 5)).IsGreaterThan(0x20);
    }

    [Test]
    public async Task ResizeForgetsThePinnedText()
    {
        // Arrange
        var rain = new DigitalRain(seed: 5, RainGlyphs.Screen);
        rain.Resize(2, 2);
        rain.Pin((_, _) => 'x');

        // Act
        rain.Resize(3, 2);

        // Assert
        await Assert.That(rain.Glyph(0, 0)).IsNotEqualTo('x');
    }
}

/// <summary>When the screensaver starts and stops, and which input it swallows (Windowing/WindowScreensaver.cs).</summary>
public class ScreensaverTests
{
    private const long Minute = 60_000;

    private sealed class FakeWindow(int minutes) : IScreensaverWindow
    {
        public Settings Settings { get; set; } = new() { ScreensaverAfterMinutes = minutes };
        public ColorScheme Scheme => ColorSchemes.Erik;
        public Theme Theme { get; } = new();
        public bool SuppressText { get; set; }
        public bool Attention;
        public bool IsHidden { get; set; }
        public bool IsFocused { get; set; }
        public bool OnBattery { get; set; }
        public (int, int, int) Agents;
        public int ScreenGlyphAt(float x, float y) => 0;
        public (int Working, int Done, int Idle) AgentCounts() => Agents;
        public void DonePanes(List<(RectF Rect, string Who)> into) { }
        public readonly List<(string Key, string Literal)> Saved = [];
        public readonly List<string> Toasts = [];
        /// <summary>Applies what was saved to <see cref="Settings"/> right away (a reload), or leaves it for later.</summary>
        public bool ReloadAtOnce = true;
        public string? SaveSettings(IReadOnlyList<(string Key, string Literal)> values)
        {
            Saved.AddRange(values);
            if (ReloadAtOnce) Reload();
            return null;
        }
        public void Reload()
        {
            var text = string.Join("\n", Saved.Select(v => $"{v.Key} = {v.Literal}"));
            Settings = SettingsLoader.Parse($"screensaver_after = {Settings.ScreensaverAfterMinutes}\n{text}").Settings;
        }
        public bool NeedsAttention(long now) => Attention;
        public void Redraw() { }
        public void Toast(ToastKind kind, string title, string? detail = null) => Toasts.Add(title);
    }

    /// <summary>A screensaver whose idle time counts from <paramref name="start"/>.</summary>
    private static WindowScreensaver At(FakeWindow w, long start)
    {
        var s = new WindowScreensaver(w);
        s.Input(ScreensaverInput.Motion, start, 0, 0, 0); // activity: the idle time counts from here
        return s;
    }

    [Test]
    public async Task StartsAfterTheIdleTime()
    {
        // Arrange
        var w = new FakeWindow(5);
        var s = At(w, 0);

        // Act
        s.Tick(5 * Minute - 1);
        bool early = s.Active;
        s.Tick(5 * Minute);

        // Assert
        await Assert.That((early, s.Active)).IsEqualTo((false, true));
    }

    [Test]
    public async Task OffByDefault()
    {
        // Arrange
        var w = new FakeWindow(0) { Settings = new Settings() };
        var s = At(w, 0);

        // Act
        s.Tick(24 * 60 * Minute);

        // Assert
        await Assert.That(s.Active).IsFalse();
        await Assert.That(s.WakeMs(0)).IsEqualTo(int.MaxValue);
    }

    [Test]
    public async Task ActivityPushesItBack()
    {
        // Arrange
        var w = new FakeWindow(5);
        var s = At(w, 0);

        // Act
        s.Input(ScreensaverInput.KeyDown, 4 * Minute, scancode: 4);
        s.Input(ScreensaverInput.KeyUp, 4 * Minute, scancode: 4);
        s.Tick(5 * Minute);

        // Assert
        await Assert.That(s.Active).IsFalse();
        await Assert.That(s.WakeMs(5 * Minute)).IsEqualTo((int)(4 * Minute));
    }

    [Test]
    public async Task DoesNotStartWhileSomethingNeedsTheUser()
    {
        // Arrange
        var w = new FakeWindow(1) { Attention = true };
        var s = At(w, 0);

        // Act
        s.Tick(10 * Minute);

        // Assert
        await Assert.That(s.Active).IsFalse();
        await Assert.That(s.WakeMs(10 * Minute)).IsEqualTo(1000);
    }

    [Test]
    public async Task StopsWhenAnAgentStartsWaiting()
    {
        // Arrange
        var w = new FakeWindow(1);
        var s = At(w, 0);
        s.Tick(Minute);

        // Act
        w.Attention = true;
        s.Tick(Minute + 100);

        // Assert
        await Assert.That(s.Active).IsFalse();
    }

    [Test]
    public async Task TheKeyThatEndsItIsSwallowedWithItsTextRepeatAndRelease()
    {
        // Arrange
        var w = new FakeWindow(1);
        var s = At(w, 0);
        s.Tick(Minute);

        // Act
        bool down = s.Input(ScreensaverInput.KeyDown, Minute + 1000, scancode: 4);
        bool text = s.Input(ScreensaverInput.Text, Minute + 1000);
        bool repeat = s.Input(ScreensaverInput.KeyDown, Minute + 1100, scancode: 4);
        bool up = s.Input(ScreensaverInput.KeyUp, Minute + 1200, scancode: 4);
        bool next = s.Input(ScreensaverInput.KeyDown, Minute + 1300, scancode: 5);
        bool nextText = s.Input(ScreensaverInput.Text, Minute + 1300);

        // Assert
        await Assert.That(s.Active).IsFalse();
        await Assert.That((down, text, repeat, up)).IsEqualTo((true, true, true, true));
        await Assert.That((next, nextText)).IsEqualTo((false, false));
    }

    [Test]
    public async Task AClickEndsItAndBothHalvesAreSwallowed()
    {
        // Arrange
        var w = new FakeWindow(1);
        var s = At(w, 0);
        s.Tick(Minute);

        // Act
        bool down = s.Input(ScreensaverInput.ButtonDown, Minute + 1000);
        bool up = s.Input(ScreensaverInput.ButtonUp, Minute + 1100);
        bool nextDown = s.Input(ScreensaverInput.ButtonDown, Minute + 2000);

        // Assert
        await Assert.That((down, up, nextDown, s.Active)).IsEqualTo((true, true, false, false));
    }

    [Test]
    public async Task ASmallMouseNudgeDoesNotEndIt()
    {
        // Arrange
        var w = new FakeWindow(1);
        var s = At(w, 0);
        long t = Minute;
        s.Tick(t);
        t += WindowScreensaver.MoveGraceMs;

        // Act
        s.Input(ScreensaverInput.Motion, t, 0, 100, 100);
        s.Input(ScreensaverInput.Motion, t + 10, 0, 103, 104);
        bool nudged = s.Active;
        bool swallowed = s.Input(ScreensaverInput.Motion, t + 20, 0, 140, 100);

        // Assert
        await Assert.That((nudged, swallowed, s.Active)).IsEqualTo((true, true, false));
    }

    [Test]
    public async Task MovesRightAfterStartingFromThePaletteDoNotEndIt()
    {
        // Arrange
        var w = new FakeWindow(0);
        var s = new WindowScreensaver(w);
        s.Start(1000);

        // Act
        s.Input(ScreensaverInput.Motion, 1100, 0, 0, 0);
        s.Input(ScreensaverInput.Motion, 1200, 0, 500, 500);

        // Assert
        await Assert.That(s.Active).IsTrue();
    }

    [Test]
    public async Task FramesComeOnATimerWhileItRuns()
    {
        // Arrange
        var w = new FakeWindow(1);
        var s = At(w, 0);

        // Act
        s.Tick(Minute);
        s.Tick(Minute + 10);

        // Assert
        await Assert.That(s.WakeMs(Minute + 10)).IsEqualTo(DigitalRain.FrameMs - 10);
    }

    [Test]
    public async Task AllWindowsStartTogetherAndInputInOneEndsItEverywhere()
    {
        // Arrange: two windows on one clock
        var clock = new ScreensaverClock { LastInputAt = 0 };
        var a = new WindowScreensaver(new FakeWindow(1), clock);
        var b = new WindowScreensaver(new FakeWindow(1), clock);
        a.Tick(Minute);
        b.Tick(Minute);
        bool both = a.Active && b.Active;

        // Act: a key in window a
        bool swallowed = a.Input(ScreensaverInput.KeyDown, Minute + 5000, scancode: 4);
        b.Tick(Minute + 5010);

        // Assert
        await Assert.That(both).IsTrue();
        await Assert.That((swallowed, a.Active, b.Active)).IsEqualTo((true, false, false));
    }

    [Test]
    public async Task UnfocusedOnlyLeavesTheFocusedWindowAlone()
    {
        // Arrange
        var focused = new FakeWindow(1) { IsFocused = true };
        focused.Settings = focused.Settings with { ScreensaverUnfocusedOnly = true };
        var other = new FakeWindow(1);
        other.Settings = other.Settings with { ScreensaverUnfocusedOnly = true };
        var clock = new ScreensaverClock { LastInputAt = 0 };
        var f = new WindowScreensaver(focused, clock);
        var o = new WindowScreensaver(other, clock);

        // Act
        f.Tick(Minute);
        o.Tick(Minute);
        bool before = o.Active;
        other.IsFocused = true; // the user comes back to it
        o.Tick(Minute + 100);

        // Assert
        await Assert.That((f.Active, before, o.Active)).IsEqualTo((false, true, false));
    }

    [Test]
    public async Task RainFallsOverTheSchemesOwnBackground()
    {
        // Act
        var (bg, rain, head) = WindowScreensaver.Palette(ColorSchemes.Erik, configured: null);

        // Assert
        await Assert.That(bg).IsEqualTo(ColorSchemes.Erik.Background);
        await Assert.That(rain == ColorSchemes.Erik.Ansi[2] || rain == ColorSchemes.Erik.Brights[2]).IsTrue();
        await Assert.That(head).IsNotEqualTo(rain);
    }

    [Test]
    public async Task OnALightSchemeTheDarkerGreenIsPicked()
    {
        // Arrange: a white background, a dark and a light green
        var light = ColorSchemes.Erik with { Background = 0xFFFFFF, Foreground = 0x202020, Ansi = [.. ColorSchemes.Erik.Ansi], Brights = [.. ColorSchemes.Erik.Brights] };
        light.Ansi[2] = 0x2E7D32;
        light.Brights[2] = 0xA5D6A7;

        // Act
        var (_, rain, _) = WindowScreensaver.Palette(light, configured: null);

        // Assert
        await Assert.That(rain).IsEqualTo(0x2E7D32u);
    }

    [Test]
    public async Task ScreensaverColorSettingWins()
    {
        // Arrange
        var r = SettingsLoader.Parse("screensaver_color = \"#ff8800\"\nscreensaver_unfocused_only = true");

        // Act
        var (_, rain, _) = WindowScreensaver.Palette(ColorSchemes.Erik, r.Settings.ScreensaverColor);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(rain).IsEqualTo(0xFF8800u);
        await Assert.That(r.Settings.ScreensaverUnfocusedOnly).IsTrue();
    }

    [Test]
    public async Task OnBatteryTheRainMovesAtHalfTheRate()
    {
        // Arrange
        var w = new FakeWindow(1) { OnBattery = true };
        var s = At(w, 0);

        // Act
        s.Tick(Minute);
        s.Tick(Minute + 10);

        // Assert
        await Assert.That(s.FrameMs).IsEqualTo(DigitalRain.BatteryFrameMs);
        await Assert.That(s.WakeMs(Minute + 10)).IsEqualTo(DigitalRain.BatteryFrameMs - 10);
    }

    [Test]
    [Arguments(0, 0, 0, null)]
    [Arguments(1, 0, 0, "1 agent · 1 working")]
    [Arguments(2, 1, 0, "3 agents · 2 working · 1 done")]
    [Arguments(0, 0, 4, "4 agents · 4 idle")]
    [Arguments(1, 1, 1, "3 agents · 1 working · 1 done · 1 idle")]
    public async Task StatusLineCountsTheAgents(int working, int done, int idle, string? expected)
    {
        // Act
        string? text = WindowScreensaver.StatusText(working, done, idle);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    [Arguments("katakana", RainGlyphs.Katakana)]
    [Arguments("binary", RainGlyphs.Binary)]
    [Arguments("screen", RainGlyphs.Screen)]
    [Arguments("", RainGlyphs.Katakana)]
    public async Task GlyphStyleFromTheSetting(string setting, RainGlyphs expected)
    {
        // Act
        var style = WindowScreensaver.GlyphStyle(setting);

        // Assert
        await Assert.That(style).IsEqualTo(expected);
    }

    [Test]
    public async Task GlyphsAndClockSettings()
    {
        // Act
        var r = SettingsLoader.Parse("screensaver_glyphs = \"screen\"\nscreensaver_clock = true");

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That((r.Settings.ScreensaverGlyphs, r.Settings.ScreensaverShowsClock)).IsEqualTo(("screen", true));
    }

    [Test]
    public async Task UnknownGlyphsSettingIsReported()
    {
        // Act
        var r = SettingsLoader.Parse("screensaver_glyphs = \"emoji\"");

        // Assert
        await Assert.That(r.Diagnostics).IsNotEmpty();
        await Assert.That(r.Settings.ScreensaverGlyphs).IsEqualTo("katakana");
    }

    [Test]
    public async Task DimRedrawsOnceASecond()
    {
        // Arrange
        var w = new FakeWindow(1) { Settings = new() { ScreensaverAfterMinutes = 1, ScreensaverStyle = "dim" } };
        var s = At(w, 0);

        // Act
        s.Tick(Minute);
        s.Tick(Minute + 10);

        // Assert
        await Assert.That(s.IsDim).IsTrue();
        await Assert.That(s.WakeMs(Minute + 10)).IsEqualTo(WindowScreensaver.DimFrameMs - 10);
    }

    [Test]
    public async Task TheCaptionsDriftWithinRangeAndDontRepeatForAnHour()
    {
        // Act
        var spots = Enumerable.Range(0, 63).Select(m => WindowScreensaver.Drift(m, range: 24)).ToList();

        // Assert
        await Assert.That(spots.All(p => MathF.Abs(p.X) <= 24 && MathF.Abs(p.Y) <= 24)).IsTrue();
        await Assert.That(spots.Distinct().Count()).IsEqualTo(63);
        await Assert.That(WindowScreensaver.Drift(63, 24)).IsEqualTo(spots[0]);
    }

    [Test]
    [Arguments(0, null)]
    [Arguments(1, "ready: Claude in api")]
    [Arguments(2, "ready: Claude in api, Codex in web")]
    [Arguments(4, "ready: Claude in api, Codex in web +2")]
    public async Task DimNamesTheFinishedAgents(int count, string? expected)
    {
        // Arrange
        string[] who = ["Claude in api", "Codex in web", "Copilot in cli", "Claude in docs"];
        var done = who.Take(count).Select(w => (new RectF(0, 0, 10, 10), w)).ToList();

        // Act
        string? text = WindowScreensaver.DoneNames(done);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task StyleSetting()
    {
        // Act
        var dim = SettingsLoader.Parse("screensaver_style = \"dim\"");
        var wrong = SettingsLoader.Parse("screensaver_style = \"pipes\"");

        // Assert
        await Assert.That(dim.Settings.ScreensaverStyle).IsEqualTo("dim");
        await Assert.That(wrong.Diagnostics).IsNotEmpty();
        await Assert.That(new Settings().ScreensaverStyle).IsEqualTo("rain");
    }

    [Test]
    public async Task ThePaletteOffersEachKindAndMarksTheCurrentOne()
    {
        // Arrange
        var w = new FakeWindow(1);
        var s = new WindowScreensaver(w);
        var list = new List<Command>();

        // Act
        s.AddCommands(list);

        // Assert
        var titles = list.Select(c => c.Title).ToList();
        await Assert.That(titles).Contains("Screensaver: Digital Rain  (current)");
        await Assert.That(titles).Contains("Screensaver: Dim");
        await Assert.That(titles).Contains("Screensaver Clock: On  (now off)");
        await Assert.That(list.Count).IsEqualTo(WindowScreensaver.Kinds.Length + 1);
        await Assert.That(titles).Contains("Screensaver: Aquarium");
    }

    [Test]
    public async Task PickingAKindSavesItAndPreviewsIt()
    {
        // Arrange
        var w = new FakeWindow(15);
        var s = new WindowScreensaver(w);
        var list = new List<Command>();
        s.AddCommands(list);

        // Act
        list.Single(c => c.Title.StartsWith("Screensaver: Dim", StringComparison.Ordinal)).Run!();

        // Assert
        await Assert.That(w.Saved).Contains(("screensaver_style", "\"dim\""));
        await Assert.That(w.Settings.ScreensaverStyle).IsEqualTo("dim");
        await Assert.That(s.Active).IsTrue();
        await Assert.That(w.Toasts.Single()).IsEqualTo("Screensaver: Dim");
    }

    [Test]
    public async Task ThePreviewWaitsForTheReload()
    {
        // Arrange
        var w = new FakeWindow(15) { ReloadAtOnce = false };
        var s = new WindowScreensaver(w);
        var list = new List<Command>();
        s.AddCommands(list);
        list.Single(c => c.Title.StartsWith("Screensaver: Binary Rain", StringComparison.Ordinal)).Run!();
        bool before = s.Active;

        // Act
        w.Reload();
        s.Tick(Environment.TickCount64);

        // Assert
        await Assert.That(before).IsFalse();
        await Assert.That(s.Active).IsTrue();
        await Assert.That(w.Settings.ScreensaverGlyphs).IsEqualTo("binary");
    }

    [Test]
    public async Task EachKindIsCurrentOnlyAfterItsOwnSettings()
    {
        // Act
        var matrix = WindowScreensaver.Kinds.Select(k =>
        {
            var applied = SettingsLoader.Parse(string.Join("\n", k.Values.Select(v => $"{v.Key} = {v.Literal}"))).Settings;
            return WindowScreensaver.Kinds.Select(other => other.IsCurrent(applied)).ToArray();
        }).ToArray();

        // Assert: the identity matrix
        for (int i = 0; i < matrix.Length; i++)
            for (int j = 0; j < matrix.Length; j++)
                await Assert.That(matrix[i][j]).IsEqualTo(i == j);
    }

    [Test]
    public async Task ScreensaverAfterSetting()
    {
        // Act
        var r = SettingsLoader.Parse("screensaver_after = 15");

        // Assert
        await Assert.That(r.Settings.ScreensaverAfterMinutes).IsEqualTo(15);
        await Assert.That(r.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task ReduceMotionTurnsItOff()
    {
        // Arrange
        var configured = new Settings { ScreensaverAfterMinutes = 10, ReduceMotion = AccessibilityMode.On };

        // Act
        var (s, _) = AccessibilityPolicy.Apply(configured, new SystemAccessibility());

        // Assert
        await Assert.That(s.ScreensaverAfterMinutes).IsEqualTo(0);
    }
}

/// <summary>The starfield and aquarium screensavers' models (ErikTerm.Ui/Starfield.cs, Aquarium.cs).</summary>
public class StarfieldAndAquariumTests
{
    [Test]
    public async Task StarsComeCloserAndStartAgainFarAway()
    {
        // Arrange
        var field = new Starfield(seed: 1, count: 50);
        field.Reset();
        float before = field.Stars[0].Z;

        // Act
        field.Step(100, aspect: 1.5f);
        float after = field.Stars[0].Z;
        for (int i = 0; i < 200; i++) field.Step(100, aspect: 1.5f);

        // Assert
        await Assert.That(after < before || after == 1).IsTrue();
        foreach (var s in field.Stars.ToArray()) await Assert.That(s.Z).IsGreaterThan(Starfield.Near);
    }

    [Test]
    public async Task AFinishedAgentsStarsAreBlue()
    {
        // Arrange
        var field = new Starfield(seed: 2, count: 400);
        field.Agents(working: 0, done: 1, idle: 0);

        // Act
        field.Reset();
        var tints = field.Stars.ToArray().Select(s => s.Tint).Distinct().ToList();

        // Assert
        await Assert.That(tints).Contains(Starfield.Tint.Done);
        await Assert.That(tints).DoesNotContain(Starfield.Tint.Working);
    }

    [Test]
    public async Task EachAgentHasAFishAndAFinishedOneRisesToTheTop()
    {
        // Arrange
        var tank = new Aquarium(seed: 3);
        tank.Resize(80, 30);

        // Act
        tank.Agents(working: 2, done: 1, idle: 0);
        for (int i = 0; i < 300; i++) tank.Step(100);

        // Assert
        await Assert.That(tank.AllFish.Count(f => f.Kind == Aquarium.Kind.Working)).IsEqualTo(2);
        var done = tank.AllFish.Single(f => f.Kind == Aquarium.Kind.Done);
        await Assert.That(done.Y).IsEqualTo(1f);
        foreach (var f in tank.AllFish) await Assert.That(f.X).IsBetween(-8f, 81f);
    }

    [Test]
    public async Task AnEmptyTankDoesNothing()
    {
        // Arrange
        var tank = new Aquarium(seed: 4);
        tank.Agents(1, 0, 0);

        // Act
        tank.Step(100);
        tank.Resize(0, 0);
        tank.Step(100);

        // Assert
        await Assert.That(tank.Bubbles).IsEmpty();
    }

    [Test]
    public async Task WeedNeverDividesByZero()
    {
        // Act
        var heights = Enumerable.Range(0, 22).Select(Aquarium.WeedHeight).ToList();

        // Assert
        await Assert.That(heights.Max()).IsEqualTo(3);
        await Assert.That(heights.Count(h => h > 0)).IsGreaterThan(2);
    }

    [Test]
    [Arguments("starfield")]
    [Arguments("aquarium")]
    public async Task TheStylesAreSettings(string style)
    {
        // Act
        var parsed = SettingsLoader.Parse($"screensaver_style = \"{style}\"");

        // Assert
        await Assert.That(parsed.Diagnostics).IsEmpty();
        await Assert.That(parsed.Settings.ScreensaverStyle).IsEqualTo(style);
    }
}
