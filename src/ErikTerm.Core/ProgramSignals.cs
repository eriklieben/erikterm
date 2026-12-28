namespace ErikTerm.Core;

/// <summary>
/// Explicit agent signals (AgentSignals.cs): OSC 7501 program status records (with the probe answered),
/// desktop notifications (OSC 9 / 777 / 99) and OSC 9 ; 4 progress. They run on the feeding thread under the
/// terminal's lock; the UI polls <see cref="Version"/> and drains notifications from the main thread.
/// </summary>
internal sealed class ProgramSignals(TerminalReplies replies)
{
    private const int MaxRecords = 64; // the fewest the protocol allows a terminal to keep

    private readonly Dictionary<string, (ProgramStatusRecord Record, long Updated)> _programStatus = []; // by id
    private long _updates;
    private List<ProgramStatusRecord>? _shown;
    private readonly List<TerminalNotification> _notifications = [];
    private AgentSignals.KittyNotifications? _kitty99;

    /// <summary>Answer OSC 7501 probes, so programs (Claude Code, Codex) report their state. On by default.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Bumped whenever a program status record, a notification or the progress changes.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Current OSC 7501 records (main record has Id ""), each with the app of the nearest record above it when it names
    /// none itself. Read under the terminal's lock.
    /// </summary>
    public IReadOnlyCollection<ProgramStatusRecord> Records => _shown ??= [.. _programStatus.Values.Select(entry => WithApp(entry.Record))];

    /// <summary>The records as they were reported, for a snapshot.</summary>
    public IEnumerable<ProgramStatusRecord> ReportedRecords => _programStatus.Values.Select(entry => entry.Record);

    /// <summary>
    /// OSC 9 ; 4 progress: state 0 none, 1 normal, 2 error, 3 indeterminate, 4 paused; value 0–100. Cleared by
    /// <c>OSC 9;4;0</c>, a new shell prompt (OSC 133;A) and RIS.
    /// </summary>
    public (int State, int Value) Progress { get; private set; }

    /// <summary>Notifications requested since the last drain (at most 8 are kept).</summary>
    public int PendingNotificationCount => _notifications.Count;

    /// <summary>Moves pending notifications into <paramref name="into"/>.</summary>
    public void DrainNotifications(List<TerminalNotification> into)
    {
        into.AddRange(_notifications);
        _notifications.Clear();
    }

    /// <summary>
    /// Drops program status records — all of them, or (<paramref name="transientOnly"/>) only working/blocked ones,
    /// which can't outlive the program or its turn (it exited, or a shell prompt came back).
    /// </summary>
    public void ClearStatus(bool transientOnly)
    {
        int before = _programStatus.Count;
        if (!transientOnly) _programStatus.Clear();
        else RemoveWhere(r => r.State is ProgramState.Working or ProgramState.Blocked);
        if (_programStatus.Count != before) StatusChanged();
    }

    public void Osc7501(ReadOnlySpan<byte> arg)
    {
        if (!Enabled) return;
        if (AgentSignals.IsProgramStatusQuery(arg))
        {
            replies.Send(AgentSignals.ProgramStatusReply);
            return;
        }
        if (!AgentSignals.TryParseProgramStatus(arg, out var record, out bool clear, out string? clearId)) return;
        if (clear) RemoveProgramStatus(clearId);
        else StoreProgramStatus(record!);
        StatusChanged();
    }

    /// <summary>Takes the records a snapshot carried (TerminalSnapshot).</summary>
    public void Load(IEnumerable<ProgramStatusRecord> records)
    {
        foreach (var r in records) StoreProgramStatus(r);
        StatusChanged();
    }

    private void StatusChanged()
    {
        _shown = null;
        Version++;
    }

    /// <summary>Drops the record with an id and those below it (<c>build</c> takes <c>build/test</c> along), or all of them when it is null.</summary>
    private void RemoveProgramStatus(string? id)
    {
        if (id is null) _programStatus.Clear();
        else RemoveWhere(r => r.Id == id || (r.Id.StartsWith(id, StringComparison.Ordinal) && r.Id[id.Length] == '/'));
    }

    private void RemoveWhere(Predicate<ProgramStatusRecord> match)
    {
        foreach (var (id, entry) in _programStatus)
            if (match(entry.Record)) _programStatus.Remove(id);
    }

    /// <summary>Stores a record in place of the one with its id; a new one in a full table takes the place of the one updated longest ago.</summary>
    private void StoreProgramStatus(ProgramStatusRecord record)
    {
        if (_programStatus.Count >= MaxRecords && !_programStatus.ContainsKey(record.Id))
            _programStatus.Remove(_programStatus.MinBy(entry => entry.Value.Updated).Key);
        _programStatus[record.Id] = (record, ++_updates);
    }

    private ProgramStatusRecord WithApp(ProgramStatusRecord record)
    {
        string id = record.Id, app = record.App;
        while (app.Length == 0 && id.Length > 0)
        {
            id = id[..Math.Max(0, id.LastIndexOf('/'))]; // the record above; the main record in the end
            if (_programStatus.TryGetValue(id, out var above)) app = above.Record.App;
        }
        return app.Length == record.App.Length ? record : record with { App = app };
    }

    public void Osc9(ReadOnlySpan<byte> arg)
    {
        if (AgentSignals.ParseOsc9Progress(arg) is { } progress)
        {
            Progress = progress;
            Version++;
            return;
        }
        Notify(AgentSignals.ParseOsc9(arg));
    }

    public void Osc777(ReadOnlySpan<byte> arg) => Notify(AgentSignals.ParseOsc777(arg));

    public void Osc99(ReadOnlySpan<byte> arg) => Notify((_kitty99 ??= new()).Feed(arg));

    private void Notify(TerminalNotification? n)
    {
        if (n is null) return;
        if (_notifications.Count >= 8) _notifications.RemoveAt(0);
        _notifications.Add(n);
        Version++;
    }

    /// <summary>A shell prompt (OSC 133;A): whatever reported progress has finished, even if it didn't say so.</summary>
    public void ClearProgress()
    {
        if (Progress.State == 0) return;
        Progress = default;
        Version++;
    }

    /// <summary>RIS: forget status and progress (the program is starting over).</summary>
    public void Reset()
    {
        _programStatus.Clear();
        Progress = default;
        StatusChanged();
    }
}
