using ErikTerm.App.Ipc;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// The process's agent spending and usage windows, for every window: status line reports go into the
/// <see cref="AgentCostLedger"/> (saved a few seconds after the last change, and on quit) and the
/// <see cref="UsageLimitWatch"/>, which says when a window fills up. The Agent Usage panel reads both.
/// </summary>
/// <param name="preferencesPath">preferences.json, where the profiles' names and colours are kept (null: not kept).</param>
internal sealed class AgentUsageBook(string? path, string? preferencesPath = null)
{
    private const long SaveDelayMs = 5000;
    private const long RetryMs = 60_000;
    private AgentCostLedger? _ledger;
    private long _holdUntil;

    /// <summary>Loaded on first use, so startup doesn't read the file.</summary>
    public AgentCostLedger Ledger => _ledger ??= path is null ? new AgentCostLedger() : AgentCostLedger.Load(path);
    public UsageLimitWatch Limits { get; } = new();
    /// <summary>The names and colours set for Claude Code profiles (Agent Usage Settings).</summary>
    public AgentProfileSettings Profiles { get; } = new(preferencesPath);

    /// <summary>
    /// What the session files of the agents say (Agents/UsageIndexService.cs); null for none (a test's, or no files to go by).
    /// The panel shows the days from them where they hold everything, and the ledger's for the rest.
    /// </summary>
    public UsageIndexService? Index { get; init; }

    private AgentCostLedger? _shown;
    private (long Index, long Ledger, int Sessions, DateOnly Today) _shownFor;

    /// <summary>
    /// The ledger the Agent Usage panel reads: its days, but those the session files hold everything for from the files
    /// (<see cref="UsageSnapshot.Rebuilt"/>); the ledger itself while the files haven't been read yet. Made again when
    /// either changed.
    /// </summary>
    public AgentCostLedger Shown(DateOnly today)
    {
        var ledger = Ledger;
        if (Index?.Snapshot is not { } snapshot) return ledger;
        var key = (snapshot.Version, ledger.ChangedAt, ledger.SessionCount, today);
        if (_shown is not null && _shownFor == key) return _shown;
        var (from, days) = snapshot.Rebuilt(ledger, today.AddDays(1 - AgentCostLedger.KeepDays), today);
        _shownFor = key;
        return _shown = ledger.WithDays(from, today, days, snapshot.Names);
    }

    /// <summary>The panel is open: the session files are being read again, in the background.</summary>
    public bool Updating => Index?.Updating == true;

    /// <summary>Starts reading what the session files added, unless that was done a moment ago.</summary>
    public void RefreshIndex(DateOnly today) => Index?.Start(today, out _);

    /// <summary>Today in local time (a test sets it).</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>
    /// One status line report, from the pane <paramref name="terminal"/> and a tab <paramref name="automation"/>'s run opened
    /// (null: none); returns the limit warnings it set off.
    /// </summary>
    public List<UsageLimitWarning> Report(UsageInfo u, long now, string? automation = null, long? terminal = null)
    {
        var at = Clock();
        string? profile = AgentProfile.Clean(u.Profile);
        Ledger.Record(u.SessionId, new AgentCostReport(u.CostUsd, u.DurationMs, u.ApiDurationMs, u.ForkedFrom, terminal),
            DateOnly.FromDateTime(at.DateTime), at.ToUnixTimeMilliseconds(), now, profile, automation);
        if (u.Limits is not { Count: > 0 } limits) return [];
        return Limits.Update(limits.Where(l => l.Kind.Length > 0).Select(l => new UsageLimit(l.Kind, l.UsedPercent, l.ResetsAt, l.UsedUsd, l.LimitUsd, l.Period, profile)),
            at.ToUnixTimeSeconds());
    }

    /// <summary>A session's running cost per model (<see cref="AgentCostLedger.RecordModels"/>).</summary>
    public void RecordModels(string? sessionId, string agent, IReadOnlyList<ModelCost> costs, long now)
    {
        var at = Clock();
        Ledger.RecordModels(sessionId, agent, costs, DateOnly.FromDateTime(at.DateTime), now);
    }

    /// <summary>Hook from the event loop: a few seconds after the last change.</summary>
    public void Tick(long now)
    {
        if (_ledger is { Dirty: true } l && now - l.ChangedAt >= SaveDelayMs && now >= _holdUntil) Save();
    }

    public void Save()
    {
        if (path is null || _ledger is not { Dirty: true } l) return;
        var at = Clock();
        try { l.Save(path, DateOnly.FromDateTime(at.DateTime), at.ToUnixTimeMilliseconds()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"erikterm: can't save {path}: {ex.Message}");
            _holdUntil = Environment.TickCount64 + RetryMs; // not on every loop turn
        }
    }
}
