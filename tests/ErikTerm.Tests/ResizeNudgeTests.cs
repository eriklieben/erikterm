using System.Text;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>What a Windows child gets after a resize, so a key the MSYS2 runtime swallows isn't a typed one (Pty/ResizeNudge.cs).</summary>
public class ResizeNudgeTests
{
    [Test]
    public async Task EachResizeGetsAShiftKeyUpInWin32InputMode()
    {
        // Arrange
        const string shiftUp = "\e[16;42;0;0;0;1_";

        // Act
        string two = Encoding.ASCII.GetString(ResizeNudge.For(2));

        // Assert
        await Assert.That(Encoding.ASCII.GetString(ResizeNudge.ShiftUp)).IsEqualTo(shiftUp);
        await Assert.That(two).IsEqualTo(shiftUp + shiftUp);
    }

    [Test]
    public async Task NoResizesNeedNoNudge()
    {
        // Act
        byte[] none = ResizeNudge.For(0);

        // Assert
        await Assert.That(none.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AWindowDragIsCappedAtAFewDozen()
    {
        // Act
        byte[] drag = ResizeNudge.For(500);

        // Assert
        await Assert.That(drag.Length).IsEqualTo(ResizeNudge.MaxPerBurst * ResizeNudge.ShiftUp.Length);
    }
}
