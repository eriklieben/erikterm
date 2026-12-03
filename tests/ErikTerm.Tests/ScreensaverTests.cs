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
        public bool NeedsAttention(long now) => Attention;
        public void Redraw() { }
        public void Toast(ToastKind kind, string title, string? detail = null) { }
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
