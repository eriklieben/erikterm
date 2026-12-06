using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>agent_waiting_glow = "edge" (Ui/AgentEdgeGlow.cs): the fall, what a pane owns, the 9-slice, the setting.</summary>
public class AgentEdgeGlowTests
{
    [Test]
    public async Task A_single_pane_owns_the_padding_to_the_windows_edges()
    {
        // Arrange
        var area = new PaneArea(new RectF(15, 15, 1400, 1040), new RectF(0, 0, 1430, 1070), Gap: 13);

        // Act
        var outer = AgentEdgeGlow.Outer(area.Content, in area);

        // Assert
        await Assert.That(outer).IsEqualTo(new RectF(0, 0, 1430, 1070));
    }

    [Test]
    public async Task Split_panes_each_own_half_the_gap_and_meet_on_the_divider()
    {
        // Arrange: two panes side by side, 14 px apart.
        var area = new PaneArea(new RectF(15, 15, 1400, 1040), new RectF(0, 0, 1430, 1070), Gap: 14);
        var left = new RectF(15, 15, 693, 1040);
        var right = new RectF(722, 15, 693, 1040);

        // Act
        var l = AgentEdgeGlow.Outer(left, in area);
        var r = AgentEdgeGlow.Outer(right, in area);

        // Assert: up to the window on the outside, to the gap's middle between them, no overlap.
        await Assert.That(l).IsEqualTo(new RectF(0, 0, 715, 1070));
        await Assert.That(r).IsEqualTo(new RectF(715, 0, 715, 1070));
    }

    [Test]
    public async Task Under_a_bar_the_edge_glow_still_starts_at_the_windows_top()
    {
        // Arrange: a 40 px notification bar (its room taken off the top of the content) and 15 px of padding; the box
        // hangs from the bar's bottom, 15 px above the panes.
        var content = new RectF(15, 55, 1400, 1000);
        var area = PaneArea.Around(content, (15, 15, 15, 15), barBottom: 40, gap: 14, bars: (40, 0));

        // Act
        var glow = AgentEdgeGlow.Outer(content, in area, behindBars: true);
        var box = AgentEdgeGlow.Outer(content, in area);

        // Assert: the glow from the window's content top, behind the bar; what the box and the corner glow keep to
        // still ends at the bar.
        await Assert.That(glow).IsEqualTo(new RectF(0, 0, 1430, 1070));
        await Assert.That(box.Y).IsEqualTo(40f);
    }

    [Test]
    public async Task Under_a_bottom_bar_the_edge_glow_still_reaches_the_windows_bottom()
    {
        // Arrange: a 40 px bar below the panes.
        var content = new RectF(15, 15, 1400, 1000);
        var area = PaneArea.Around(content, (15, 15, 15, 15), barBottom: null, gap: 14, bars: (0, 40));

        // Act
        var glow = AgentEdgeGlow.Outer(content, in area, behindBars: true);

        // Assert
        await Assert.That(glow.Bottom).IsEqualTo(1070f);
        await Assert.That(area.Outer.Bottom).IsEqualTo(1030f);
    }

    [Test]
    public async Task Without_the_bars_given_the_edge_glow_keeps_to_the_outer_area()
    {
        // Arrange
        var area = new PaneArea(new RectF(15, 15, 1400, 1040), new RectF(0, 0, 1430, 1070), Gap: 13);

        // Act
        var glow = AgentEdgeGlow.Outer(area.Content, in area, behindBars: true);

        // Assert
        await Assert.That(glow).IsEqualTo(area.Outer);
    }

    [Test]
    public async Task The_pieces_tile_the_band_round_an_empty_middle()
    {
        // Arrange
        var outer = new RectF(0, 0, 400, 300);
        var pieces = new EdgeGlowPiece[AgentEdgeGlow.PieceCount];

        // Act
        int n = AgentEdgeGlow.Pieces(outer, 40, pieces);

        // Assert: four 40 px corner tiles, four strips, nothing overlapping, the middle (320 × 220) left out.
        await Assert.That(n).IsEqualTo(8);
        await Assert.That(pieces.Count(p => p.Kind == EdgeGlowKind.Corner && p.At.W == 40 && p.At.H == 40)).IsEqualTo(4);
        await Assert.That(Overlaps(pieces)).IsFalse();
        await Assert.That(Area(pieces)).IsEqualTo(400f * 300 - 320 * 220);
    }

    [Test]
    public async Task Each_piece_is_strongest_on_its_outer_side()
    {
        // Arrange
        var pieces = new EdgeGlowPiece[AgentEdgeGlow.PieceCount];
        AgentEdgeGlow.Pieces(new RectF(0, 0, 400, 300), 40, pieces);

        // Act
        var top = AgentEdgeGlow.Uv(pieces[1], 40);
        var right = AgentEdgeGlow.Uv(pieces[4], 40);
        var topLeft = AgentEdgeGlow.Uv(pieces[0], 40);

        // Assert: the texture rises from where the glow ends (texel 0) outwards, so the top strip runs bottom to top,
        // the right one left to right, the top-left corner from its bottom-right.
        await Assert.That(top.V0).IsGreaterThan(top.V1);
        await Assert.That(right.U0).IsLessThan(right.U1);
        await Assert.That(topLeft.U0).IsGreaterThan(topLeft.U1);
        await Assert.That(topLeft.V0).IsGreaterThan(topLeft.V1);
    }

