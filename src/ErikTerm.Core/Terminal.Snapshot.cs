namespace ErikTerm.Core;

/// <summary>The terminal's half of <see cref="TerminalSnapshot"/>: capturing everything into one and rebuilding from one.</summary>
public sealed partial class Terminal
{
    /// <summary>
    /// The screen, scrollback, cursor and modes as data (the upgrade restart: App/Upgrade/). Call under the lock that
    /// guards feeding.
    /// </summary>
    public TerminalSnapshot CaptureSnapshot()
    {
        var s = new TerminalSnapshot
        {
            Columns = _cols,
            Rows = _rows,
            CursorX = _x,
            CursorY = _y,
            PendingWrap = _pendingWrap,
            Pen = PenOf(_fg, _bg, _ulColor, _attr),
            SavedMain = SavedToSnapshot(_savedMain),
            SavedAlt = SavedToSnapshot(_savedAlt),
            ScrollTop = _top,
            ScrollBottom = _bottom,
            InsertMode = _insertMode,
            NewLineMode = _newLineMode,
            KeypadApplication = _input.KeypadApplication,
            G0Graphics = _g0Graphics,
            G1Graphics = _g1Graphics,
            UseG1 = _useG1,
            CursorShape = CursorShape != DefaultCursorShape ? (int)CursorShape : null,
            CursorBlink = _cursorBlink,
            Title = Title,
            WorkingDirectoryUri = WorkingDirectoryUri,
            WorkingDirectoryFromShell = WorkingDirectoryFromShell,
        };
        CaptureLines(s);
        if (_altActive) (s.AltLines, s.AltWrapped) = EncodeRows(_alt);
        CaptureModes(s);
        return s;
    }

    private void CaptureLines(TerminalSnapshot s)
    {
        var wrapped = new List<int>();
        var marks = new List<SnapshotRowMarks>();
        int total = _scrollback.Count + _rows;
        for (int i = 0; i < total; i++)
        {
            var row = i < _scrollback.Count ? _scrollback[i] : _main[i - _scrollback.Count];
            bool wraps = row.Wrapped && i < total - 1;
            s.Lines.Add(SnapshotRows.Encode(row, _cols, wraps, GetHyperlink));
            if (wraps) wrapped.Add(i);
            if (MarksOf(row, i) is { } rowMarks) marks.Add(rowMarks);
        }
        s.Wrapped = wrapped.Count > 0 ? wrapped : null;
        s.Marks = marks.Count > 0 ? marks : null;
    }

    /// <summary>The marks of the snapshot's row <paramref name="index"/>; null when it has none.</summary>
    private static SnapshotRowMarks? MarksOf(Row row, int index)
    {
        if (row.Marks == SemanticMarks.None && row.ExitCode == Row.NoExitCode && row.CommandLine is null && !row.HasSplit) return null;
        return new SnapshotRowMarks
        {
            Row = index, Marks = (int)row.Marks, Column = row.CommandColumn,
            ExitCode = row.ExitCode != Row.NoExitCode ? row.ExitCode : null, CommandLine = row.CommandLine,
            Fill = row.HasSplit ? row.Split.Fill : null, Right = row.HasSplit ? row.Split.Right : null,
        };
    }

    private (List<string>, List<int>?) EncodeRows(Row[] rows)
    {
        var lines = new List<string>(rows.Length);
        var wrapped = new List<int>();
        for (int i = 0; i < rows.Length; i++)
        {
            bool wraps = rows[i].Wrapped && i < rows.Length - 1;
            lines.Add(SnapshotRows.Encode(rows[i], _cols, wraps, GetHyperlink));
            if (wraps) wrapped.Add(i);
        }
        return (lines, wrapped.Count > 0 ? wrapped : null);
    }

    /// <summary>The modes a new terminal doesn't start with, the tab stops, keyboard flags, user variables and agent status.</summary>
    private void CaptureModes(TerminalSnapshot s)
    {
        CaptureDecModes(s);
        var defaultTabs = NewTabs(_cols);
        if (!_tabs.AsSpan().SequenceEqual(defaultTabs))
            s.TabStops = Enumerable.Range(0, _cols).Where(i => _tabs[i]).ToList();
        var main = _input.Keyboard(alt: false).Entries();
        var alt = _input.Keyboard(alt: true).Entries();
        s.KeyboardMain = main.Count > 0 ? main : null;
        s.KeyboardAlt = alt.Count > 0 ? alt : null;
        s.UserVars = _userVars.All.Count > 0 ? new Dictionary<string, string>(_userVars.All) : null;
        s.ProgramStatus = _signals.ReportedRecords.ToList() is { Count: > 0 } status ? status : null;
    }

    /// <summary>The DEC private modes that differ from a new terminal's.</summary>
    private void CaptureDecModes(TerminalSnapshot s)
    {
        foreach (int mode in (ReadOnlySpan<int>)[1, 1004, 1006, 2004])
            if (_input.IsSet(mode)) s.DecModes[mode] = true;
        if (_input.MouseTracking != MouseTracking.None)
            s.DecModes[_input.MouseTracking switch { MouseTracking.Press => 1000, MouseTracking.ButtonMotion => 1002, _ => 1003 }] = true;
        if (!_input.AlternateScroll) s.DecModes[1007] = false;
        if (!_autoWrap) s.DecModes[7] = false;
        if (_originMode) s.DecModes[6] = true;
        if (!CursorVisible) s.DecModes[25] = false;
        if (ColorSchemeUpdates) s.DecModes[2031] = true;
        if (InBandResize) s.DecModes[2048] = true;
    }

    private static SnapshotPen PenOf(uint fg, uint bg, uint ul, CellAttributes attr) =>
        new() { Fg = fg, Bg = bg, UnderlineColor = ul, Attributes = (int)attr };

