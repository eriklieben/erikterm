using System.Diagnostics;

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
/// <para>
/// Megabytes can wait here, and parsing them in one call would keep that lock for as long as it takes: seconds, for
/// output that is slow to handle. A caller that can give the lock up in between (the pane's reader) therefore asks for
/// pieces (<see cref="Feed(ReadOnlySpan{byte}, long, bool)"/>): held output is then parsed
/// <see cref="Terminal.SynchronizedOutputPiece"/> bytes at a time, one piece per call of <see cref="ReleasePiece"/>.
/// An update that was given up on has nothing left to keep whole and goes out that way from its first byte. One that
/// ended as it should is still applied in one go when it fits a piece, and otherwise for as long as that takes less
/// than <see cref="Terminal.SynchronizedOutputWholeMs"/> (megabytes of ordinary text and colours: the frames
/// programs really send); only what is left after that follows in pieces, and the window may then show the update
/// partly applied for a moment.
/// </para>
/// </summary>
internal sealed class SynchronizedOutputGate(ISynchronizedOutputTarget target, Func<long>? clockMs = null)
{
    private static ReadOnlySpan<byte> SyncBegin => "\e[?2026h"u8;
    private static ReadOnlySpan<byte> SyncEnd => "\e[?2026l"u8;

    /// <summary>A buffer this large is given back after a release: one runaway update shouldn't keep megabytes for the pane's lifetime.</summary>
    private const int MaxKeptBuffer = 1 << 20;

    private readonly Func<long> _clockMs = clockMs ?? (static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds);

    private byte[] _held = new byte[4096];
    private int _heldCount;
    private long _heldSince;

    // While held output is being released: the bytes from _released on are still to be parsed, as ordinary output.
    private bool _releasing;
    private int _released;

    /// <summary>
    /// Whether output is waiting: for the end of a synchronized update, or to be parsed piece by piece after one.
    /// Safe to read without the lock.
    /// </summary>
    public bool Holds => Volatile.Read(ref _heldCount) > 0;

    /// <summary>Feeds output and parses everything that is due, in this call.</summary>
    public void Feed(ReadOnlySpan<byte> data, long now) => Feed(data, now, inPieces: false);

    /// <summary>
    /// Feeds output. With <paramref name="inPieces"/>, held output that is due is parsed a piece at a time: true when
    /// some is left, and the caller then calls <see cref="ReleasePiece"/> until it returns false, giving up its lock
    /// in between. Without it everything due is parsed in this call.
    /// </summary>
    public bool Feed(ReadOnlySpan<byte> data, long now, bool inPieces)
    {
        if (!_releasing && _heldCount > 0 && now - _heldSince >= Terminal.SynchronizedOutputTimeoutMs) GiveUp();
        if (_releasing)
        {
            if (inPieces)
            {
                // What comes in meanwhile waits its turn behind the pieces, and goes out with them.
                Hold(data, now);
                return ReleasePiece();
            }
            ParseRest();
        }
        while (!data.IsEmpty)
        {
            if (target.SynchronizedOutput)
            {
                if (!FeedUpdate(ref data, now, inPieces, out bool more)) return more;
                continue;
            }
            int begin = data.IndexOf(SyncBegin);
            if (begin < 0)
            {
                target.Parse(data);
                return false;
            }
            int upToBegin = begin + SyncBegin.Length;
            target.Parse(data[..upToBegin]);
            data = data[upToBegin..];
        }
        return false;
    }

    /// <summary>
    /// Output inside an update: held when it brings no end, else the update is applied and <paramref name="data"/> is
    /// what follows its end. False when this read is done, with <paramref name="more"/> as <see cref="Feed(ReadOnlySpan{byte}, long, bool)"/>
    /// returns it.
    /// </summary>
    private bool FeedUpdate(ref ReadOnlySpan<byte> data, long now, bool inPieces, out bool more)
    {
        more = false;
        int end = EndOfUpdate(data);
        if (end < 0)
        {
            Hold(data, now);
            if (_heldCount >= Terminal.SynchronizedOutputMaxHeld) more = ReleaseGivenUp(inPieces);
            return false;
        }
        if (inPieces && _heldCount + end > Terminal.SynchronizedOutputPiece)
        {
            Hold(data[..end], now);
            data = data[end..];
            if (ReleaseWhole()) return true;
            Hold(data, now); // what follows the update waits behind the pieces
            more = true;
            return false;
        }
        ParseHeld();
        target.Parse(data[..end]); // turns the mode off
        data = data[end..];
        return true;
    }

    /// <summary>Gives up on what is held: its first piece now when the caller takes pieces (true when more is left), else all of it.</summary>
    private bool ReleaseGivenUp(bool inPieces)
    {
        GiveUp();
        if (inPieces) return ReleasePiece();
        ParseRest();
        return false;
    }

    /// <summary>
    /// Gives up on held output whose update has taken too long, and parses a piece of it; also the next piece of a
    /// release under way. True when it parsed something: call again (the window does, every time it polls) while
    /// <see cref="Holds"/> says more waits.
    /// </summary>
    public bool ReleaseExpired(long now)
    {
        if (!_releasing)
        {
            if (_heldCount == 0 || now - _heldSince < Terminal.SynchronizedOutputTimeoutMs) return false;
            GiveUp();
        }
        ReleasePiece();
        return true;
    }

    /// <summary>
    /// Parses the next piece of held output that is being released. True when more is left: the caller gives up its
    /// lock and calls again.
    /// </summary>
    public bool ReleasePiece()
    {
        if (!_releasing) return false;
        int from = _released, count = Math.Min(Terminal.SynchronizedOutputPiece, _heldCount - from);
        // Counted as parsed before it is: a piece that fails (a bug the output reached) isn't tried again and again.
        _released = from + count;
        bool last = _released >= _heldCount;
        try { target.Parse(_held.AsSpan(from, count)); }
        finally { if (last) Released(); }
        return !last;
    }

    /// <summary>
    /// Gives up waiting for the end: the mode goes off and everything held is released as ordinary output. A begin
    /// among those bytes turns the mode on again, and what the program sends after the release is then held as a new
    /// update.
    /// </summary>
    private void GiveUp()
    {
        target.SynchronizedOutput = false;
        _releasing = true;
        _released = 0;
    }

    /// <summary>
    /// An update that ended as it should and is larger than a piece: parsed piece after piece without a pause while
    /// that stays quick, so it shows whole. False when it took too long: the rest stays to be released in pieces.
    /// </summary>
    private bool ReleaseWhole()
    {
        _releasing = true;
        _released = 0;
        long start = _clockMs();
        while (ReleasePiece())
            if (_clockMs() - start >= Terminal.SynchronizedOutputWholeMs) return false;
        return true;
    }

    /// <summary>Parses everything still to be released in one call.</summary>
    private void ParseRest()
    {
        byte[] held = _held; // Released may let a large buffer go
        int from = _released, count = _heldCount - from;
        Released();
        target.Parse(held.AsSpan(from, count));
    }

    /// <summary>The release is over: nothing is held.</summary>
    private void Released()
    {
        _releasing = false;
        _released = 0;
        Volatile.Write(ref _heldCount, 0);
        if (_held.Length > MaxKeptBuffer) _held = new byte[4096];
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
        if (data.IsEmpty) return;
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
