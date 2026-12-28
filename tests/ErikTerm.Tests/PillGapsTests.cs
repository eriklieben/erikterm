using System.Text;
using ErikTerm.App.Rendering;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>The pills of a status line of several rows: which cells they are, and which rows are drawn less tall.</summary>
public sealed class PillGapsTests
{
    private const string Pill = "\e[0;34m\ue0b6\e[44;37m";
    private const string End = "\e[0;34m\ue0b4\e[0m";

    private static PillGaps.Pill[] Find(string text, int columns = 40)
    {
        var term = new Terminal(columns, 4, 10);
        term.Feed(Encoding.UTF8.GetBytes(text));
        PillGaps.Pill[] pills = [];
        int count = PillGaps.Find(term.GetLine(term.ViewTopLine)!, columns, term.Palette, ref pills);
        return pills[..count];
    }

    [Test]
    [Arguments(Pill + "main" + End, "0-5")]
    [Arguments("a " + Pill + "漢字" + End + " " + Pill + "x" + End, "2-7 9-11")] // wide characters, and two in a row
    [Arguments(Pill + "a\e[34;43m\ue0b0\e[33mb\e[43m\ue0b4c\e[0;33m\ue0b4", "0-6")] // parts of other colours in one pill
    [Arguments(Pill + "main", "")] // no end
    [Arguments("\ue0b6main\ue0b4", "")] // no background between them
    [Arguments("\ue0b6\ue0b4", "")]
    [Arguments("\e[44mmain\e[0m", "")] // an ordinary background
    public async Task A_pill_is_a_background_between_two_half_circles(string text, string expected)
    {
        // Act
        var pills = Find(text);

        // Assert
        await Assert.That(string.Join(' ', pills.Select(p => $"{p.Start}-{p.End}"))).IsEqualTo(expected);
    }

    [Test]
    public async Task All_pills_of_a_row_get_less_tall_when_one_touches_the_next_row()
    {
        // Arrange
        var row = Find(Pill + "a" + End + "  " + Pill + "b" + End);
        var next = Find(Pill + "long" + End);

        // Act
        bool first = PillGaps.Touch(row, [], next);
        var touching = row.ToArray();
        bool again = PillGaps.Touch(row, next, []);
        bool gone = PillGaps.Touch(row, [], []);

        // Assert
        await Assert.That((first, again, gone)).IsEqualTo((true, false, true)); // what has to be drawn anew
        await Assert.That(touching.Select(p => p.Less)).IsEquivalentTo([true, true]);
        await Assert.That(row.Select(p => p.Less)).IsEquivalentTo([false, false]);
    }

    [Test]
    public async Task A_pill_beside_the_one_above_does_not_touch_it()
    {
        // Arrange
        var row = Find(Pill + "a" + End);
        var beside = Find("   " + Pill + "b" + End);

        // Act
        bool changed = PillGaps.Touch(row, beside, []);

        // Assert
        await Assert.That(changed).IsFalse();
    }

    [Test]
    [Arguments(10, 1)]
    [Arguments(33, 2)]
    [Arguments(38, 2)]
    [Arguments(76, 4)]
    public async Task The_gap_grows_with_the_font(int cellHeight, int expected)
    {
        // Act
        int cut = PillGaps.Cut(cellHeight);

        // Assert
        await Assert.That(cut).IsEqualTo(expected);
    }
}
