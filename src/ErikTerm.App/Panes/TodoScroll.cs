using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>
/// How far a to-do list that is longer than its pane is scrolled. The list starts with its finished steps folded into
/// one line; scrolling up past that line unfolds them, and back at the end they fold again. The renderer tells it the
/// sizes on every frame (<see cref="Layout"/>), so a list or a pane that changes never leaves it past the end. Main thread.
/// </summary>
internal sealed class TodoScroll
{
    private Tween _offset = new(0);
    /// <summary>What folding saves, how far the list can go as it is now, and with every step.</summary>
    private float _saved, _max, _maxUnfolded;
    private bool _moved;

    /// <summary>The user scrolled up to the finished steps: they are all there.</summary>
    public bool Unfolded { get; private set; }
    /// <summary>How much a page is: what the pane shows of the list.</summary>
    public float Page { get; private set; }
    /// <summary>How much an arrow key is: a line of text.</summary>
    public float Row { get; set; }
    /// <summary>The list doesn't fit.</summary>
    public bool Needed => _max > 0;

    public float Offset(long now) => _offset.Value(now);
    public bool IsAnimating(long now) => _offset.IsAnimating(now);

    /// <summary>The list's height with every step and with the finished ones folded, and the height there is.</summary>
    /// <returns>True when the finished steps folded or unfolded: the rows then have other places at once, and what is in view stays there.</returns>
    public bool Layout(float all, float folded, float room, long now)
    {
        Page = room;
        _saved = all - folded;
        _maxUnfolded = MathF.Max(0, all - room);
        _max = Unfolded ? _maxUnfolded : MathF.Max(0, folded - room);
        bool moved = _moved, folds = Unfolded && !IsAnimating(now) && _offset.Target >= _max - 0.5f;
        if (folds)
        {
            Unfolded = false;
            _max = MathF.Max(0, folded - room);
            _offset.Snap(_max); // the end of the list stays where it is
        }
        if (_offset.Target > _max) _offset.Snap(_max);
        _moved = false;
        return moved || folds;
    }

    /// <summary>Scrolls <paramref name="delta"/> pixels, down when positive.</summary>
    /// <returns>True when it moves, false when the list ends there.</returns>
    public bool By(float delta, long now, float ms)
    {
        if (delta < 0 && !Unfolded && _saved > 0 && _offset.Target + delta < 0)
        {
            Unfolded = _moved = true;
            _max = _maxUnfolded;
            _offset.Snap(MathF.Min(_max, _offset.Value(now) + _saved));
        }
        float to = Math.Clamp(_offset.Target + delta, 0, _max);
        if (MathF.Abs(to - _offset.Target) < 0.01f) return false;
        _offset.Set(to, now, ms);
        return true;
    }
}
