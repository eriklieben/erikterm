using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>The ring spinner's geometry: where the arc is at a given time, its round caps, the track, and standing still without animations.</summary>
public class RingSpinnerTests
{
    private const float Radius = 6, Thickness = 2;

    [Test]
    [Arguments(0L, -90f)]
    [Arguments(250L, 0f)]
    [Arguments(500L, 90f)]
    [Arguments(750L, 180f)]
    [Arguments(1000L, -90f)]
    [Arguments(2125L, -45f)]
    [Arguments(-250L, 180f)]
    public async Task TheArcTurnsOncePerSecond(long timeMs, float degrees)
    {
        // Act
        float start = RingSpinner.StartAngle(timeMs);

        // Assert
        await Assert.That(start * 180 / MathF.PI).IsEqualTo(degrees).Within(0.01f);
    }

    [Test]
    public async Task WithAnimationsOffTheClockStandsStill()
    {
        // Act
        long off = RingSpinner.Clock(123_456, animationMs: 0);
        long on = RingSpinner.Clock(123_456, animationMs: 160);

        // Assert
        await Assert.That(off).IsEqualTo(0);
        await Assert.That(RingSpinner.StartAngle(off)).IsEqualTo(RingSpinner.StartAngle(RingSpinner.Clock(999_999, 0)));
        await Assert.That(on).IsEqualTo(123_456);
    }

    [Test]
    public async Task TheArcCoversItsSweepAndNotTheRest()
    {
        // Arrange
        float start = RingSpinner.StartAngle(0), sweep = RingSpinner.Sweep; // from twelve o'clock, clockwise
        (float X, float Y) At(float degrees) => (Radius * MathF.Cos(degrees * MathF.PI / 180), Radius * MathF.Sin(degrees * MathF.PI / 180));

        // Act
        var middle = At(-90 + RingSpinner.SweepDegrees / 2);
        var opposite = At(90);
        float inside = RingSpinner.ArcCoverage(middle.X, middle.Y, Radius, Thickness, start, sweep);
        float outside = RingSpinner.ArcCoverage(opposite.X, opposite.Y, Radius, Thickness, start, sweep);
        float centre = RingSpinner.ArcCoverage(0, 0, Radius, Thickness, start, sweep);

        // Assert
        await Assert.That(inside).IsEqualTo(1f);
        await Assert.That(outside).IsEqualTo(0f);
        await Assert.That(centre).IsEqualTo(0f);
    }

    [Test]
    public async Task TheCapsAreRound()
    {
        // Arrange
        float start = RingSpinner.StartAngle(0), sweep = RingSpinner.Sweep;
        float before = start - 1.2f / Radius; // a little past the start, along the circle

        // Act
        float onTheCircle = RingSpinner.ArcCoverage(Radius * MathF.Cos(before), Radius * MathF.Sin(before), Radius, Thickness, start, sweep);
        float offTheCircle = RingSpinner.ArcCoverage((Radius + 1) * MathF.Cos(before), (Radius + 1) * MathF.Sin(before), Radius, Thickness, start, sweep);

        // Assert
        await Assert.That(onTheCircle).IsGreaterThan(0f).And.IsLessThan(1f);
        await Assert.That(offTheCircle).IsLessThan(onTheCircle);
    }

    [Test]
    public async Task TheTrackIsAThinRingWithSoftEdges()
    {
        // Act
        float middle = RingSpinner.TrackCoverage(0, Radius, Radius, Thickness);
        float edge = RingSpinner.TrackCoverage(0, Radius + 1.25f, Radius, Thickness);
        float inside = RingSpinner.TrackCoverage(0, Radius - 3, Radius, Thickness);

        // Assert
        await Assert.That(middle).IsEqualTo(1f);
        await Assert.That(edge).IsEqualTo(0.25f).Within(0.001f);
        await Assert.That(inside).IsEqualTo(0f);
    }
}
