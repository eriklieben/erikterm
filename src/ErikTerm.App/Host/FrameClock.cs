namespace ErikTerm.App.Host;

/// <summary>
/// When a window may draw its next frame, by the compositor's word instead of a wait for vsync. A window on another
/// workspace, or on a screen that is off, gets no word: it then draws once in <see cref="HiddenMs"/>, and the loop,
/// which also answers `erikterm cli`, goes on. On the main thread only.
/// </summary>
/// <param name="ask">Asks the compositor to call <see cref="Shown"/> when the frame presented next has been on the screen.</param>
/// <param name="wake">Wakes the event loop.</param>
internal sealed class FrameClock(Action ask, Action wake)
{
    public const int HiddenMs = 1000;

    private bool _asked, _wanted;
    private long _presentedAt;

    /// <summary>How long the next frame has to wait for the compositor's word; 0: it may be drawn.</summary>
    public int WaitMs(long now)
    {
        if (!_asked) return 0;
        int wait = (int)Math.Clamp(_presentedAt + HiddenMs - now, 0, HiddenMs);
        _wanted = wait > 0;
        return wait;
    }

    /// <summary>A frame is about to be presented.</summary>
    public void Presenting(long now)
    {
        (_presentedAt, _wanted) = (now, false);
        if (_asked) return; // still no word about the one before
        _asked = true;
        ask();
    }

    public void Shown()
    {
        _asked = false;
        if (!_wanted) return;
        _wanted = false;
        wake();
    }
}
