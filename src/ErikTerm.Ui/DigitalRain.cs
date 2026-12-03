namespace ErikTerm.Ui;

/// <summary>
/// The screensaver's digital rain, as a grid model the window draws: one falling drop per column with a bright head and
/// a fading tail, over characters that now and then change. Plain state and a seeded random source, so it is testable
/// and draws nothing itself.
/// </summary>
public sealed class DigitalRain(int seed)
{
    /// <summary>How often the rain moves on: 20 frames a second is smooth enough and keeps an idle window cheap.</summary>
    public const int FrameMs = 50;

    /// <summary>Half-width katakana and digits: the usual digital-rain look, one terminal cell wide.</summary>
    private static readonly int[] Charset = BuildCharset();

    private readonly Random _rng = new(seed);
    private Drop[] _drops = [];
    private int[] _glyphs = [];

    private struct Drop
    {
        public float Head;  // the row of the bright head (negative: still above the window)
        public float Speed; // rows per second
        public int Length;  // the head plus its tail, in rows
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }

    private static int[] BuildCharset()
    {
        var list = new List<int>();
        for (int cp = 0xFF66; cp <= 0xFF9D; cp++) list.Add(cp);
        for (int cp = '0'; cp <= '9'; cp++) list.Add(cp);
        return [.. list];
    }

    /// <summary>A grid of <paramref name="cols"/> × <paramref name="rows"/>; the drops start above it and fall in. Same size: nothing changes.</summary>
    public void Resize(int cols, int rows)
    {
        cols = Math.Max(0, cols);
        rows = Math.Max(0, rows);
        if (cols == Columns && rows == Rows) return;
        (Columns, Rows) = (cols, rows);
        _drops = new Drop[cols];
        _glyphs = new int[cols * rows];
        for (int i = 0; i < _glyphs.Length; i++) _glyphs[i] = RandomGlyph();
        for (int c = 0; c < cols; c++) _drops[c] = NewDrop();
    }

    private int RandomGlyph() => Charset[_rng.Next(Charset.Length)];

    /// <summary>A drop that starts somewhere above the window, so the columns don't all fall in together.</summary>
    private Drop NewDrop()
    {
        int maxLength = Math.Max(4, Rows * 2 / 3);
        return new Drop
        {
            Head = -1 - _rng.Next(0, Math.Max(1, Rows)),
            Speed = 6 + (float)_rng.NextDouble() * 18,
            Length = _rng.Next(4, maxLength + 1),
        };
    }

    /// <summary>Moves the rain on by <paramref name="ms"/> milliseconds; a drop whose tail left the bottom starts again above.</summary>
    public void Step(float ms)
    {
        if (Columns == 0 || Rows == 0 || ms <= 0) return;
        ms = MathF.Min(ms, 1000); // after a pause (window hidden), don't jump
        for (int c = 0; c < _drops.Length; c++)
        {
            ref var d = ref _drops[c];
            d.Head += d.Speed * ms / 1000f;
            if (d.Head - d.Length >= Rows) d = NewDrop();
        }
        // A few characters change each frame: about one cell in fifty a second.
        int flips = Math.Max(1, (int)(_glyphs.Length * ms / 50_000f));
        for (int i = 0; i < flips; i++) _glyphs[_rng.Next(_glyphs.Length)] = RandomGlyph();
    }

    /// <summary>How bright the cell is: 1 at a drop's head, falling off along its tail, 0 elsewhere.</summary>
    public float Brightness(int col, int row)
    {
        if ((uint)col >= (uint)Columns || (uint)row >= (uint)Rows) return 0;
        var d = _drops[col];
        float behind = d.Head - row; // rows behind the head (the tail is above it)
        if (behind < 0 || behind >= d.Length) return 0;
        if (behind < 1) return 1;
        float t = 1 - behind / d.Length;
        return 0.15f + 0.7f * t * t;
    }

    /// <summary>Whether (col, row) is a drop's head, drawn near white.</summary>
    public bool IsHead(int col, int row)
    {
        if ((uint)col >= (uint)Columns || (uint)row >= (uint)Rows) return false;
        float behind = _drops[col].Head - row;
        return behind is >= 0 and < 1;
    }

    /// <summary>The character at (col, row).</summary>
    public int Glyph(int col, int row) => _glyphs[row * Columns + col];

    /// <summary>The rows a column's drop covers on screen now (first, last inclusive); empty when it is above or below.</summary>
    public (int First, int Last) LitRows(int col)
    {
        var d = _drops[col];
        int last = Math.Min(Rows - 1, (int)MathF.Floor(d.Head));
        int first = Math.Max(0, (int)MathF.Floor(d.Head) - d.Length + 1);
        return (first, last);
    }
}
