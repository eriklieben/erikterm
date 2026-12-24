namespace ErikTerm.Ui;

/// <summary>
/// Scrolling while a drag is held past a pane's top or bottom edge, to select more than fits on the screen. The pointer
/// does not have to move: a line comes at once when it leaves the pane, and more follow at a steady rate for as long as
/// it stays out, faster the further out it is. Lines are counted the way Terminal.ScrollView takes them: positive
/// toward older lines (the pointer is above the pane), negative toward newer ones.
/// </summary>
public struct EdgeScroll
{
    // Lines a second just past the edge, more for each cell height further out, and the most.
    private const float BaseRate = 20, RatePerCell = 12, MaxRate = 150;
    // A loop that stalled (a long frame) doesn't make up for it with a jump of a screen.
    private const int MaxCatchUpMs = 250;

    private int _direction; // +1 above the pane, -1 below it, 0 inside
    private float _rate;    // lines a second
    private long _since;    // lines up to this moment are handed out
    private float _carry;   // the part of a line that was due at _since

    /// <summary>The pointer is held past an edge: lines are due as time passes (<see cref="Due"/>, <see cref="WakeMs"/>).</summary>
    public readonly bool Active => _direction != 0;

    /// <summary>
    /// The pointer moved during the drag: <paramref name="cellsOut"/> cell heights above the pane (negative), below it
    /// (positive), or inside it (0). Returns the lines to scroll now.
    /// </summary>
    public int Move(float cellsOut, long now)
    {
        int direction = -MathF.Sign(cellsOut);
        if (direction == 0)
        {
            Stop();
            return 0;
        }
        float rate = MathF.Min(BaseRate + RatePerCell * MathF.Abs(cellsOut), MaxRate);
        if (direction != _direction)
        {
            (_direction, _rate, _since, _carry) = (direction, rate, now, 0);
            return direction; // leaving the pane scrolls a line straight away
        }
        int due = Due(now); // what the time until now earned, at the old distance
        _rate = rate;
        return due;
    }

    /// <summary>The lines that have become due since the last call; 0 while the pointer is inside the pane.</summary>
    public int Due(long now)
    {
        if (_direction == 0) return 0;
        float lines = _carry + Math.Clamp(now - _since, 0, MaxCatchUpMs) * _rate / 1000;
        int whole = (int)lines;
        _carry = lines - whole;
        _since = now;
        return whole * _direction;
    }

    /// <summary>Milliseconds until the next line is due, for the event loop's sleep; <see cref="int.MaxValue"/> when none will be.</summary>
    public readonly int WakeMs(long now)
    {
        if (_direction == 0) return int.MaxValue;
        long dueAt = _since + (long)MathF.Ceiling((1 - _carry) * 1000 / _rate);
        return (int)Math.Clamp(dueAt - now, 1, MaxCatchUpMs);
    }

    /// <summary>The drag ended, or came back inside.</summary>
    public void Stop() => (_direction, _carry) = (0, 0);
}
