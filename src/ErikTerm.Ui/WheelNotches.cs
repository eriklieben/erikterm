namespace ErikTerm.Ui;

/// <summary>
/// Turns wheel deltas into whole notches. A notched wheel sends ±1 per click; a trackpad or a high-resolution wheel
/// sends many small fractions, which add up here until they make a notch, so a swipe isn't one notch per event.
/// Turning the other way starts from zero.
/// </summary>
public struct WheelNotches
{
    private float _carry;

    public int Add(float delta)
    {
        if (delta == 0 || float.IsNaN(delta)) return 0;
        if (MathF.Sign(delta) != MathF.Sign(_carry)) _carry = 0;
        _carry += delta;
        int whole = (int)MathF.Truncate(_carry);
        _carry -= whole;
        return whole;
    }
}