    [Test]
    public async Task The_depth_is_about_a_third_of_the_panes_smaller_side_plus_the_padding()
    {
        // Arrange: a 1400 × 1040 pane with 15 px of padding round it.
        var pane = new RectF(15, 15, 1400, 1040);
        var outer = new RectF(0, 0, 1430, 1070);

        // Act
        int d = AgentEdgeGlow.DepthFor(pane, outer);

        // Assert: 0.3 × 1040 + 15 = 327, in steps of 8.
        await Assert.That(d).IsEqualTo(328);
    }

    [Test]
    public async Task The_strips_and_the_corner_tiles_meet_without_a_step()
    {
        // Arrange: depth 40; the texture is 104 × 104.
        const int d = 40, w = d + AgentEdgeGlow.Tile;
        var alpha = new byte[w * w];

        // Act
        AgentEdgeGlow.FillWash(alpha, w, w);

        // Assert: both edge blocks hold the same fall, all along them, within the dither; the tile is full past the
        // depth and all but nothing where the layer ends.
        for (int k = 0; k < d; k++)
            for (int t = 0; t < AgentEdgeGlow.Tile; t += 9)
                await Assert.That(Math.Abs(alpha[k * w + d + t] - alpha[(d + t) * w + k])).IsLessThanOrEqualTo((int)AgentGlow.WashDither);
        await Assert.That(alpha[(d - 1) * w + d - 1]).IsEqualTo((byte)255);
        await Assert.That((int)alpha[0]).IsLessThanOrEqualTo(1);
        await Assert.That((int)alpha[(d - 1) * w + d]).IsGreaterThan(230);
    }

    [Test]
    public async Task The_sheen_falls_faster_than_the_wash()
    {
        // Arrange: both textures at depth 100 (the sheen's is drawn at its own, narrow width), read half-way in.
        const int d = 100, w = d + AgentEdgeGlow.Tile;
        var sheen = new byte[w * w];
        var wash = new byte[w * w];

        // Act
        AgentEdgeGlow.FillSheen(sheen, w, w);
        AgentEdgeGlow.FillWash(wash, w, w);

        // Assert: row k of the top block holds the fall (k + 0.5)/d from where the layer ends; half-way, the sheen's
        // steeper gaussian is well below the wash's long one.
        await Assert.That((int)sheen[49 * w + d + 10]).IsLessThan(wash[49 * w + d + 10] - 30);
    }

    [Test]
    public async Task The_edge_glow_breathes_deeper_at_the_edge()
    {
        // Arrange: waiting from t = 0 with the edge glow's low point.
        var g = new GlowState();
        var looks = Enumerable.Range(0, 600).Select(i => AgentGlow.Step(ref g, true, i * 10, 160, AgentEdgeGlow.Low, wave: true)).ToArray();

        // Act
        var breathing = looks.Skip(170).ToArray();

        // Assert: the sheen down to 40% at the bottom of a breath, the wash only to 70%.
        await Assert.That(breathing.Max(l => l.Sheen)).IsEqualTo(1f).Within(0.001f);
        await Assert.That(breathing.Min(l => l.Sheen)).IsEqualTo(AgentEdgeGlow.Low).Within(0.01f);
        await Assert.That(breathing.Min(l => l.Wash)).IsEqualTo(AgentGlow.WashLow).Within(0.01f);
    }

    [Test]
    [Arguments("", AgentWaitingGlow.Corner)]
    [Arguments("agent_waiting_glow = \"edge\"", AgentWaitingGlow.Edge)]
    [Arguments("agent_waiting_glow = \"corner\"", AgentWaitingGlow.Corner)]
    public async Task The_glow_style_is_a_setting(string toml, AgentWaitingGlow expected)
    {
        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.AgentWaitingGlow).IsEqualTo(expected);
        await Assert.That(r.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task An_unknown_glow_style_is_reported()
    {
        // Act
        var r = SettingsLoader.Parse("agent_waiting_glow = \"line\"", "cfg.toml");

        // Assert
        await Assert.That(r.Settings.AgentWaitingGlow).IsEqualTo(AgentWaitingGlow.Corner);
        await Assert.That(r.Diagnostics.Single()).Contains("expected \"corner\" or \"edge\"");
    }

    private static float Area(EdgeGlowPiece[] pieces) => pieces.Sum(p => p.At.W * p.At.H);

    private static bool Overlaps(EdgeGlowPiece[] pieces)
    {
        for (int i = 0; i < pieces.Length; i++)
            for (int j = i + 1; j < pieces.Length; j++)
            {
                RectF a = pieces[i].At, b = pieces[j].At;
                if (a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom) return true;
            }
        return false;
    }
}
