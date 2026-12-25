namespace ErikTerm.Core;

/// <summary>Fixed-capacity ring of rows that scrolled off the top. Index 0 is the oldest line.</summary>
public sealed class Scrollback
{
    private Row[] _ring;
    private int _start;

    public Scrollback(int capacity) => _ring = new Row[Math.Max(0, capacity)];

    public int Capacity => _ring.Length;
    public int Count { get; private set; }

    /// <summary>Lines ever dropped off the top (evicted or cleared). Monotonic: lets callers number lines stably.</summary>
    public long Dropped { get; private set; }

    /// <summary>
    /// How many of the newest rows haven't been looked at by <see cref="Terminal.CompactScrollback"/> yet (they may still
    /// hold full-width cell arrays). Written under the terminal's lock; other threads may read it as a hint.
    /// </summary>
    public int Uncompacted => _uncompacted;
    private int _uncompacted;

    /// <summary>Packed rows were read and should be packed again by the next compaction. A hint for other threads.</summary>
    public bool HasRowsToRepack => _hasUnpackedRows || _repackNext < _repackEnd;
    private bool _hasUnpackedRows;

    // Lines read (so unpacked) since the last compaction, then the lines a repack pass still has to look at. Absolute
    // line numbers, so lines evicted meanwhile simply fall off the front. Only these rows can have been unpacked, so a
    // read doesn't cost a walk over the whole history.
    private long _readFrom = long.MaxValue, _readTo = long.MinValue;
    private long _repackNext, _repackEnd;
    private bool _repackIsLarge;

    /// <summary>A pass over at least this many lines is a whole search or copy; below that it's what is on screen, unpacked again by every redraw.</summary>
    private const long LargeRepackRows = 2048;

    /// <summary>Starts a pass over the lines read since the last one (joining a pass still under way).</summary>
    public void RepackAfterReads()
    {
        if (!_hasUnpackedRows) return;
        _hasUnpackedRows = false;
        long from = _readFrom, to = _readTo;
        _readFrom = long.MaxValue;
        _readTo = long.MinValue;
        if (_repackNext < _repackEnd)
        {
            from = Math.Min(from, _repackNext);
            to = Math.Max(to, _repackEnd);
        }
        _repackNext = Math.Max(from, Dropped);
        _repackEnd = Math.Min(to, Dropped + Count);
        _repackIsLarge = _repackEnd - _repackNext >= LargeRepackRows;
    }

    /// <summary>
    /// The next row <see cref="Terminal.CompactScrollback"/> should look at, or null when there is none: rows read since
    /// the last compaction first, then the rows not yet looked at. <paramref name="repacked"/> says the row came from a
    /// repack pass too small to matter for what the process holds on to.
    /// </summary>
    public Row? NextToCompact(out bool repacked)
    {
        long first = Dropped;
        _repackNext = Math.Max(_repackNext, first);
        _repackEnd = Math.Min(_repackEnd, first + Count);
        while (_repackNext < _repackEnd)
        {
            int run = BlankRunAt(_repackNext);
            if (run >= 0) { _repackNext = _blankRuns[run].To; continue; } // never written: nothing to pack
            repacked = !_repackIsLarge;
            return _ring[Slot(_repackNext++)];
        }
        repacked = false;
        if (_uncompacted == 0) return null;
        long line = first + Count - _uncompacted;
        int unwritten = BlankRunAt(line);
        if (unwritten >= 0)
        {
            ReleaseUnwritten(line, Math.Min(_blankRuns[unwritten].To, line + MaxReleasedAtOnce));
            return null; // the caller sees rows remain and comes back
        }
        _uncompacted--;
        return _ring[Slot(line)];
    }

    private Row Unpacked(Row row, int index)
    {
        if (row.IsPacked)
        {
            row.Unpack();
            CompactAgain(Dropped + index);
        }
        return row;
    }

