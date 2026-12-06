namespace ErikTerm.Ui;

/// <summary>
/// The starfield screensaver as a model the window draws: stars fly toward the viewer out of the middle of the window.
/// A few of them carry an agent's state color (a finished agent's are blue), so the field shows how the agents are
/// doing. Plain state and a seeded random source, so it is testable and draws nothing itself.
/// </summary>
public sealed class Starfield(int seed, int count = 220)
{
    /// <summary>How fast the stars come closer: depth units a second (depth runs from 1, far, to <see cref="Near"/>).</summary>
    public const float Speed = 0.22f;
    /// <summary>A star this close has passed the viewer and starts again far away.</summary>
    public const float Near = 0.04f;

    /// <summary>What a star stands for: nothing, or an agent's state (the window colors it).</summary>
    public enum Tint : byte { Plain, Working, Done, Idle }

    public struct Star
    {
#pragma warning disable S1104 // held in an array and moved in place every frame, then read per star by the painter
        public float X, Y;   // -1..1, the direction from the middle
        public float Z;      // depth: 1 far … Near close
        public float PrevZ;  // last frame's depth: the streak runs from there
        public Tint Tint;
#pragma warning restore S1104
    }

    private readonly Random _rng = new(seed);
    private readonly Star[] _stars = new Star[count];
    private int _working, _done, _idle;

    public ReadOnlySpan<Star> Stars => _stars;

    /// <summary>Spread the stars over every depth, so the field doesn't start empty.</summary>
    public void Reset()
    {
        for (int i = 0; i < _stars.Length; i++)
        {
            _stars[i] = NewStar();
            _stars[i].Z = _stars[i].PrevZ = Near + (float)_rng.NextDouble() * (1 - Near);
        }
    }

    /// <summary>How many agents there are of each state: new stars take their colors in that proportion (a few each).</summary>
    public void Agents(int working, int done, int idle) => (_working, _done, _idle) = (working, done, idle);

    /// <summary>Moves the stars on by <paramref name="ms"/>; one that passed the viewer or left the window starts again far away.</summary>
    public void Step(float ms, float aspect)
    {
        if (ms <= 0) return;
        float dz = Speed * MathF.Min(ms, 1000) / 1000f;
        for (int i = 0; i < _stars.Length; i++)
        {
            ref var s = ref _stars[i];
            s.PrevZ = s.Z;
            s.Z -= dz;
            var (px, py) = Project(s, aspect);
            if (s.Z <= Near || MathF.Abs(px) > 1 || MathF.Abs(py) > 1) { s = NewStar(); }
        }
    }

    /// <summary>Where a star is on screen: -1..1 on both axes from the middle (outside: off the window).</summary>
    public static (float X, float Y) Project(in Star s, float aspect) => (s.X / s.Z * 0.5f, s.Y / s.Z * 0.5f * aspect);

    /// <summary>How bright a star is: brighter as it comes closer.</summary>
    public static float Brightness(in Star s) => Math.Clamp(1.15f - s.Z, 0.08f, 1f);

    private Star NewStar()
    {
        // Every eighth star can stand for an agent, in proportion to how many there are of each state.
        var tint = Tint.Plain;
        int agents = _working + _done + _idle;
        if (agents > 0 && _rng.Next(8) == 0)
        {
            int pick = _rng.Next(agents);
            if (pick < _done) tint = Tint.Done;
            else if (pick < _done + _working) tint = Tint.Working;
            else tint = Tint.Idle;
        }
        float x = (float)(_rng.NextDouble() * 2 - 1), y = (float)(_rng.NextDouble() * 2 - 1);
        return new Star { X = x, Y = y, Z = 1, PrevZ = 1, Tint = tint };
    }
}
