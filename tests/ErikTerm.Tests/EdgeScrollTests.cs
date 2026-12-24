using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>
/// A selection drag held past a pane's edge (Ui/EdgeScroll.cs): lines keep coming while the pointer stays out, without
/// it moving. Positive lines scroll toward older ones (the pointer is above the pane).
/// </summary>
public class EdgeScrollTests
{
    /// <summary>The lines that come due when the loop asks every <paramref name="stepMs"/> until <paramref name="untilMs"/>.</summary>
    private static int Held(ref EdgeScroll scroll, int untilMs, int stepMs = 50)
    {
        int lines = 0;
        for (int now = stepMs; now <= untilMs; now += stepMs) lines += scroll.Due(now);
        return lines;
    }

    [Test]
    [Arguments(-0.5f, 1)] // above the pane: toward older lines
    [Arguments(2f, -1)]   // below it: toward newer ones
    public async Task LeavingThePaneScrollsALineAtOnce(float cellsOut, int expected)
    {
        // Arrange
        var scroll = new EdgeScroll();

        // Act
        int lines = scroll.Move(cellsOut, 0);

        // Assert
        await Assert.That(lines).IsEqualTo(expected);
        await Assert.That(scroll.Active).IsTrue();
    }

    [Test]
    public async Task HeldStillPastTheEdgeLinesKeepComing()
    {
        // Arrange: one move just above the pane, and then the mouse does not move again.
        var scroll = new EdgeScroll();
        scroll.Move(-0.1f, 0);

        // Act
        int afterOneSecond = Held(ref scroll, 1000);

        // Assert: about twenty lines a second at the edge.
        await Assert.That(afterOneSecond).IsBetween(19, 23);
    }

    [Test]
    public async Task HeldBelowThePaneTheLinesGoTheOtherWay()
    {
        // Arrange
        var scroll = new EdgeScroll();
        scroll.Move(0.1f, 0);

        // Act
        int afterOneSecond = Held(ref scroll, 1000);

        // Assert
        await Assert.That(afterOneSecond).IsBetween(-23, -19);
    }

    [Test]
    public async Task FurtherPastTheEdgeScrollsFaster()
    {
        // Arrange
        var near = new EdgeScroll();
        var far = new EdgeScroll();
        near.Move(-0.5f, 0);
        far.Move(-6f, 0);

        // Act
        int nearLines = Held(ref near, 500), farLines = Held(ref far, 500);

        // Assert
        await Assert.That(farLines).IsGreaterThan(2 * nearLines);
    }

    [Test]
    public async Task MovingThePointerOutsideAddsNoLinesOfItsOwn()
    {
        // Arrange
        var scroll = new EdgeScroll();
        scroll.Move(-1f, 0);

        // Act: three more mouse moves within three milliseconds.
        int[] lines = [scroll.Move(-1.1f, 1), scroll.Move(-1.2f, 2), scroll.Move(-1.3f, 3)];

        // Assert
        await Assert.That(lines).IsEquivalentTo([0, 0, 0], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ComingBackInsideStopsIt()
    {
        // Arrange
        var scroll = new EdgeScroll();
        scroll.Move(-1f, 0);

        // Act
        int onReturn = scroll.Move(0, 20);
        int later = scroll.Due(1000);

        // Assert
        await Assert.That(onReturn).IsEqualTo(0);
        await Assert.That(later).IsEqualTo(0);
        await Assert.That(scroll.Active).IsFalse();
        await Assert.That(scroll.WakeMs(1000)).IsEqualTo(int.MaxValue);
    }

    [Test]
    public async Task CrossingToTheOtherEdgeTurnsAround()
    {
        // Arrange
        var scroll = new EdgeScroll();
        scroll.Move(-1f, 0);

        // Act
        int below = scroll.Move(1f, 10);

        // Assert
        await Assert.That(below).IsEqualTo(-1);
    }

    [Test]
    public async Task TheLoopIsWokenWhenTheNextLineIsDue()
    {
        // Arrange: 20 + 12 × 0.5 = 26 lines a second, a line every 38.5 ms.
        var scroll = new EdgeScroll();
        scroll.Move(-0.5f, 0);

        // Act
        int wake = scroll.WakeMs(0);
        int tooEarly = scroll.Due(wake - 2);
        int wakeAgain = scroll.WakeMs(wake - 2);
        int onTime = scroll.Due(wake);

        // Assert
        await Assert.That(wake).IsEqualTo(39);
        await Assert.That(tooEarly).IsEqualTo(0);
        await Assert.That(wakeAgain).IsBetween(1, 3);
        await Assert.That(onTime).IsEqualTo(1);
    }

    [Test]
    public async Task AStalledLoopDoesNotJumpAScreen()
    {
        // Arrange
        var scroll = new EdgeScroll();
        scroll.Move(-1f, 0);

        // Act: nothing asked for ten seconds.
        int lines = scroll.Due(10_000);

        // Assert: a quarter of a second's worth at 32 lines a second.
        await Assert.That(lines).IsEqualTo(8);
    }
}
