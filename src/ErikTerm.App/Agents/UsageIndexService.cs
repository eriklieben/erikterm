namespace ErikTerm.App.Agents;

/// <summary>
/// Keeps Agents/UsageIndex.cs up to date in the background, for the Agent Usage panel: what the session files hold is
/// read once (a few seconds for a month of transcripts), then only what each file has added. The panel shows whatever
/// <see cref="Snapshot"/> has and, while <see cref="Updating"/>, says so.
/// </summary>
internal sealed class UsageIndexService(UsagePaths paths, TimeZoneInfo? zone = null, Func<long>? clock = null)
{
    /// <summary>How often a refresh may start while the panel is open.</summary>
    public const long MinGapMs = 5000;

    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;
    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private UsageIndex? _index;
    private volatile UsageSnapshot? _snapshot;
    private volatile bool _running;
    private long _finishedAt = -2 * MinGapMs;

    /// <summary>What the index holds; null until the saved one is loaded.</summary>
    public UsageSnapshot? Snapshot => _snapshot;

    /// <summary>A refresh is running.</summary>
    public bool Updating => _running;

    /// <summary>
    /// Starts a refresh in the background unless one is running or the last one ended less than <see cref="MinGapMs"/>
    /// ago; false when none was started, else <paramref name="run"/> is the refresh. Files are read from the first day of last month on.
    /// </summary>
    public bool Start(DateOnly today, out Task run)
    {
        run = Task.CompletedTask;
        if (_running || _clock() - _finishedAt < MinGapMs) return false;
        _running = true;
        run = Task.Run(() => Run(today));
        return true;
    }

    private void Run(DateOnly today)
    {
        try { Refresh(today); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { /* the screen keeps what it has */ }
        finally
        {
            _finishedAt = _clock();
            _running = false;
        }
    }

    /// <summary>Loads the saved index the first time, reads what is new (files written since last month began, or <paramref name="since"/> if earlier), saves it and publishes the result. Blocks.</summary>
    public UsageSnapshot Refresh(DateOnly today, DateOnly? since = null)
    {
        if (_index is null)
        {
            _index = UsageIndex.Load(paths.Index);
            _snapshot = _index.Snapshot(); // what was saved shows while the files are read
        }
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        if (since is { } earlier && earlier < first) first = earlier;
        var snapshot = _snapshot;
        if (_index.Refresh(paths, first, _zone) || snapshot is null)
        {
            _snapshot = snapshot = _index.Snapshot();
            TrySave(_index);
        }
        return snapshot;
    }

    private void TrySave(UsageIndex index)
    {
        try { index.Save(paths.Index); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* read again next time */ }
    }
}
