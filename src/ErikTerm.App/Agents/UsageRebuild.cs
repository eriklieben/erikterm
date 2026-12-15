using System.Buffers;
using System.Text;
using System.Text.Json;

namespace ErikTerm.App.Agents;

/// <summary>What one more stretch of a session spent: the part of its running totals that is new, at a time.</summary>
/// <param name="Models">What each model of it cost, by <see cref="AgentCostLedger.ModelKey"/>; adds up to <paramref name="CostUsd"/> or is empty.</param>
internal sealed record UsageStep(DateTimeOffset At, double CostUsd, long DurationMs, long ApiDurationMs, IReadOnlyDictionary<string, double> Models);

/// <summary>A session's running totals as its transcript records them at a time.</summary>
internal sealed record UsageTotals(DateTimeOffset At, double CostUsd, long DurationMs, long ApiDurationMs, IReadOnlyDictionary<string, double> Models)
{
    public static UsageTotals Zero(DateTimeOffset at) => new(at, 0, 0, 0, new Dictionary<string, double>());
}

/// <summary>A line of a session file, as bytes: nothing is decoded that isn't needed (a transcript can be a gigabyte).</summary>
internal delegate void UsageLine(ReadOnlySpan<byte> line);

/// <summary>
/// Reads what agents spent from the files their sessions write, instead of from what was reported while erikterm ran
/// (the ledger, Agents/AgentCostLedger.cs); Agents/UsageIndex.cs keeps what it found.
/// <list type="bullet">
/// <item>Claude Code's transcripts (<c>~/.claude/projects/&lt;folder&gt;/&lt;id&gt;.jsonl</c>) hold <c>cost-state</c> records:
/// the session's running cost, durations and cost per model. The difference between two is what was spent between them,
/// counted on the day of the transcript line before the record (a record has no time of its own). A fork starts from its
/// parent's totals, so what it carried over isn't counted again; a total that fell to near 0 started again.</item>
/// <item>GitHub Copilot CLI's <c>~/.copilot/session-state/&lt;id&gt;/events.jsonl</c> holds a <c>session.usage_record</c> per
/// model call with its nano AIU, each on the day of its time: AI credits as dollars, as Cli/AgentCli.cs's CopilotBilling.</item>
/// </list>
/// The result is an estimate: a transcript is only as complete as the agent keeps it.
/// </summary>
internal static class UsageRebuild
{
    /// <summary>Nano AIU in one AI credit, and what one credit costs (as Cli/AgentCli.cs's CopilotBilling).</summary>
    private const double NanoAiuPerCredit = 1e9, UsdPerCredit = 0.01;
    /// <summary>A total under this share of the last one started again (as the ledger's).</summary>
    private const double RestartBelow = 0.1;
    /// <summary>The longest line read; a longer one is skipped (a tool result dumped into a transcript).</summary>
    private const int MaxLineBytes = 96 * 1024 * 1024;
    private const int FirstBuffer = 1 << 20;

    private static readonly byte[] CostStateMarker = Encoding.UTF8.GetBytes("\"type\":\"cost-state\"");
    private static readonly byte[] TimestampKey = Encoding.UTF8.GetBytes("\"timestamp\":\"");
    private static readonly byte[] UsageRecordMarker = Encoding.UTF8.GetBytes("\"session.usage_record\"");

    // ---- Lines -------------------------------------------------------------------------------

