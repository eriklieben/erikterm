namespace ErikTerm.Pty;

/// <summary>
/// What goes to a Windows child after its console was resized, so that the key the MSYS2 runtime swallows isn't one the
/// user typed (msys2/msys2-runtime #409, #414). Git for Windows' sh and bash, MSYS2's shells and every other program
/// built on the runtime read the console like this: the read that finds the resize's window-size record raises SIGWINCH,
/// letting go of the input lock meanwhile, and then removes that record with a blocking ReadConsoleInput. The runtime's
/// input thread (it polls every 40 ms) sometimes takes the record in that gap, and then the read waits for the next
/// record instead, whenever it comes, and throws it away: after about one resize in twenty, a split, a zoom or a window
/// resize followed by "claude" ran "laude", even seconds later.
/// <para>
/// While the read waits there the program can't run its SIGWINCH handler, so it doesn't redraw: a shell that took the
/// resize normally rewrites its prompt within milliseconds. So once the resize has settled (<see cref="DelayMs"/>), a
/// child that wrote nothing of its own since then (<see cref="IsChildOutput"/>) and runs on the runtime
/// (<see cref="IsMsysRuntime"/>) gets one <see cref="Byte"/> ahead of anything typed meanwhile: that is the record the
/// waiting read throws away. A child that redrew gets nothing. Typed input waits until this is settled (<see cref="Pty"/>).
/// </para>
/// <para>
/// The byte is NUL because it is the one thing that both reaches the program and does nothing there. ConPTY hands a
/// program that reads in VT mode (as the runtime does) only the text the keys make, so a key with no text, such as a
/// Shift key-up, never becomes a record at all; NUL becomes a Ctrl+Space key record, which the runtime passes on as ^@:
/// readline's set-mark, invisible. The redraw check keeps it from programs where ^@ does something (vim's insert mode),
/// since they redraw too.
/// </para>
/// </summary>
internal static class ResizeNudge
{
    /// <summary>How long after the last resize the check runs: a shell that took the resize has redrawn well before.</summary>
    public const int DelayMs = 150;

    /// <summary>The nudge: NUL, which ConPTY delivers as a Ctrl+Space key record with no character.</summary>
    public const byte Byte = 0;

    /// <summary>
    /// Whether output read after a resize is the child's own, rather than what ConPTY itself writes for a resize: it asks
    /// where the cursor is (CSI 6n) and puts it back (CSI row;col H). Anything else (text, a carriage return, an erase,
    /// other sequences) is the child's. A sequence cut off at the end of the chunk counts as ConPTY's.
    /// </summary>
    public static bool IsChildOutput(ReadOnlySpan<byte> output)
    {
        int i = 0;
        while (i < output.Length)
        {
            if (output[i] != 0x1b) return true;
            if (i + 1 >= output.Length) return false;
            if (output[i + 1] != (byte)'[') return true;
            int j = SkipParameters(output, i + 2);
            if (j >= output.Length) return false;
            if (output[j] is not ((byte)'n' or (byte)'H')) return true;
            i = j + 1;
        }
        return false;
    }

    /// <summary>The index of the first byte at or after <paramref name="start"/> that is not a digit or ';'.</summary>
    private static int SkipParameters(ReadOnlySpan<byte> output, int start)
    {
        int j = start;
        while (j < output.Length && (output[j] is >= (byte)'0' and <= (byte)'9' || output[j] == (byte)';')) j++;
        return j;
    }

    /// <summary>
    /// Whether the program at <paramref name="imagePath"/> runs on the MSYS2 or Cygwin runtime: its DLL sits next to it
    /// (Git's usr\bin\msys-2.0.dll, MSYS2's, Cygwin's bin\cygwin1.dll). <paramref name="fileExists"/> is File.Exists.
    /// </summary>
    public static bool IsMsysRuntime(string? imagePath, Func<string, bool> fileExists)
    {
        int cut = imagePath?.LastIndexOfAny(['\\', '/']) ?? -1;
        if (cut <= 0) return false;
        string dir = imagePath![..(cut + 1)]; // with its separator: a Windows path, also when the tests run elsewhere
        return fileExists(dir + "msys-2.0.dll") || fileExists(dir + "cygwin1.dll");
    }
}