    /// <summary>The row at <paramref name="line"/> holds whole cells again: the next compaction looks at it.</summary>
    private void CompactAgain(long line)
    {
        _hasUnpackedRows = true;
        _readFrom = Math.Min(_readFrom, line);
        _readTo = Math.Max(_readTo, line + 1);
    }

    private int Slot(long line) => (int)((_start + (line - Dropped)) % _ring.Length);

    /// <summary>A row that may be packed, for looking at what is kept beside its cells: links, marks, its identity.</summary>
    public Row Peek(int index)
    {
        int slot = (_start + index) % _ring.Length;
        return _blankRuns.Count == 0 ? _ring[slot] : Written(slot, Dropped + index);
    }

    /// <summary>
    /// <see cref="Peek"/> without writing a row of a blank run (<see cref="PushBlankRows"/>): null for such a row, which
    /// has no links, marks or text. For a walk over everything kept that only looks for those.
    /// </summary>
    internal Row? PeekWritten(int index) => BlankRunAt(Dropped + index) >= 0 ? null : _ring[(_start + index) % _ring.Length];

    private void SetUncompacted(int n) => _uncompacted = Math.Clamp(n, 0, Count);

    /// <summary>
    /// Rows left in the free slots by <see cref="ClearKeepingPinnedRows"/>, which <see cref="Push"/> hands out again.
    /// Written under the terminal's lock; other threads may read it as a hint.
    /// </summary>
    public int SpareRows => _spareRows;
    private int _spareRows;

    public Row this[int index] => Unpacked(Peek(index), index);

    /// <summary>Appends a row. Returns a row the caller can reuse: the evicted oldest one when full, or a spare one.</summary>
    public Row? Push(Row row)
    {
        if (_ring.Length == 0) { Dropped++; return row; }
        if (Count < _ring.Length)
        {
            int slot = (_start + Count) % _ring.Length;
            Row? spare = _ring[slot];
            _ring[slot] = row;
            Count++;
            _uncompacted++; // ≤ Count
            if (spare is not null) _spareRows--;
            if (Count == _ring.Length) _spareRows = 0; // no free slot is left to hold one
            return spare;
        }
        Row? evicted = _ring[_start]; // null for a row of a blank run that was never written, in a slot that was empty
        Dropped++;
        _ring[_start] = row;
        _start = (_start + 1) % _ring.Length;
        if (_uncompacted < Count) _uncompacted++;
        if (_blankRuns.Count > 0 && _blankRuns[0].To <= Dropped) _blankRuns.RemoveAt(0);
        return evicted;
    }

    // ---- Blank rows nobody has looked at yet ------------------------------------------------------
    // A program can ask for thousands of blank rows with a few bytes (an image placement taller than everything
    // kept). They are counted and numbered at once, and a row is only made blank when someone reads it: the work then
    // follows what is read (a screenful when the user scrolls there), not the number the program wrote.

    /// <summary>Lines [From, To) are blank rows in <see cref="Bg"/>, <see cref="Columns"/> wide, that weren't written into their slots yet.</summary>
    private readonly record struct BlankRun(long From, long To, uint Bg, int Columns);

    /// <summary>Ascending and apart from each other. A run's first lines may have been dropped off the top since.</summary>
    private readonly List<BlankRun> _blankRuns = [];

    /// <summary>Slots let go in one step of the compaction, for the rows of a blank run (a store of null each).</summary>
    private const int MaxReleasedAtOnce = 4096;

    /// <summary>Rows of blank runs written so far because they were read (tests, diagnostics).</summary>
    internal long BlankRowsWritten { get; private set; }