    /// <summary>
    /// Calls <paramref name="handle"/> for each complete line of the file from byte <paramref name="offset"/> (one still being
    /// written is left for next time) and returns the offset after the last one; <paramref name="length"/> is the file's size
    /// as it was read.
    /// </summary>
    public static long ReadLines(string path, long offset, UsageLine handle, out long length)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        length = f.Length;
        if (offset < 0 || offset > length) offset = 0;
        f.Seek(offset, SeekOrigin.Begin);
        var buffer = ArrayPool<byte>.Shared.Rent(FirstBuffer);
        try { return Scan(f, ref buffer, offset, handle); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static long Scan(FileStream f, ref byte[] buffer, long offset, UsageLine handle)
    {
        int have = 0;
        bool skipping = false;
        long consumed = offset;
        while (true)
        {
            if (have == buffer.Length && !MakeRoom(ref buffer, ref have, ref skipping, ref consumed)) break;
            int n = f.Read(buffer, have, buffer.Length - have);
            if (n == 0) break;
            have += n;
            int start = 0;
            while (buffer.AsSpan(start, have - start).IndexOf((byte)'\n') is var nl and >= 0)
            {
                if (!skipping) handle(buffer.AsSpan(start, nl));
                skipping = false;
                start += nl + 1;
            }
            consumed += start;
            if (start > 0) { Buffer.BlockCopy(buffer, start, buffer, 0, have - start); have -= start; }
        }
        return consumed;
    }

    /// <summary>The line fills the buffer: a bigger one, or, past <see cref="MaxLineBytes"/>, its start is dropped and the rest skipped.</summary>
    private static bool MakeRoom(ref byte[] buffer, ref int have, ref bool skipping, ref long consumed)
    {
        if (buffer.Length < MaxLineBytes)
        {
            var bigger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
            Buffer.BlockCopy(buffer, 0, bigger, 0, have);
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = bigger;
            return true;
        }
        consumed += have;
        have = 0;
        skipping = true;
        return true;
    }

    // ---- Claude Code -------------------------------------------------------------------------

    /// <summary>
    /// A Claude Code transcript read line by line: remembers the time of the last dated line and the session's last running
    /// totals, so it can carry on where it stopped (<see cref="Time"/>, <see cref="Before"/>) when the file has grown.
    /// </summary>
    /// <param name="forked">The session started from a parent's totals, which its first record already holds.</param>
    public sealed class ClaudeReader(string sessionId, bool forked, DateTimeOffset? time = null, UsageTotals? before = null)
    {
        public DateTimeOffset? Time { get; private set; } = time;
        public UsageTotals? Before { get; private set; } = before;

        /// <summary>One line; <paramref name="spent"/> gets what it added, if anything.</summary>
        public void Line(ReadOnlySpan<byte> line, Action<UsageStep> spent)
        {
            if (line.IndexOf(CostStateMarker) < 0) { Time = LineTime(line) ?? Time; return; }
            if (Time is not { } at || ParseCostState(line, sessionId, at) is not { } now) return;
            var step = Step(Before ?? (forked ? now : UsageTotals.Zero(at)), now);
            Before = now;
            if (step is not null) spent(step);
        }

        /// <summary>The first <c>"timestamp":"…"</c> of a line, which is the record's own for the lines this reads.</summary>
        private static DateTimeOffset? LineTime(ReadOnlySpan<byte> line)
        {
            int i = line.IndexOf(TimestampKey);
            if (i < 0) return null;
            var rest = line[(i + TimestampKey.Length)..];
            int end = rest.IndexOf((byte)'"');
            return end > 0 ? ParseTime(rest[..end]) : null;
        }


        private static UsageTotals? ParseCostState(ReadOnlySpan<byte> line, string sessionId, DateTimeOffset at)
        {
            try
            {
                using var doc = JsonDocument.Parse(line.ToArray());
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "cost-state" || Text(root, "sessionId") != sessionId
                    || Number(root, "totalCostUSD") is not { } cost || cost < 0) return null;
                var models = new Dictionary<string, double>(StringComparer.Ordinal);
                if (root.TryGetProperty("modelUsage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                    foreach (var m in usage.EnumerateObject())
                        if (m.Value.ValueKind == JsonValueKind.Object && Number(m.Value, "costUSD") is { } c and > 0)
                            models[AgentCostLedger.ModelKey(AgentSessionFiles.ClaudeAgent, m.Name)] = c;
                return new UsageTotals(at, cost, (long)(Number(root, "totalDuration") ?? 0), (long)(Number(root, "totalAPIDuration") ?? 0), models);
            }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>An ISO 8601 time as agents write it: <c>2026-11-29T15:55:50.643Z</c> (any number of fraction digits, or an offset); null for anything else.</summary>
    public static DateTimeOffset? ParseTime(ReadOnlySpan<byte> s)
    {
        if (s.Length < 20 || s[4] != '-' || s[7] != '-' || s[10] != 'T' || s[13] != ':' || s[16] != ':') return null;
        if (Digits(s, 0, 4) is not { } year || Digits(s, 5, 2) is not { } month || Digits(s, 8, 2) is not { } day
            || Digits(s, 11, 2) is not { } hour || Digits(s, 14, 2) is not { } minute || Digits(s, 17, 2) is not { } second) return null;
        int i = 19;
        long ticks = s[i] == '.' ? Fraction(s, ref i) : 0;
        if (i >= s.Length || !Zone(s[i..], out var offset)) return null;
        try { return new DateTimeOffset(year, month, day, hour, minute, second, offset).AddTicks(ticks); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>The ticks of the fraction digits that start at <paramref name="i"/> (a dot), which moves past them.</summary>
    private static long Fraction(ReadOnlySpan<byte> s, ref int i)
    {
        long ticks = 0;
        int digits = 0;
        for (i++; i < s.Length && s[i] is >= (byte)'0' and <= (byte)'9'; i++, digits++)
            if (digits < 7) ticks = ticks * 10 + (s[i] - '0');
        for (; digits < 7; digits++) ticks *= 10;
        return ticks;
    }

    private static int? Digits(ReadOnlySpan<byte> s, int start, int count)
    {
        int n = 0;
        for (int i = start; i < start + count; i++)
        {
            if (s[i] is < (byte)'0' or > (byte)'9') return null;
            n = n * 10 + (s[i] - '0');
        }
        return n;
    }

    /// <summary>"Z" or "+hh:mm" / "-hh:mm" (the whole of what is left).</summary>
    private static bool Zone(ReadOnlySpan<byte> s, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        if (s is [(byte)'Z']) return true;
        if (s.Length != 6 || s[0] is not ((byte)'+' or (byte)'-') || s[3] != ':' || Digits(s, 1, 2) is not { } h || Digits(s, 4, 2) is not { } m) return false;
        offset = new TimeSpan(h, m, 0) * (s[0] == '-' ? -1 : 1);
        return true;
    }

    /// <summary>
    /// What a session spent between two running totals, or null for nothing. A total that fell to under a tenth started
    /// again, so all of it is new; one that went down by less is an older total restored: nothing new.
    /// </summary>
    public static UsageStep? Step(UsageTotals before, UsageTotals now)
    {
        bool restart = now.CostUsd < before.CostUsd && now.CostUsd < before.CostUsd * RestartBelow;
        var from = restart ? UsageTotals.Zero(now.At) : before;
        double cost = Math.Max(0, now.CostUsd - from.CostUsd);
        long duration = Math.Max(0, now.DurationMs - from.DurationMs), api = Math.Max(0, now.ApiDurationMs - from.ApiDurationMs);
        return cost > 0 || duration > 0 || api > 0 ? new UsageStep(now.At, cost, duration, api, ModelSteps(now, from, cost)) : null;
    }

    /// <summary>What each model grew by, scaled to add up to <paramref name="cost"/> (none when they grew by nothing).</summary>
    private static Dictionary<string, double> ModelSteps(UsageTotals now, UsageTotals from, double cost)
    {
        var grown = now.Models.ToDictionary(m => m.Key, m => Math.Max(0, m.Value - from.Models.GetValueOrDefault(m.Key)), StringComparer.Ordinal);
        double sum = grown.Values.Sum();
        if (cost <= 0 || sum <= 0) return [];
        return grown.Where(m => m.Value > 0).ToDictionary(m => m.Key, m => m.Value * cost / sum, StringComparer.Ordinal);
    }

    // ---- GitHub Copilot CLI ------------------------------------------------------------------

    /// <summary>A Copilot CLI events line: the model call it records as a step, or null; the model's name goes to <paramref name="names"/>.</summary>
    public static UsageStep? CopilotLine(ReadOnlySpan<byte> line, IDictionary<string, string> names)
    {
        if (line.IndexOf(UsageRecordMarker) < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "session.usage_record" || Text(root, "timestamp") is not { } stamp
                || !DateTimeOffset.TryParse(stamp, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
                || !root.TryGetProperty("data", out var data) || !data.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
            return CopilotCall(usage, at, names);
        }
        catch (JsonException) { return null; }
    }

    private static UsageStep CopilotCall(JsonElement usage, DateTimeOffset at, IDictionary<string, string> names)
    {
        var billed = usage.TryGetProperty("copilotUsage", out var cu) && cu.ValueKind == JsonValueKind.Object ? cu : default;
        double cost = Math.Max(0, Number(billed, "totalNanoAiu") ?? 0) / NanoAiuPerCredit * UsdPerCredit;
        long api = (long)Math.Max(0, Number(usage, "duration") ?? 0);
        var models = new Dictionary<string, double>(StringComparer.Ordinal);
        if (Text(usage, "model") is { Length: > 0 } model)
        {
            string key = AgentCostLedger.ModelKey(AgentSessionFiles.CopilotAgent, model);
            if (cost > 0) models[key] = cost;
            if (Text(usage, "modelDisplayName") is { Length: > 0 } display) names[key] = display;
        }
        return new UsageStep(at, cost, 0, api, models);
    }

    // ---- Reading values ----------------------------------------------------------------------

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;
}
