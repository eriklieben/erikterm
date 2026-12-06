using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// A waiting pane's glow (Ui/AgentGlow.cs): the corner glow round the box and its fades; the edge glow's two-layer
/// profile, entrance wave, breathing and exit; the red box.
/// </summary>
public class AgentGlowTests
{
    [Test]
    public async Task Each_layer_goes_from_full_at_the_edge_to_exactly_zero_with_no_step_at_its_end()
    {
        // Act
        float sheenEnd = AgentGlow.Sheen(1), washEnd = AgentGlow.Spread(1), beyond = AgentGlow.Spread(1.5f), nan = AgentGlow.Spread(float.NaN);
        float sheenLast = AgentGlow.Sheen(0.999f), washLast = AgentGlow.Spread(0.999f);

        // Assert: 1 at the edge, 0 from the end on, the last step far below one 8-bit level.
        await Assert.That(AgentGlow.Sheen(0)).IsEqualTo(1f);
        await Assert.That(AgentGlow.Spread(-0.5f)).IsEqualTo(1f);
        await Assert.That(sheenEnd).IsEqualTo(0f);
        await Assert.That(washEnd).IsEqualTo(0f);
        await Assert.That(beyond).IsEqualTo(0f);
        await Assert.That(nan).IsEqualTo(0f);
        await Assert.That(sheenLast).IsLessThan(1f / 255 / 100);
        await Assert.That(washLast).IsLessThan(1f / 255 / 100);
    }

    [Test]
    public async Task The_profile_is_a_strong_edge_and_a_faint_wash_with_no_knee()
    {
        // Arrange: the summed profile every 0.1% of the resting depth.
        var v = Enumerable.Range(0, 1201).Select(i => AgentGlow.Profile(i / 1000f)).ToArray();

        // Act: the first and second differences.
        var d1 = v.Zip(v.Skip(1), (a, b) => b - a).ToArray();
        var d2 = d1.Zip(d1.Skip(1), (a, b) => b - a).ToArray();
        int signChanges = d2.Zip(d2.Skip(1)).Count(p => p.First * p.Second < 0 && MathF.Abs(p.First - p.Second) > 1e-7f);

        // Assert: about 0.32 at the edge (sheen 0.25 + wash 0.075), the sheen mostly gone by 10% in, the wash still
        // there at a third of the way, 0 at the depth; never rising; its curvature changes sign only where the sheen
        // hands over to the wash and where the wash's tail starts (a sigmoid-like fall, no kink, no plateau).
        await Assert.That(v[0]).IsEqualTo(0.325f).Within(0.001f);
        await Assert.That(v[100]).IsLessThan(0.1f);
        await Assert.That(v[300]).IsGreaterThan(0.03f);
        await Assert.That(v[1000]).IsEqualTo(0f);
        await Assert.That(d1.All(x => x <= 0)).IsTrue();
        await Assert.That(d1.Max(x => -x)).IsLessThan(0.008f); // steepest at the frame: 7 × 0.25 / 0.25 per depth, under 0.008 a step
        await Assert.That(signChanges).IsLessThanOrEqualTo(4);
    }

    [Test]
    public async Task The_corner_falloff_peaks_at_the_centre_and_is_zero_from_the_edge_on()
    {
        // Act
        float centre = AgentGlow.Falloff(0), edge = AgentGlow.Falloff(1), beyond = AgentGlow.Falloff(1.5f), nan = AgentGlow.Falloff(float.NaN);

        // Assert
        await Assert.That(centre).IsEqualTo(1f);
        await Assert.That(edge).IsEqualTo(0f);
        await Assert.That(beyond).IsEqualTo(0f);
        await Assert.That(nan).IsEqualTo(0f);
    }

    [Test]
    public async Task The_corner_falloff_only_ever_falls_and_leaves_no_step_at_the_edge()
    {
        // Arrange
        var values = Enumerable.Range(0, 1001).Select(i => AgentGlow.Falloff(i / 1000f)).ToArray();

        // Act
        bool falls = values.Zip(values.Skip(1)).All(p => p.Second <= p.First);
        float lastStep = values[^2] - values[^1];

        // Assert: monotonic, and the last step before 0 is far below one 8-bit level.
        await Assert.That(falls).IsTrue();
        await Assert.That(lastStep).IsLessThan(1f / 255 / 100);
    }