    /// <summary>
    /// Appends <paramref name="count"/> blank rows in <paramref name="bg"/>, <paramref name="columns"/> wide, as that
    /// many calls of <see cref="Push"/> with a cleared row would, in time that doesn't depend on the count. The rows
    /// they evict stay in their slots until a blank row is read there (it is written over them) or the compaction
    /// lets them go.
    /// </summary>
    internal void PushBlankRows(long count, uint bg, int columns)
    {
        if (count <= 0) return;
        if (_ring.Length == 0) { Dropped += count; return; }
        long first = Dropped + Count; // the line of the first new row
        long filled = Math.Min(count, _ring.Length - Count), evicted = count - filled;
        Count += (int)filled;
        Dropped += evicted;
        _start = (int)((_start + evicted) % _ring.Length);
        _spareRows = Math.Min(_spareRows, _ring.Length - Count); // some may be under the new rows now; a few too many is harmless
        _uncompacted = (int)Math.Min(Count, _uncompacted + count);
        int gone = 0;
        while (gone < _blankRuns.Count && _blankRuns[gone].To <= Dropped) gone++;
        _blankRuns.RemoveRange(0, gone);
        long from = Math.Max(first, Dropped), to = first + count;
        if (_blankRuns.Count > 0 && _blankRuns[^1] is var last && last.To == from && last.Bg == bg && last.Columns == columns)
            _blankRuns[^1] = last with { To = to };
        else _blankRuns.Add(new BlankRun(from, to, bg, columns));
    }

    /// <summary>The index of the blank run that holds <paramref name="line"/>, or -1 when that row was written.</summary>
    private int BlankRunAt(long line)
    {
        int low = 0, high = _blankRuns.Count - 1;
        while (low <= high)
        {
            int mid = (low + high) >>> 1;
            var run = _blankRuns[mid];
            if (line < run.From) high = mid - 1;
            else if (line >= run.To) low = mid + 1;
            else return mid;
        }
        return -1;
    }

    /// <summary>The row in <paramref name="slot"/>, made blank first when it is a row of a blank run that nobody read yet.</summary>
    private Row Written(int slot, long line)
    {
        int at = BlankRunAt(line);
        if (at < 0) return _ring[slot];
        var run = _blankRuns[at];
        Row? row = _ring[slot]; // what the slot held before, if anything: reused
        if (row is null) _ring[slot] = row = new Row(run.Columns);
        else if (row.IsPacked || row.IsTrimmed || row.Cells.Length != run.Columns) row.SetCells(new Cell[run.Columns], run.Columns);
        row.Clear(run.Bg);
        row.ReleaseEmptySideTables();
        BlankRowsWritten++;
        CompactAgain(line); // a whole row of cells: trimmed again when there is time

        if (run.To - run.From == 1) _blankRuns.RemoveAt(at);
        else if (line == run.From) _blankRuns[at] = run with { From = line + 1 };
        else if (line == run.To - 1) _blankRuns[at] = run with { To = line };
        else
        {
            _blankRuns[at] = run with { To = line };
            _blankRuns.Insert(at + 1, run with { From = line + 1 });
        }
        return row;
    }

    /// <summary>
    /// Lets go of what the slots of the unwritten rows [<paramref name="from"/>, <paramref name="to"/>) still hold (the
    /// rows that were there before), and counts them as looked at: they are the newest rows not compacted yet.
    /// </summary>
    private void ReleaseUnwritten(long from, long to)
    {
        to = Math.Min(to, Dropped + Count);
        for (long line = from; line < to; line++) _ring[Slot(line)] = null!;
        _uncompacted -= (int)(to - from);
    }

    /// <summary>Removes and returns the newest row (used when the screen grows taller).</summary>
    public Row? PopNewest()
    {
        if (Count == 0) return null;
        Row row = Peek(Count - 1);
        Count--;
        SetUncompacted(_uncompacted - 1);
        _ring[(_start + Count) % _ring.Length] = null!;
        row.Unpack(); // it leaves the ring for the screen
        return row;
    }

