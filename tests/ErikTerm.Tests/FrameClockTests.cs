using ErikTerm.App.Host;

namespace ErikTerm.Tests;

public class FrameClockTests
{
    private int _asked, _woken;

    private FrameClock Clock() => new(() => _asked++, () => _woken++);

    [Test]
    public async Task A_frame_waits_until_the_one_before_was_shown()
    {
        // Arrange
        var clock = Clock();

        // Act
        int first = clock.WaitMs(5000);
        clock.Presenting(5000);
        int second = clock.WaitMs(5008);
        clock.Shown();
        int after = clock.WaitMs(5009);

        // Assert
        await Assert.That((first, second, after)).IsEqualTo((0, FrameClock.HiddenMs - 8, 0));
        await Assert.That((_asked, _woken)).IsEqualTo((1, 1));
    }

    [Test]
    public async Task A_window_that_isnt_shown_draws_now_and_then_and_asks_once()
    {
        // Arrange
        var clock = Clock();
        clock.Presenting(5000);

        // Act
        int due = clock.WaitMs(5000 + FrameClock.HiddenMs);
        clock.Presenting(5000 + FrameClock.HiddenMs);
        int next = clock.WaitMs(5000 + FrameClock.HiddenMs);

        // Assert
        await Assert.That((due, next)).IsEqualTo((0, FrameClock.HiddenMs));
        await Assert.That((_asked, _woken)).IsEqualTo((1, 0));
    }

    [Test]
    public async Task The_loop_sleeps_on_when_no_frame_waits()
    {
        // Arrange
        var clock = Clock();
        clock.Presenting(5000);

        // Act
        clock.Shown();
        clock.Presenting(6000);

        // Assert
        await Assert.That((_asked, _woken)).IsEqualTo((2, 0));
    }
}
