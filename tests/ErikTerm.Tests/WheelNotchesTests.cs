using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>Wheel deltas to whole notches (Ui/WheelNotches.cs): trackpads send fractions, wheels whole clicks.</summary>
public class WheelNotchesTests
{
    [Test]
    public async Task NotchedWheelGivesOneNotchPerClick()
    {
        // Arrange
        var w = new WheelNotches();

        // Act
        int[] notches = [w.Add(1), w.Add(1), w.Add(-1)];

        // Assert
        await Assert.That(notches).IsEquivalentTo([1, 1, -1], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TrackpadFractionsAddUpToANotch()
    {
        // Arrange
        var w = new WheelNotches();

        // Act
        int[] notches = [w.Add(0.3f), w.Add(0.3f), w.Add(0.3f), w.Add(0.3f)];

        // Assert
        await Assert.That(notches).IsEquivalentTo([0, 0, 0, 1], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TurningBackStartsFromZero()
    {
        // Arrange
        var w = new WheelNotches();
        w.Add(0.9f);

        // Act
        int back = w.Add(-0.5f);
        int further = w.Add(-0.6f);

        // Assert
        await Assert.That((back, further)).IsEqualTo((0, -1));
    }

    [Test]
    public async Task LargeDeltaGivesSeveralNotches()
    {
        // Arrange
        var w = new WheelNotches();

        // Act
        int notches = w.Add(-2.5f);

        // Assert
        await Assert.That((notches, w.Add(-0.5f))).IsEqualTo((-2, -1));
    }
}
