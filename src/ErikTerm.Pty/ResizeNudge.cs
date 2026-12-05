namespace ErikTerm.Pty;

/// <summary>
/// What goes to a Windows child after its console was resized, so a lost key isn't one the user typed. The MSYS2 runtime
/// (Git for Windows' sh and bash, MSYS2's shells) sometimes drops the first input record that reaches it after a
/// ConPTY resize, even one that comes seconds later: its console input thread can take the window-size record that
/// bash's read was about to remove, and that read then swallows the next record instead (msys2/msys2-runtime #409,
/// #414). A split, a zoom or a window resize followed by "claude" ran "laude".
/// <para>
/// So once the resize has settled (<see cref="DelayMs"/>) the child first gets a Shift key-up per resize, in
/// win32-input-mode (which ConPTY asks the terminal for, and always accepts): no character, so a program that reads
/// it ignores it, and if the runtime swallows one, nothing typed is lost. Typed input waits for it (<see cref="Pty"/>).
/// </para>
/// </summary>
internal static class ResizeNudge
{
    /// <summary>How long after the last resize the nudge goes: after the child has taken the size record.</summary>
    public const int DelayMs = 100;

    /// <summary>The most key-ups sent for one burst of resizes (a window drag resizes many times).</summary>
    public const int MaxPerBurst = 32;

    /// <summary>Shift released: virtual key 16 (VK_SHIFT), scan code 42, no character, key up, no modifiers, repeat 1.</summary>
    public static ReadOnlySpan<byte> ShiftUp => "\e[16;42;0;0;0;1_"u8;

    /// <summary>One <see cref="ShiftUp"/> per resize, at most <see cref="MaxPerBurst"/>; empty for none.</summary>
    public static byte[] For(int resizes)
    {
        int count = Math.Clamp(resizes, 0, MaxPerBurst);
        var bytes = new byte[count * ShiftUp.Length];
        for (int i = 0; i < count; i++) ShiftUp.CopyTo(bytes.AsSpan(i * ShiftUp.Length));
        return bytes;
    }
}