    [Test]
    public async Task The_corner_glow_is_centred_on_the_box_and_wider_than_tall()
    {
        // Arrange
        var th = new Theme { Scale = 1.5f };
        var surface = new RectF(1296, 0, 134, 60);
        var pane = new RectF(15, 15, 1400, 1040);

        // Act
        var glow = AgentGlow.Place(surface, pane, th);

        // Assert: 220 pt reach at 1.5x is 330 px to each side; 1.3 times less up and down.
        await Assert.That(glow.W).IsEqualTo(660f);
        await Assert.That(glow.H).IsEqualTo(2 * MathF.Round(330 / 1.3f));
        await Assert.That(glow.X + glow.W / 2).IsEqualTo(1363f);
        await Assert.That(glow.Y + glow.H / 2).IsEqualTo(30f);
    }

    [Test]
    public async Task Without_a_box_the_corner_glow_sits_on_the_panes_corner()
    {
        // Arrange
        var th = new Theme();
        var pane = new RectF(10, 10, 480, 300);

        // Act
        var glow = AgentGlow.Place(default, pane, th);

        // Assert
        await Assert.That(glow.X + glow.W / 2).IsEqualTo(490f);
        await Assert.That(glow.Y + glow.H / 2).IsEqualTo(10f);
    }

    [Test]
    public async Task The_corner_texture_is_strongest_in_the_middle_and_empty_at_its_corners()
    {
        // Arrange
        const int w = 64, h = 48;
        var alpha = new byte[w * h];

        // Act
        AgentGlow.FillCorner(alpha, w, h);

        // Assert
        await Assert.That((int)alpha[h / 2 * w + w / 2]).IsGreaterThan(245);
        await Assert.That(alpha[0]).IsEqualTo((byte)0);
        await Assert.That(alpha[(h - 1) * w + w - 1]).IsEqualTo((byte)0);
    }

    [Test]
    public async Task The_corner_glow_fades_in_smoothly_then_breathes_from_the_peak()
    {
        // Arrange: the agent starts waiting at t = 1000.
        var g = new GlowState();

        // Act
        var looks = Steps(ref g, waiting: true, from: 1000, count: 1201, every: 1, wave: false);
        float biggest = looks.Zip(looks.Skip(1)).Max(p => MathF.Abs(p.Second.Sheen - p.First.Sheen));

        // Assert: from 0, a gentle start, half at 400 ms, full at 800 ms with the box's red along the same curve, no
        // spread, then breathing down from the peak with no step; no longer fading after 800 ms.
        await Assert.That(looks[0]).IsEqualTo(new GlowLook(0, 0, 1, 0));
        await Assert.That(looks[10].Sheen).IsLessThan(0.01f);
        await Assert.That(looks[400].Sheen).IsEqualTo(0.5f).Within(0.001f);
        await Assert.That(looks[400].Red).IsEqualTo(0.5f).Within(0.001f);
        await Assert.That(looks[800]).IsEqualTo(new GlowLook(1, 1, 1, 1));
        await Assert.That(looks[1200].Sheen).IsLessThan(0.95f);
        await Assert.That(biggest).IsLessThan(0.003f);
        await Assert.That(looks.All(l => l.Spread > 0.95f)).IsTrue(); // no wave: the spread only breathes
        await Assert.That(g.FadingAt(1000 + 799)).IsTrue();
        await Assert.That(g.FadingAt(1000 + 800)).IsFalse();
    }

    [Test]
    public async Task The_corner_glow_breathes_between_60_and_100_percent()
    {
        // Arrange: in from t = 0.
        var g = new GlowState();
        var looks = Steps(ref g, waiting: true, from: 0, count: 4000, every: 1, wave: false);

        // Act
        var breathing = looks.Skip(800).ToArray();

        // Assert
        await Assert.That(breathing.Max(l => l.Sheen)).IsEqualTo(1f).Within(0.001f);
        await Assert.That(breathing.Min(l => l.Sheen)).IsEqualTo(0.6f).Within(0.001f);
    }

    [Test]
    public async Task A_corner_wait_that_ends_halfway_in_turns_round_from_where_it_is()
    {
        // Arrange: waiting from t = 0, done at t = 400 (halfway in).
        var g = new GlowState();
        var rising = Steps(ref g, waiting: true, from: 0, count: 41, every: 10, wave: false);

        // Act
        var falling = Steps(ref g, waiting: false, from: 410, count: 81, every: 10, wave: false);

        // Assert: no snap where it turns, then down to 0 over the fade, the red with it.
        await Assert.That(falling[0]).IsEqualTo(rising[^1]);
        await Assert.That(falling.Zip(falling.Skip(1)).All(p => p.Second.Sheen <= p.First.Sheen && p.Second.Red <= p.First.Red)).IsTrue();
        await Assert.That(falling[40].Sheen).IsEqualTo(rising[^1].Sheen / 2).Within(0.001f);
        await Assert.That(falling[80]).IsEqualTo(default(GlowLook));
    }

