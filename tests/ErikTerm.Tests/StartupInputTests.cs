using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>When input typed into a starting Windows console child may go to it (Pty/StartupInput.cs).</summary>
public class StartupInputTests
{
    private const long Start = 1_000;

    [Test]
    public async Task AChildThatPrintsNothingGetsItsInputAtTheLimit()
    {
        // Arrange
        var startup = new StartupInput(Start, quietMs: 150, limitMs: 3000);

        // Act
        long readyAt = startup.ReadyAt;

        // Assert
        await Assert.That(readyAt).IsEqualTo(Start + 3000);
        await Assert.That(startup.IsReady(Start + 2999)).IsFalse();
        await Assert.That(startup.IsReady(Start + 3000)).IsTrue();
    }

    [Test]
    public async Task ConPTYsOwnStartupOutputIsNotAPrompt()
    {
        // Arrange: what a pseudoconsole writes before the child does: modes, a cleared screen, the title, a DA1 query.
        var startup = new StartupInput(Start);

        // Act
        startup.Output("\e[?9001h\e[?1004h\e[?25l\e[2J\e[m\e[H\r\n  \r\n\e]0;C:\\Program Files\\Git\\usr\\bin\\sh.exe\a\e[c\e(B\e[?25h"u8, Start + 20);

        // Assert
        await Assert.That(startup.SawText).IsFalse();
        await Assert.That(startup.ReadyAt).IsEqualTo(Start + StartupInput.DefaultLimitMs);
    }

    [Test]
    public async Task TheInputGoesOnceThePromptHasBeenQuietForAMoment()
    {
        // Arrange
        var startup = new StartupInput(Start, quietMs: 150, limitMs: 3000);
        startup.Output("\e[2J\e[H"u8, Start + 10);

        // Act
        startup.Output("$ "u8, Start + 800);

        // Assert
        await Assert.That(startup.SawText).IsTrue();
        await Assert.That(startup.ReadyAt).IsEqualTo(Start + 950);
        await Assert.That(startup.IsReady(Start + 949)).IsFalse();
        await Assert.That(startup.IsReady(Start + 950)).IsTrue();
    }

    [Test]
    public async Task MoreOutputAfterTheTextMovesTheReleaseLater()
    {
        // Arrange: a banner, then the profile still printing.
        var startup = new StartupInput(Start, quietMs: 150, limitMs: 3000);
        startup.Output("PowerShell 7.5\r\n"u8, Start + 300);

        // Act
        startup.Output("\e[?25l"u8, Start + 400);
        startup.Output("PS C:\\> "u8, Start + 700);

        // Assert
        await Assert.That(startup.ReadyAt).IsEqualTo(Start + 850);
    }

    [Test]
    public async Task OutputThatGoesOnNeverHoldsInputPastTheLimit()
    {
        // Arrange
        var startup = new StartupInput(Start, quietMs: 150, limitMs: 3000);

        // Act
        startup.Output("building...\r\n"u8, Start + 2950);

        // Assert
        await Assert.That(startup.ReadyAt).IsEqualTo(Start + 3000);
    }

    [Test]
    public async Task ASequenceSplitAcrossReadsIsStillSkippedWhole()
    {
        // Arrange
        var startup = new StartupInput(Start);

        // Act
        startup.Output("\e]0;tit"u8, Start + 5);
        startup.Output("le\e"u8, Start + 6);
        startup.Output("\\\e["u8, Start + 7);
        bool afterSequences = startup.SawText;
        startup.Output("?25h\e"u8, Start + 8);
        startup.Output("[Hx"u8, Start + 9);

        // Assert
        await Assert.That(afterSequences).IsFalse();
        await Assert.That(startup.SawText).IsTrue();
    }

    [Test]
    public async Task NonASCIITextCountsAsText()
    {
        // Arrange
        var startup = new StartupInput(Start);

        // Act
        startup.Output("\e[m→ "u8, Start + 5);

        // Assert
        await Assert.That(startup.SawText).IsTrue();
    }
}
