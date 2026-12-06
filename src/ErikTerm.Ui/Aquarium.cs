namespace ErikTerm.Ui;

/// <summary>
/// The aquarium screensaver as a grid model the window draws: fish swim across the window, one for each agent in
/// its state's color (working ones swim fast, finished ones rise to the surface and drift there, idle ones dawdle),
/// with a few plain fish, rising bubbles and swaying weed along the bottom. Plain state and a seeded random source,
/// so it is testable and draws nothing itself.
/// </summary>
public sealed class Aquarium(int seed)
{
    /// <summary>What a fish stands for: nothing, or an agent's state (the window colors it).</summary>
    public enum Kind : byte { Plain, Working, Done, Idle }

    public sealed class Fish
    {
#pragma warning disable S1104 // simulation state moved in place every frame by Step and read per cell by the painter
        public float X, Y;        // the fish's left end, in cells
        public float Speed;       // cells a second
        public int Dir;           // +1 swims right, -1 left
        public Kind Kind;
        public int Shape;         // which of the shapes
        public float TargetY;     // the row it is heading for
#pragma warning restore S1104
        public string Text => Dir > 0 ? ShapesRight[Shape] : ShapesLeft[Shape];
    }

#pragma warning disable S1104 // a plain value moved every frame by Step and read per cell by the painter
    public struct Bubble { public float X, Y, Speed; }
#pragma warning restore S1104

    private static readonly string[] ShapesRight = ["><>", "><((°>", ">=>", "><)))°>"];
    private static readonly string[] ShapesLeft = ["<><", "<°))><", "<=<", "<°(((><"];
    private const int PlainFish = 4, MaxBubbles = 24;

    private readonly Random _rng = new(seed);
    private readonly List<Fish> _fish = [];
    private readonly List<Bubble> _bubbles = [];
    private float _sway;

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public IReadOnlyList<Fish> AllFish => _fish;
    public IReadOnlyList<Bubble> Bubbles => _bubbles;

    /// <summary>A tank of <paramref name="cols"/> × <paramref name="rows"/>; the fish keep swimming, put back inside.</summary>
    public void Resize(int cols, int rows)
    {
        if (cols == Columns && rows == Rows) return;
        (Columns, Rows) = (Math.Max(0, cols), Math.Max(0, rows));
        foreach (var f in _fish)
        {
            f.X = Math.Clamp(f.X, -f.Text.Length, Columns);
            f.Y = f.TargetY = Math.Clamp(f.Y, 0, Math.Max(0, Rows - 3));
        }
        _bubbles.Clear();
    }

    /// <summary>
    /// The agents: one fish for each, of its state (fish are kept, their kind changed, so they don't jump about),
    /// plus the plain ones.
    /// </summary>
    public void Agents(int working, int done, int idle)
    {
        var want = new List<Kind>();
        want.AddRange(Enumerable.Repeat(Kind.Working, working));
        want.AddRange(Enumerable.Repeat(Kind.Done, done));
        want.AddRange(Enumerable.Repeat(Kind.Idle, idle));
        want.AddRange(Enumerable.Repeat(Kind.Plain, PlainFish));
        while (_fish.Count > want.Count) _fish.RemoveAt(_fish.Count - 1);
        while (_fish.Count < want.Count) _fish.Add(NewFish());
        // The agents' fish first, in a stable order: the same fish stays the same agent as long as the counts hold.
        for (int i = 0; i < want.Count; i++)
        {
            var f = _fish[i];
            if (f.Kind == want[i]) continue;
            f.Kind = want[i];
            f.Speed = SpeedOf(f.Kind);
            f.TargetY = TargetRow(f.Kind);
        }
    }

    /// <summary>Swims everything on by <paramref name="ms"/>.</summary>
    public void Step(float ms)
    {
        if (Columns == 0 || Rows == 0 || ms <= 0) return;
        float t = MathF.Min(ms, 1000) / 1000f;
        _sway += t;
        foreach (var f in _fish) Swim(f, t);
        StepBubbles(t);
    }

    /// <summary>Moves one fish on by <paramref name="t"/> seconds, turning it when it has left the window.</summary>
    private void Swim(Fish f, float t)
    {
        f.X += f.Dir * f.Speed * t;
        // Toward its row, gently; a finished agent's fish keeps to the surface.
        float dy = f.TargetY - f.Y;
        f.Y += Math.Sign(dy) * MathF.Min(MathF.Abs(dy), 1.5f * t);
        if (f.Dir > 0 && f.X > Columns || f.Dir < 0 && f.X < -f.Text.Length) Turn(f);
        else if (f.Kind != Kind.Done && _rng.NextDouble() < 0.15 * t) f.TargetY = TargetRow(f.Kind);
    }

    /// <summary>Raises the bubbles by <paramref name="t"/> seconds, drops the ones at the top and maybe adds one.</summary>
    private void StepBubbles(float t)
    {
        for (int i = _bubbles.Count - 1; i >= 0; i--)
        {
            var b = _bubbles[i];
            b.Y -= b.Speed * t;
            if (b.Y < 0) _bubbles.RemoveAt(i);
            else _bubbles[i] = b;
        }
        if (_bubbles.Count < MaxBubbles && _rng.NextDouble() < 3 * t)
            _bubbles.Add(new Bubble { X = _rng.Next(Columns), Y = Rows - 2, Speed = 2 + (float)_rng.NextDouble() * 3 });
    }

    /// <summary>The weed's character in column <paramref name="col"/> at height <paramref name="level"/>: it sways every second.</summary>
    public char Weed(int col, int level) => ((col + level + (int)_sway) & 1) == 0 ? '(' : ')';

    /// <summary>Whether column <paramref name="col"/> grows weed, and how high (0: none).</summary>
    public static int WeedHeight(int col) => ((col * 7 + 3) % 11) switch { 0 => 3, 1 or 5 => 2, 8 => 1, _ => 0 };

    private Fish NewFish()
    {
        var f = new Fish { Dir = _rng.Next(2) == 0 ? 1 : -1, Shape = _rng.Next(ShapesRight.Length), Kind = Kind.Plain };
        f.Speed = SpeedOf(f.Kind);
        f.X = _rng.Next(Math.Max(1, Columns));
        f.Y = f.TargetY = TargetRow(f.Kind);
        return f;
    }

    /// <summary>Off one side: back the other way, on a new row.</summary>
    private void Turn(Fish f)
    {
        f.Dir = -f.Dir;
        f.TargetY = TargetRow(f.Kind);
    }

    private static float SpeedOf(Kind k) => k switch { Kind.Working => 9, Kind.Done => 2, Kind.Idle => 2.5f, _ => 4 };

    /// <summary>The row a fish heads for: a finished agent's at the surface, the others anywhere above the weed.</summary>
    private float TargetRow(Kind k) => k == Kind.Done ? 1 : 2 + _rng.Next(Math.Max(1, Rows - 6));
}