    [Test]
    public async Task The_entrance_spreads_past_rest_and_settles_back_without_undershoot()
    {
        // Arrange: waiting from t = 0, every millisecond.
        var g = new GlowState();

        // Act
        var looks = Steps(ref g, waiting: true, from: 0, count: 1601, every: 1);
        int crest = Array.IndexOf(looks, looks.MaxBy(l => l.Spread));

        // Assert: from nothing, out to 1.5 times the depth and 1.4 times the wash at 700 ms, back to rest at 1.6 s and
        // never below it while settling; the sheen and the red come in on the way.
        await Assert.That(looks[0]).IsEqualTo(new GlowLook(0, 0, 0, 0));
        await Assert.That(crest).IsBetween(AgentGlow.WaveMs - 5, AgentGlow.WaveMs); // ease-out is flat at the crest
        await Assert.That(looks[700].Spread).IsEqualTo(1.5f).Within(0.001f);
        await Assert.That(looks[700].Wash).IsEqualTo(1.4f).Within(0.001f);
        await Assert.That(looks[700].Sheen).IsEqualTo(1f);
        await Assert.That(looks[1600]).IsEqualTo(new GlowLook(1, 1, 1, 1));
        await Assert.That(looks.Skip(700).All(l => l.Spread >= 0.9999f && l.Wash >= 0.9999f)).IsTrue();
        await Assert.That(looks.Take(701).Zip(looks.Skip(1).Take(700)).All(p => p.Second.Spread >= p.First.Spread)).IsTrue();
        await Assert.That(looks.Skip(700).Zip(looks.Skip(701)).All(p => p.Second.Spread <= p.First.Spread + 1e-6f)).IsTrue(); // a float ulp where it hands over
        await Assert.That(g.FadingAt(1599)).IsTrue();
        await Assert.That(g.FadingAt(1600)).IsFalse();
    }

    [Test]
    public async Task The_entrance_goes_into_the_breathing_without_a_kink()
    {
        // Arrange: in from t = 0.
        var g = new GlowState();
        Steps(ref g, waiting: true, from: 0, count: 1400, every: 1);

        // Act: every millisecond across the hand-over at 1.6 s.
        var looks = Steps(ref g, waiting: true, from: 1400, count: 400, every: 1);
        float jump = looks.Zip(looks.Skip(1)).Max(p => MathF.Max(MathF.Abs(p.Second.Spread - p.First.Spread),
            MathF.Max(MathF.Abs(p.Second.Wash - p.First.Wash), MathF.Abs(p.Second.Sheen - p.First.Sheen))));

        // Assert: both sides are flat there, so neighbouring frames differ by next to nothing.
        await Assert.That(jump).IsLessThan(0.0005f);
    }

    [Test]
    public async Task At_rest_it_breathes_mostly_at_the_edge()
    {
        // Act: one breath, from its peak.
        var looks = Enumerable.Range(0, AgentGlow.BreathMs).Select(t => AgentGlow.Breathing(t, AgentGlow.Low)).ToArray();

        // Assert: the sheen from 100% to 60%, the wash only to 70%, the spread a few percent.
        await Assert.That(looks[0]).IsEqualTo(new GlowLook(1, 1, 1, 1));
        await Assert.That(looks.Min(l => l.Sheen)).IsEqualTo(0.6f).Within(0.001f);
        await Assert.That(looks.Min(l => l.Wash)).IsEqualTo(0.7f).Within(0.001f);
        await Assert.That(looks.Min(l => l.Spread)).IsEqualTo(0.96f).Within(0.001f);
    }

    [Test]
    public async Task The_exit_fades_from_the_last_frame_and_draws_back_to_the_edge()
    {
        // Arrange: in, then breathing for a while.
        var g = new GlowState();
        Steps(ref g, waiting: true, from: 0, count: 250, every: 10);
        var before = g.Last;

        // Act: done at t = 2500.
        var looks = Steps(ref g, waiting: false, from: 2500, count: 91, every: 10);

        // Assert: no jump, never rising, the spread drawn in to 60% as it goes, gone after 800 ms.
        await Assert.That(looks[0]).IsEqualTo(before);
        await Assert.That(looks.Zip(looks.Skip(1)).All(p => p.Second.Sheen <= p.First.Sheen && p.Second.Wash <= p.First.Wash && p.Second.Red <= p.First.Red)).IsTrue();
        await Assert.That(looks[79].Spread).IsEqualTo(before.Spread * 0.6f).Within(0.01f);
        await Assert.That(looks[80]).IsEqualTo(default(GlowLook));
        await Assert.That(g.FadingAt(2500 + 800)).IsFalse();
    }

