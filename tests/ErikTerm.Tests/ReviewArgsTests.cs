using ErikTerm.App.Compare;

namespace ErikTerm.Tests;

/// <summary><c>erikterm review</c>'s arguments (Compare/ReviewTool.cs): the base, picking one, and an agent's turn.</summary>
public class ReviewArgsTests
{
    [Test]
    public async Task The_base_comes_as_a_separate_argument_or_after_an_equals_sign()
    {
        // Act
        var separate = ReviewTool.Parse(["--base", "develop"], out string? unknown1);
        var joined = ReviewTool.Parse(["--base=release/2"], out string? unknown2);
        var none = ReviewTool.Parse([], out _);

        // Assert
        await Assert.That(separate).IsEqualTo(new ReviewTool.ReviewArgs("develop", false, null, null));
        await Assert.That(joined).IsEqualTo(new ReviewTool.ReviewArgs("release/2", false, null, null));
        await Assert.That(none).IsEqualTo(new ReviewTool.ReviewArgs(null, false, null, null));
        await Assert.That(unknown1 ?? unknown2).IsNull();
    }

    [Test]
    public async Task A_turn_takes_its_tree_and_label_and_pick_base_stands_alone()
    {
        // Act
        var parsed = ReviewTool.Parse(["--turn", "4b825dc", "--turn-label", "  before the fix ", "--pick-base"], out _);

        // Assert
        await Assert.That(parsed).IsEqualTo(new ReviewTool.ReviewArgs(null, true, "4b825dc", "  before the fix "));
    }

    [Test]
    [Arguments("--verbose")]
    [Arguments("--base")]
    [Arguments("--turn")]
    public async Task An_unknown_argument_or_one_missing_its_value_is_named(string arg)
    {
        // Act
        var parsed = ReviewTool.Parse(["--pick-base", arg], out string? unknown);

        // Assert
        await Assert.That(parsed).IsNull();
        await Assert.That(unknown).IsEqualTo(arg);
    }

    [Test]
    public async Task A_turn_is_labelled_by_its_start_unless_a_label_is_given()
    {
        // Act
        var none = ReviewTool.TurnOf(null, "ignored");
        var unlabelled = ReviewTool.TurnOf("4b825dc", "   ");
        var labelled = ReviewTool.TurnOf("4b825dc", "  before the fix ");

        // Assert
        await Assert.That(none).IsNull();
        await Assert.That(unlabelled).IsEqualTo(new ReviewTurn("4b825dc", "the turn's start"));
        await Assert.That(labelled).IsEqualTo(new ReviewTurn("4b825dc", "before the fix"));
    }
}
