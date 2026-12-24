using System.Text;
using ErikTerm.App.Session;
using ErikTerm.App.Windowing;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>Reopen Closed Pane: what a window remembers of its closes (Session/ClosedItems.cs).</summary>
public class ClosedItemsTests
{
    [Test]
    public async Task TheLatestCloseComesBackFirst()
    {
        // Arrange
        var closed = new ClosedItems<string>();
        closed.Remember("first");
        closed.Remember("second");

        // Act
        string? latest = closed.Latest;
        string? one = closed.Take();
        string? two = closed.Take();
        string? none = closed.Take();

        // Assert
        await Assert.That(latest).IsEqualTo("second");
        await Assert.That(one).IsEqualTo("second");
        await Assert.That(two).IsEqualTo("first");
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task AnOlderCloseMakesRoomForANewerOne()
    {
        // Arrange
        var closed = new ClosedItems<string>(capacity: 2);

        // Act
        closed.Remember("a");
        closed.Remember("b");
        closed.Remember("c");
        string?[] taken = [closed.Take(), closed.Take(), closed.Take()];

        // Assert
        await Assert.That(taken).IsEquivalentTo(new string?[] { "c", "b", null }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task NothingClosedMeansNothingToReopen()
    {
        // Act
        var closed = new ClosedItems<string>();

        // Assert
        await Assert.That(closed.Count).IsEqualTo(0);
        await Assert.That(closed.Latest).IsNull();
    }
}

/// <summary>A closed pane's place in its split, and putting a pane back there (LayoutTree.SlotOf / PutBack).</summary>
public class LayoutSlotTests
{
    private sealed record P(string Name);

    private static readonly RectI Bounds = new(0, 0, 1000, 600);

    private static Dictionary<string, RectI> Rects(LayoutTree<P> t)
    {
        var list = new List<(P, RectI)>();
        t.Layout(Bounds, 10, list);
        return list.ToDictionary(x => x.Item1.Name, x => x.Item2);
    }

    /// <summary>a on the left (30%); b above c on the right.</summary>
    private static (LayoutTree<P> Tree, P A, P B, P C) ThreePanes()
    {
        var a = new P("a"); var b = new P("b"); var c = new P("c");
        var t = new LayoutTree<P>(a);
        t.Split(a, b, SplitAxis.Horizontal, ratio: 0.3);
        t.Split(b, c, SplitAxis.Vertical);
        return (t, a, b, c);
    }

    [Test]
    [Arguments("a")] // the first child of the root, next to a split
    [Arguments("b")] // the first child of the inner split
    [Arguments("c")] // its second child
    public async Task APanePutBackGetsThePlaceAndSizeItHad(string name)
    {
        // Arrange
        var (t, a, b, c) = ThreePanes();
        var closing = new[] { a, b, c }.Single(p => p.Name == name);
        var before = Rects(t);
        var slot = t.SlotOf(closing)!.Value;
        t.Remove(closing);

        // Act
        bool put = t.PutBack(slot, new P(name));
        var after = Rects(t);

        // Assert
        await Assert.That(put).IsTrue();
        await Assert.That(after).IsEquivalentTo(before);
        await Assert.That(t.LeafList.Select(p => p.Name)).IsEquivalentTo(["a", "b", "c"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ThePlaceStaysWhileOtherPanesAreSplit()
    {
        // Arrange: b closes, then the pane that took its room is split again
        var (t, _, b, c) = ThreePanes();
        var slot = t.SlotOf(b)!.Value;
        t.Remove(b);
        t.Split(c, new P("d"), SplitAxis.Horizontal);

        // Act
        bool put = t.PutBack(slot, new P("b"));
        var r = Rects(t);

        // Assert: b is above c and d again, at its old height
        await Assert.That(put).IsTrue();
        await Assert.That(r["b"]).IsEqualTo(new RectI(307, 0, 693, 295));
        await Assert.That(r["c"].Y).IsEqualTo(305);
        await Assert.That(r["d"].Y).IsEqualTo(305);
    }

    [Test]
    public async Task ThePlaceIsGoneOnceItsNeighbourClosedToo()
    {
        // Arrange
        var (t, _, b, c) = ThreePanes();
        var slot = t.SlotOf(b)!.Value;
        t.Remove(b);
        t.Remove(c);

        // Act
        bool put = t.PutBack(slot, new P("b"));

        // Assert
        await Assert.That(put).IsFalse();
        await Assert.That(t.LeafList.Select(p => p.Name)).IsEquivalentTo(["a"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ATabsOnlyPaneHasNoPlaceInASplit()
    {
        // Arrange
        var only = new P("a");
        var t = new LayoutTree<P>(only);

        // Act
        var slot = t.SlotOf(only);
        var stranger = t.SlotOf(new P("x"));

        // Assert
        await Assert.That(slot).IsNull();
        await Assert.That(stranger).IsNull();
    }
}

/// <summary>Reopen Closed Pane: its action, key and texts.</summary>
public class ReopenClosedPaneTests
{
    [Test]
    public async Task TheActionIsKnown()
    {
        // Act
        bool parsed = ActionSpec.TryParse("ReopenClosedPane", out var action, out _);

        // Assert
        await Assert.That(parsed).IsTrue();
        await Assert.That(ActionSpec.Known.ContainsKey(action.Name)).IsTrue();
    }

    [Test]
    public async Task MacOsBindsTheBrowsersKeyAndElsewhereCtrlShiftTStaysNewTab()
    {
        // Act
        var mac = DefaultKeys.MacTable.Where(k => k.Action == "ReopenClosedPane").Select(k => k.Chord).ToList();
        var everywhere = DefaultKeys.Table.Where(k => k.Chord == "CTRL+SHIFT+t").Select(k => k.Action).ToList();

        // Assert
        await Assert.That(mac).IsEquivalentTo(["SUPER+SHIFT+t"]);
        await Assert.That(everywhere).IsEquivalentTo(["SpawnTab"]);
    }

    [Test]
    [Arguments("/home/me", "~")]
    [Arguments("/home/me/src/shop", "~/src/shop")]
    [Arguments("/home/meadow", "/home/meadow")] // another folder that only starts the same
    [Arguments("/srv/www", "/srv/www")]
    public async Task TheLabelShowsTheHomeFolderAsATilde(string cwd, string expected)
    {
        // Act
        string shown = ClosedLabel.Folder(cwd, "/home/me");

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
    }

    [Test]
    public async Task AReopenedPanesTextEndsWithItsOwnLine()
    {
        // Act
        string replay = Encoding.UTF8.GetString(SessionScrollback.Replay(["one", "two"], SessionScrollback.ReopenedSeparator));

        // Assert
        await Assert.That(replay).IsEqualTo("one\e[0m\r\ntwo\e[0m\r\n" + SessionScrollback.ReopenedSeparator + "\r\n");
        await Assert.That(replay).DoesNotContain("restored session");
    }

    [Test]
    public async Task ARestoredSessionKeepsItsLine()
    {
        // Act
        string replay = Encoding.UTF8.GetString(SessionScrollback.Replay(["one"]));

        // Assert
        await Assert.That(replay).EndsWith(SessionScrollback.Separator + "\r\n");
    }
}