    private static SnapshotSavedCursor? SavedToSnapshot(in SavedCursor c) => !c.Valid ? null : new SnapshotSavedCursor
    {
        X = c.X, Y = c.Y, Pen = PenOf(c.Fg, c.Bg, c.UnderlineColor, c.Attr), OriginMode = c.OriginMode, PendingWrap = c.PendingWrap,
        G0Graphics = c.G0Graphics, G1Graphics = c.G1Graphics, UseG1 = c.UseG1,
    };

    /// <summary>
    /// Rebuilds the screen, scrollback, cursor and modes of <paramref name="s"/> in this terminal, which should be new
    /// (nothing fed yet) and have no <see cref="Response"/> yet. The terminal takes the snapshot's size; resize it after.
    /// </summary>
    public void RestoreSnapshot(TerminalSnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Columns > 0 && s.Rows > 0 && (s.Columns != _cols || s.Rows != _rows)) Resize(s.Columns, s.Rows);
        var response = Response;
        Response = null; // nothing in a replay asks for a reply, and the program mustn't get one if it did
        try
        {
            Feed(SnapshotRows.Replay(s.Lines, s.Wrapped));
            RestoreMarks(s);
            if (s.AltLines is { Count: > 0 } alt)
            {
                SwitchScreen(true, clear: true);
                _x = _y = 0;
                Feed(SnapshotRows.Replay(alt.Take(_rows).ToList(), s.AltWrapped));
            }
            RestoreCursor(s);
            RestoreModes(s);
        }
        finally
        {
            Response = response;
        }
        ViewOffset = 0;
        Dirty = true;
        ContentVersion++;
    }

    private void RestoreMarks(TerminalSnapshot s)
    {
        if (s.Marks is null) return;
        long firstLine = ScreenTopLine - (s.Lines.Count - _rows); // where Lines[0] went (it may have been dropped)
        foreach (var m in s.Marks)
        {
            if (GetLine(firstLine + m.Row) is not { } row) continue;
            row.Marks = (SemanticMarks)m.Marks;
            row.CommandColumn = m.Column;
            row.ExitCode = m.ExitCode ?? Row.NoExitCode;
            row.CommandLine = m.CommandLine;
            if (m is { Fill: { } fill, Right: { } right }) row.SetSplit(fill, right);
            if ((row.Marks & SemanticMarks.Prompt) != 0) _shell.PromptLine = firstLine + m.Row;
        }
    }

    private void RestoreCursor(TerminalSnapshot s)
    {
        _x = Math.Clamp(s.CursorX, 0, _cols - 1);
        _y = Math.Clamp(s.CursorY, 0, _rows - 1);
        _pendingWrap = s.PendingWrap;
        (_fg, _bg, _ulColor, _attr) = (s.Pen.Fg, s.Pen.Bg, s.Pen.UnderlineColor, (CellAttributes)s.Pen.Attributes);
        _savedMain = SavedFromSnapshot(s.SavedMain);
        _savedAlt = SavedFromSnapshot(s.SavedAlt);
        if (s.ScrollTop >= 0 && s.ScrollBottom < _rows && s.ScrollTop < s.ScrollBottom) (_top, _bottom) = (s.ScrollTop, s.ScrollBottom);
    }

    private SavedCursor SavedFromSnapshot(SnapshotSavedCursor? c) => c is null ? default : new SavedCursor
    {
        X = Math.Clamp(c.X, 0, _cols - 1), Y = Math.Clamp(c.Y, 0, _rows - 1),
        Fg = c.Pen.Fg, Bg = c.Pen.Bg, UnderlineColor = c.Pen.UnderlineColor, Attr = (CellAttributes)c.Pen.Attributes,
        OriginMode = c.OriginMode, PendingWrap = c.PendingWrap, G0Graphics = c.G0Graphics, G1Graphics = c.G1Graphics, UseG1 = c.UseG1,
        Valid = true,
    };

    private void RestoreModes(TerminalSnapshot s)
    {
        RestoreDecModes(s);
        (_insertMode, _newLineMode) = (s.InsertMode, s.NewLineMode);
        _input.KeypadApplication = s.KeypadApplication;
        (_g0Graphics, _g1Graphics, _useG1) = (s.G0Graphics, s.G1Graphics, s.UseG1);
        if (s.TabStops is { } stops) RestoreTabStops(stops);
        if (s.CursorShape is int shape) CursorShape = (CursorShape)Math.Clamp(shape, 0, 2);
        _cursorBlink = s.CursorBlink;
        if (s.KeyboardMain is { } km) _input.Keyboard(alt: false).Load(km);
        if (s.KeyboardAlt is { } ka) _input.Keyboard(alt: true).Load(ka);
        if (s.Title is { } title && title != Title) SetProgramTitle(title); // not the built-in title: a program set it
        SetWorkingDirectory(s.WorkingDirectoryUri, s.WorkingDirectoryFromShell);
        if (s.UserVars is { } vars) _userVars.Load(vars);
        if (s.ProgramStatus is { Count: > 0 } status) _signals.Load(status.Where(r => r is { Id: not null, App: not null }));
    }

    private void RestoreDecModes(TerminalSnapshot s)
    {
        foreach (var (mode, on) in s.DecModes)
        {
            if (mode == 6) _originMode = on; // DECSET 6 would also home the cursor
            else if (mode is not (47 or 1047 or 1048 or 1049 or 2026)) SetDecMode(mode, on); // the screen is already right
        }
    }

    private void RestoreTabStops(List<int> stops)
    {
        Array.Clear(_tabs);
        foreach (int col in stops.Where(c => c >= 0 && c < _cols)) _tabs[col] = true;
    }
}
