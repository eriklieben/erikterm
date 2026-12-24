namespace ErikTerm.Core;

/// <summary>What <see cref="SynchronizedOutputGate"/> needs from the terminal it feeds.</summary>
internal interface ISynchronizedOutputTarget
{
    /// <summary>DEC mode 2026, as the parsed output left it; the gate turns it off when it gives up waiting.</summary>
    bool SynchronizedOutput { get; set; }

    /// <summary>Parses output (the parser and the screen update).</summary>
    void Parse(ReadOnlySpan<byte> data);
}

/// <summary>
/// Synchronized output (DEC mode 2026). Between the begin and end sequences the program's bytes are held back, not
/// parsed, so the grid always shows the last complete update: every pane can be drawn at any moment, focused or not.
/// A program that never ends its update is released after <see cref="Terminal.SynchronizedOutputTimeoutMs"/> or when
/// <see cref="Terminal.SynchronizedOutputMaxHeld"/> bytes wait. Called once per chunk of output, not per byte.
/// <para>
/// The cost of a byte doesn't depend on what came before it: a byte is looked at once for a begin or an end, copied at
/// most once (into the held bytes, when its read brings no end) and parsed once. A release parses what is held
/// straight through, whatever it contains: holding part of it again would copy megabytes for every read of a
/// program that keeps beginning updates and never ends one, under the lock the window draws with.
/// </para>
/// </summary>
internal sealed class SynchronizedOutputGate(ISynchronizedOutputTarget target)
{
    private static ReadOnlySpan<byte> SyncBegin => "\e[?2026h"u8;
    private static ReadOnlySpan<byte> SyncEnd => "\e[?2026l"u8;

    /// <summary>A buffer this large is given back after a release: one runaway update shouldn't keep megabytes for the pane's lifetime.</summary>
    private const int MaxKeptBuffer = 1 << 20;

    private byte[] _held = new byte[4096];
    private int _heldCount;
    private long _heldSince;

    /// <summary>Whether output is waiting for the end of a synchronized update. Safe to read without the lock.</summary>
    public bool Holds => Volatile.Read(ref _heldCount) > 0;

    public void Feed(ReadOnlySpan<byte> data, long now)
    {
        ReleaseExpired(now);
        while (!data.IsEmpty)
        {
            if (target.SynchronizedOutput)
            {
                int end = EndOfUpdate(data);
                if (end < 0)
                {
                    Hold(data, now);
                    if (_heldCount >= Terminal.SynchronizedOutputMaxHeld) Release();
                    return;
                }
                ParseHeld();
                target.Parse(data[..end]); // turns the mode off
                data = data[end..];
                continue;
            }
            int begin = data.IndexOf(SyncBegin);
            if (begin < 0)
            {
                target.Parse(data);
                return;
            }
            int upToBegin = begin + SyncBegin.Length;
            target.Parse(data[..upToBegin]);
            data = data[upToBegin..];
        }
    }

    /// <summary>Parses held output whose update has taken too long. True when it did.</summary>
    public bool ReleaseExpired(long now)
    {
        if (_heldCount == 0 || now - _heldSince < Terminal.SynchronizedOutputTimeoutMs) return false;
        Release();
        return true;
    }

    /// <summary>
    /// Gives up waiting for the end: the mode goes off and everything held is parsed as ordinary output. A begin
    /// among those bytes turns the mode on again, and what the program sends next is then held as a new update.
    /// </summary>
    private void Release()
    {
        target.SynchronizedOutput = false;
        ParseHeld();
    }

    /// <summary>
    /// Where the update ends in <paramref name="data"/> (the index after its end sequence), or -1 when these bytes don't
    /// end it. The end sequence may have started in the bytes already held: only its last bytes are in this read.
    /// </summary>
    private int EndOfUpdate(ReadOnlySpan<byte> data)
    {
        int tail = Math.Min(_heldCount, SyncEnd.Length - 1);
        if (tail > 0)
        {
            int head = Math.Min(data.Length, SyncEnd.Length - 1);
            Span<byte> joined = stackalloc byte[2 * (SyncEnd.Length - 1)];
            _held.AsSpan(_heldCount - tail, tail).CopyTo(joined);
            data[..head].CopyTo(joined[tail..]);
            int split = joined[..(tail + head)].IndexOf(SyncEnd);
            if (split >= 0) return split + SyncEnd.Length - tail;
        }
        int end = data.IndexOf(SyncEnd);
        return end < 0 ? -1 : end + SyncEnd.Length;
    }

    private void Hold(ReadOnlySpan<byte> data, long now)
    {
        if (_heldCount == 0) _heldSince = now;
        int needed = _heldCount + data.Length;
        if (needed > _held.Length) Array.Resize(ref _held, Math.Max(needed, _held.Length * 2));
        data.CopyTo(_held.AsSpan(_heldCount));
        Volatile.Write(ref _heldCount, needed);
    }

    /// <summary>Parses the held bytes where they are, and holds nothing.</summary>
    private void ParseHeld()
    {
        if (_heldCount == 0) return;
        int count = _heldCount;
        Volatile.Write(ref _heldCount, 0);
        target.Parse(_held.AsSpan(0, count));
        if (_held.Length > MaxKeptBuffer) _held = new byte[4096];
    }
}
