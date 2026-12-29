using ErikTerm.Core;

namespace ErikTerm.Tests;

public class SgrTextTests
{
    [Test]
    [Arguments(false, "48:5:4:25")]
    [Arguments(true, "48:5:256:25")]
    public async Task AMixedColorIsWrittenTheWayTheParserReadsIt(bool textTint, string expected)
    {
        // Arrange
        uint background = textTint ? TermColor.TextTint(25) : TermColor.Tint(4, 25);

        // Act
        string sequence = SgrText.Sequence(TermColor.Default, background, default);

        // Assert
        await Assert.That(sequence).Contains(expected);
    }
}