    /// <summary>
    /// Appends all rows, oldest first, to <paramref name="destination"/>, for reflow. A row that is a whole line and fits
    /// <paramref name="moveOnlyColumns"/> stays packed, since reflow only moves those: unpacking a long history for each
    /// step of a drag is what would make resizing slow. The others are unpacked; Reset marks them all for compaction.
    /// </summary>
    public void CopyTo(List<Row> destination, int moveOnlyColumns)
    {
        if (_ring.Length == 0) return;
        bool continuesLine = false;
        for (int i = 0; i < Count; i++)
        {
            var row = Peek(i);
            if (continuesLine || !row.PackedFits(moveOnlyColumns)) row.Unpack();
            continuesLine = row.Wrapped;
            destination.Add(row);
        }
    }

    /// <summary>
    /// Replaces the contents with the first <paramref name="count"/> rows of <paramref name="rows"/> (oldest first),
    /// used by reflow. Rows beyond the capacity are dropped from the old end and counted in <see cref="Dropped"/>.
    /// </summary>
    public void Reset(List<Row> rows, int count)
    {
        _blankRuns.Clear();
        Array.Clear(_ring);
        _start = 0;
        _spareRows = 0;
        int skip = Math.Max(0, count - _ring.Length);
        Dropped += skip;
        for (int i = skip; i < count; i++) _ring[i - skip] = rows[i];
        Count = count - skip;
        SetUncompacted(Count); // re-wrapped rows may be full width again
        _hasUnpackedRows = false; // covered by that: every row gets looked at, and line numbers changed
        _readFrom = long.MaxValue;
        _readTo = long.MinValue;
        _repackEnd = 0;
    }

    /// <summary>
    /// Changes the capacity in place (config reload), keeping the newest rows. Rows that no longer fit are
    /// dropped from the old end and counted in <see cref="Dropped"/>, so absolute line numbers stay coherent.
    /// </summary>
    public void SetCapacity(int capacity)
    {
        capacity = Math.Max(0, capacity);
        if (capacity == _ring.Length) return;
        int keep = Math.Min(Count, capacity);
        var ring = new Row[capacity];
        for (int i = 0; i < keep; i++) ring[i] = Peek(Count - keep + i); // writes the rows of blank runs that stay
        _blankRuns.Clear();
        Dropped += Count - keep;
        _ring = ring;
        _start = 0;
        _spareRows = 0;
        Count = keep;
        SetUncompacted(_uncompacted);
    }

    public void Clear()
    {
        _blankRuns.Clear();
        Dropped += Count;
        Array.Clear(_ring);
        _start = 0;
        _spareRows = 0;
        Count = 0;
        SetUncompacted(0);
    }

    /// <summary>
    /// Empties the scrollback but leaves its full-width pinned rows in their slots, for <see cref="Push"/> to reuse. Their
    /// arrays only go back to the system in a full GC, so without this a flood after a clear would pay for a second
    /// scrollback on top of the first. Other rows are let go as usual. The slots of blank rows that were never written
    /// (<see cref="PushBlankRows"/>) aren't looked at one by one: what they hold stays for <see cref="Push"/> as well,
    /// and they all count as spare.
    /// </summary>
    public void ClearKeepingPinnedRows()
    {
        long first = Dropped;
        int nextRun = 0, i = 0;
        while (i < Count)
        {
            if (nextRun < _blankRuns.Count && first + i >= _blankRuns[nextRun].From)
            {
                int end = (int)(Math.Min(_blankRuns[nextRun++].To, first + Count) - first);
                if (end > i) _spareRows += end - i;
                i = Math.Max(i, end);
                continue;
            }
            int slot = (_start + i++) % _ring.Length;
            Row row = _ring[slot];
            if (row.CellsPinned && !row.IsTrimmed) _spareRows++;
            else _ring[slot] = null!;
        }
        _blankRuns.Clear();
        Dropped += Count;
        Count = 0;
        SetUncompacted(0);
    }

    /// <summary>Lets go of the spare rows and returns how many there were.</summary>
    public int ReleaseSpareRows()
    {
        int released = _spareRows;
        if (released == 0) return 0;
        for (int i = Count; i < _ring.Length; i++) _ring[(_start + i) % _ring.Length] = null!;
        _spareRows = 0;
        return released;
    }
}
