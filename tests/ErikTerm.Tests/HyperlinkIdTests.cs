using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// The <c>id=</c> of an OSC 8 hyperlink is kept for as long as its link is on a row, so its length is limited: a longer
/// one is left out and the link counts as one without an id.
/// </summary>
public class HyperlinkIdTests
{
    private static void Feed(Terminal t, string s) => t.Feed(Encoding.UTF8.GetBytes(s));

    private static string Link(string id, string uri, string text) => $"\e]8;id={id};{uri}\e\\{text}\e]8;;\e\\";

    [Test]
    public async Task AnIdOfTheLongestLengthIsKept()
    {
        // Arrange
        var term = new Terminal(40, 5);
        string id = new('k', Hyperlinks.MaxIdBytes);

        // Act
        Feed(term, Link(id, "https://example.com/", "a"));

        // Assert
        await Assert.That(term.HyperlinkAt(term.ScreenTopLine, 0)?.Key).IsEqualTo(id);
    }

    [Test]
    public async Task ALongerIdIsLeftOut()
    {
        // Arrange
        var term = new Terminal(40, 5);
        string id = new('k', Hyperlinks.MaxIdBytes + 1);

        // Act
        Feed(term, Link(id, "https://example.com/", "a"));
        var link = term.HyperlinkAt(term.ScreenTopLine, 0);

        // Assert: still a link to the same place, without the id.
        await Assert.That(link?.Uri).IsEqualTo("https://example.com/");
        await Assert.That(link!.Key).IsNull();
    }

    [Test]
    public async Task LinksWithDifferentOverlongIdsAndTheSameTargetAreOneLink()
    {
        // Arrange
        var term = new Terminal(40, 5);
        string first = new('a', 1000), second = new('b', 1000);

        // Act
        Feed(term, Link(first, "https://example.com/", "x") + Link(second, "https://example.com/", "y") + Link(first, "https://other.example/", "z"));
        int?[] ids = [.. Enumerable.Range(0, 3).Select(col => term.HyperlinkAt(term.ScreenTopLine, col)?.Id)];

        // Assert: as two links without an id would be: joined by their target, apart from another target.
        await Assert.That(ids[0]).IsNotNull();
        await Assert.That(ids[1]).IsEqualTo(ids[0]);
        await Assert.That(ids[2]).IsNotEqualTo(ids[0]);
    }
}
