namespace ErikTerm.Pty;

/// <summary>
/// When input typed into a just-started child may go to it (Windows; see <see cref="Pty"/>). A console program that is
/// still starting can lose what is already waiting in its console: Git for Windows' sh (the MSYS2 runtime) drops or
/// reorders input that arrives in its first moments ("claude" typed into a new pane ran as "laude"), and PowerShell
/// mangles keys that come before PSReadLine is loaded. ConPTY gives no sign of a child starting to read, so the shell's
/// first visible output stands in for it: once the child has printed text (its prompt) and then been quiet for
/// <see cref="QuietMs"/>, it is waiting for input. A child that prints nothing still gets its input after
/// <see cref="LimitMs"/>.
/// <para>
/// ConPTY's own output at start (screen clearing, the window title, mode requests) is escape sequences and controls,
/// not text, so it doesn't count. Not thread-safe: the caller serializes <see cref="Output"/> and <see cref="ReadyAt"/>.
/// </para>
/// </summary>
internal sealed class StartupInput(long startedAt, int quietMs = StartupInput.DefaultQuietMs, int limitMs = StartupInput.DefaultLimitMs)
{
    /// <summary>How long the child must have been quiet after printing text: its startup output is done, the prompt is up.</summary>
    public const int DefaultQuietMs = 150;

    /// <summary>The longest input is held, for a child that never prints (or is slow to start): it never waits for more.</summary>
    public const int DefaultLimitMs = 3000;

    private enum Scan : byte { Ground, Escape, Csi, String, StringEscape }

    private Scan _scan;
    private long _textAt = -1; // when text was first seen; -1 while none
    private long _lastOutputAt;

    public int QuietMs { get; } = quietMs;
    public int LimitMs { get; } = limitMs;

    /// <summary>Whether the child has printed text yet.</summary>
    public bool SawText => _textAt >= 0;

    /// <summary>Notes output the child wrote at <paramref name="now"/> (Environment.TickCount64).</summary>
    public void Output(ReadOnlySpan<byte> data, long now)
    {
        if (data.IsEmpty) return;
        _lastOutputAt = now;
        if (_textAt < 0 && ContainsText(data)) _textAt = now;
    }

    /// <summary>When input may go to the child: quiet after text, or the limit, whichever is first.</summary>
    public long ReadyAt
    {
        get
        {
            long limit = startedAt + LimitMs;
            return _textAt < 0 ? limit : Math.Min(limit, _lastOutputAt + QuietMs);
        }
    }

    public bool IsReady(long now) => now >= ReadyAt;

    /// <summary>
    /// Whether <paramref name="data"/> holds a visible character outside escape sequences (CSI, OSC / DCS / APC / PM /
    /// SOS strings, two-byte escapes). Spaces and controls don't count: a console clearing its screen is not a prompt.
    /// The scan state carries over between calls, so a sequence split across reads is still skipped whole.
    /// </summary>
    private bool ContainsText(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            // ASCII text, or a UTF-8 byte of a non-ASCII character (ESC is below 0x20, so it never counts).
            if (_scan == Scan.Ground && b > 0x20 && b != 0x7f) return true;
            _scan = Next(_scan, b);
        }
        return false;
    }

    /// <summary>The scan state after <paramref name="b"/> in state <paramref name="scan"/>.</summary>
    private static Scan Next(Scan scan, byte b) => scan switch
    {
        Scan.Ground => b == 0x1b ? Scan.Escape : Scan.Ground,
        Scan.Escape => AfterEscape(b),
        Scan.Csi => b switch
        {
            0x1b => Scan.Escape,
            >= 0x40 and <= 0x7e => Scan.Ground,
            _ => Scan.Csi,
        },
        Scan.String => b switch
        {
            0x07 => Scan.Ground,
            0x1b => Scan.StringEscape,
            _ => Scan.String,
        },
        Scan.StringEscape => b == (byte)'\\' ? Scan.Ground : Scan.String,
        _ => scan,
    };

    private static Scan AfterEscape(byte b) => b switch
    {
        (byte)'[' => Scan.Csi,
        (byte)']' or (byte)'P' or (byte)'_' or (byte)'^' or (byte)'X' => Scan.String,
        0x1b => Scan.Escape,
        >= 0x20 and <= 0x2f => Scan.Escape, // intermediate bytes: ESC ( B and the like
        _ => Scan.Ground,                   // the final byte of a two-byte escape
    };
}