    [Test]
    public async Task A_wait_that_ends_mid_wave_fades_from_where_it_is()
    {
        // Arrange: waiting from t = 0, done at t = 400, mid-wave.
        var g = new GlowState();
        var rising = Steps(ref g, waiting: true, from: 0, count: 41, every: 10);

        // Act
        var falling = Steps(ref g, waiting: false, from: 410, count: 81, every: 10);

        // Assert: the first frame out is the last frame in, then down to nothing.
        await Assert.That(falling[0]).IsEqualTo(rising[^1]);
        await Assert.That(falling[0].Spread).IsGreaterThan(1f);
        await Assert.That(falling.Zip(falling.Skip(1)).All(p => p.Second.Wash <= p.First.Wash)).IsTrue();
        await Assert.That(falling[80]).IsEqualTo(default(GlowLook));
    }

    [Test]
    public async Task Waiting_again_while_it_fades_out_does_not_snap()
    {
        // Arrange: at rest, then done at t = 2500.
        var g = new GlowState();
        Steps(ref g, waiting: true, from: 0, count: 250, every: 10);
        var fading = Steps(ref g, waiting: false, from: 2500, count: 20, every: 10);

        // Act: waiting again 200 ms into the fade.
        var again = Steps(ref g, waiting: true, from: 2700, count: 10, every: 10);

        // Assert: it carries on from what was showing, never dipping on the way back in.
        await Assert.That(MathF.Abs(again[0].Sheen - fading[^1].Sheen)).IsLessThan(0.05f);
        await Assert.That(again[0].Red).IsGreaterThanOrEqualTo(fading[^1].Red - 0.05f);
    }

    [Test]
    public async Task With_animations_off_the_glow_comes_and_goes_at_once()
    {
        // Arrange
        var g = new GlowState();

        // Act
        var on = AgentGlow.Step(ref g, waiting: true, now: 0, animationMs: 0);
        var off = AgentGlow.Step(ref g, waiting: false, now: 16, animationMs: 0);

        // Assert: steady at rest's depth, then nothing.
        await Assert.That(on).IsEqualTo(new GlowLook(AgentGlow.Steady, AgentGlow.Steady, 1, 1));
        await Assert.That(off).IsEqualTo(default(GlowLook));
        await Assert.That(g.FadingAt(16)).IsFalse();
    }

    [Test]
    public async Task The_wash_leans_toward_the_background()
    {
        // Arrange
        var th = Theme.From(new Settings(), ColorSchemes.Erik, 1);

        // Act
        uint wash = AgentGlow.WashColor(th);

        // Assert: between the danger colour and the background, nearer the danger colour.
        await Assert.That(wash).IsNotEqualTo(th.Danger);
        await Assert.That(wash).IsEqualTo(ErikTerm.App.Rendering.Colors.Mix(th.Danger, th.Background, 0.4f));
    }

    [Test]
    public async Task A_waiting_box_with_the_glow_turns_red_and_keeps_its_text_readable()
    {
        // Arrange: the built-in scheme, dark.
        var th = Theme.From(new Settings(), ColorSchemes.Erik, 1);

        // Act
        var plain = AgentCornerBox.Ink(th, AgentState.Waiting, red: 0);
        var red = AgentCornerBox.Ink(th, AgentState.Waiting, red: 1);

        // Assert: a different fill, and text lighter than it.
        await Assert.That(red.Fill).IsNotEqualTo(plain.Fill);
        await Assert.That(Luma(red.Text)).IsGreaterThan(Luma(red.Fill) + 0.3f);
        await Assert.That(Luma(red.Secondary)).IsGreaterThan(Luma(red.Fill) + 0.2f);
    }

    [Test]
    public async Task The_box_fades_back_to_its_own_colours_along_the_way()
    {
        // Arrange
        var th = Theme.From(new Settings(), ColorSchemes.Erik, 1);

        // Act
        var half = AgentCornerBox.Ink(th, AgentState.Working, red: 0.5f);
        var none = AgentCornerBox.Ink(th, AgentState.Working, red: 0);

        // Assert
        await Assert.That(half.Fill).IsNotEqualTo(none.Fill);
        await Assert.That(none.Fill).IsEqualTo(th.TabBackgrounds().Tab);
    }

    /// <summary>Frames of a glow; the edge glow's (with the wave) unless <paramref name="wave"/> is false.</summary>
    private static GlowLook[] Steps(ref GlowState g, bool waiting, long from, int count, int every, bool wave = true)
    {
        var looks = new GlowLook[count];
        for (int i = 0; i < count; i++) looks[i] = AgentGlow.Step(ref g, waiting, from + i * every, animationMs: 160, wave: wave);
        return looks;
    }

    private static float Luma(uint rgb) =>
        (0.2126f * ((rgb >> 16) & 0xFF) + 0.7152f * ((rgb >> 8) & 0xFF) + 0.0722f * (rgb & 0xFF)) / 255f;
}
