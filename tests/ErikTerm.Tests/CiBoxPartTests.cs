using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>The corner box's CI part on a pane (Ui/AgentCornerBox.cs) and where its tabs and rows were drawn (Ui/CiBox.cs).</summary>
public class CiBoxPartTests
{
    private static readonly DateTimeOffset Wall = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task The_collapsed_part_is_kept_until_the_track_changes_or_the_agent_part_comes_or_goes()
    {
        // Arrange
        var a = new AgentPane();
        var t = CiFakes.Make("running", Wall)!;

        // Act
        var first = AgentCornerBox.CiPart(a, t, alone: false);
        var key = a.CiHits.CollapsedKey;
        var again = AgentCornerBox.CiPart(a, t, alone: false);
        var alone = AgentCornerBox.CiPart(a, t, alone: true);
        t.Version++;
        var changed = AgentCornerBox.CiPart(a, t, alone: true);
        var keyAfter = a.CiHits.CollapsedKey;

        // Assert
        await Assert.That(again).IsEqualTo(first);
        await Assert.That(first!.Value.Dim).IsEqualTo("");
        await Assert.That(alone!.Value.Dim).IsEqualTo("#" + t.Pr!.Number); // alone, a running PR names itself
        await Assert.That(changed).IsEqualTo(alone);
        await Assert.That(key).IsEqualTo((t.Version - 1, false, t.Phase));
        await Assert.That(keyAfter).IsEqualTo((t.Version, true, t.Phase));
        await Assert.That(a.CiHits.CollapsedTrack).IsSameReferenceAs(t);
    }

    [Test]
    public async Task Without_an_agent_the_box_appears_with_its_CI_part_and_the_agent_part_stays_hidden()
    {
        // Arrange
        var a = new AgentPane { Ci = CiFakes.Make("passed", Wall) };
        a.CiAppear.Set(1, 0, 0);

        // Act
        float appear = AgentCornerBox.Appear(a, 1000);
        bool agent = AgentCornerBox.AgentShown(a, 1000);
        var shown = AgentCornerBox.CiShown(a);

        // Assert
        await Assert.That(appear).IsEqualTo(1f);
        await Assert.That(agent).IsFalse();
        await Assert.That(shown).IsSameReferenceAs(a.Ci);
    }

    [Test]
    public async Task A_finished_track_shows_no_part_and_the_tab_follows_the_phase_until_one_is_picked()
    {
        // Arrange
        var a = new AgentPane();
        var done = CiFakes.Make("main-passed", Wall)!;
        var open = CiFakes.Make("failed", Wall)!;

        // Act
        int auto = AgentCornerBox.CiTab(a, done);
        CiFollow.Stop(done, 0);
        a.Ci = done;
        var shown = AgentCornerBox.CiShown(a);
        int openTab = AgentCornerBox.CiTab(a, open);
        a.CiTab = 1;
        int picked = AgentCornerBox.CiTab(a, open);

        // Assert
        await Assert.That(auto).IsEqualTo(1);
        await Assert.That(shown).IsNull();
        await Assert.That(openTab).IsEqualTo(0);
        await Assert.That(picked).IsEqualTo(1);
    }

    [Test]
    public async Task A_click_hits_the_tab_or_the_row_drawn_under_it_and_nothing_after_a_clear()
    {
        // Arrange
        var hits = new CiBoxHits { PrTab = new RectF(0, 0, 50, 20), BaseTab = new RectF(50, 0, 50, 20), Count = 2 };
        hits.RowRects[0] = new RectF(0, 30, 100, 18);
        hits.RowRects[1] = new RectF(0, 48, 100, 18);

        // Act
        var tabs = (hits.TabAt(10, 10), hits.TabAt(60, 10), hits.TabAt(10, 25));
        var rows = (hits.RowAt(5, 35), hits.RowAt(5, 50), hits.RowAt(5, 80));
        hits.Clear();
        var cleared = (hits.TabAt(10, 10), hits.RowAt(5, 35));

        // Assert
        await Assert.That(tabs).IsEqualTo((0, 1, -1));
        await Assert.That(rows).IsEqualTo((0, 1, -1));
        await Assert.That(cleared).IsEqualTo((-1, -1));
    }
}
