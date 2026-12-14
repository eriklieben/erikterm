using ErikTerm.App.Ipc;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// The process's agent spending and usage windows, for every window: status line reports go into the
/// <see cref="AgentCostLedger"/> (saved a few seconds after the last change, and on quit) and the
/// <see cref="UsageLimitWatch"/>, which says when a window fills up. The Agent Usage panel reads both.
/// </summary>
internal sealed class AgentUsageBook(string? path)
{
    private const long SaveDelayMs = 5000;
    private const long RetryMs = 60_000;
    private AgentCostLedger? _ledger;
    private long _holdUntil;

    /// <summary>Loaded on first use, so startup doesn't read the file.</summary>
    public AgentCostLedger Ledger => _ledger ??= path is null ? new AgentCostLedger() : AgentCostLedger.Load(path);
    public UsageLimitWatch Limits { get; } = new();

    /// <summary>Today in local time (a test sets it).</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    /// <summary>One status line report; returns the limit warnings it set off.</summary>
    public List<UsageLimitWarning> Report(UsageInfo u, long now)
    {
        var at = Clock();
        Ledger.Record(u.SessionId, new AgentCostReport(u.CostUsd, u.DurationMs, u.ApiDurationMs, u.ForkedFrom),
            DateOnly.FromDateTime(at.DateTime), at.ToUnixTimeMilliseconds(), now);
        if (u.Limits is not { Count: > 0 } limits) return [];
        return Limits.Update(limits.Where(l => l.Kind.Length > 0).Select(l => new UsageLimit(l.Kind, l.UsedPercent, l.ResetsAt, l.UsedUsd, l.LimitUsd, l.Period)),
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
