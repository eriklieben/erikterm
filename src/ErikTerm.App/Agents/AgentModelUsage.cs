using System.Buffers;
using System.Globalization;
using System.Text.Json;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>Tokens one model used: fresh input, output, input written to the prompt cache and input read from it.</summary>
internal readonly record struct ModelTokens(long Input, long Output, long CacheWrite, long CacheRead)
{
    /// <summary>The part of <see cref="CacheWrite"/> kept for an hour instead of 5 minutes, which costs more (Claude Code).</summary>
    public long CacheWrite1h { get; init; }

    public static ModelTokens operator +(ModelTokens a, ModelTokens b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheWrite + b.CacheWrite, a.CacheRead + b.CacheRead) { CacheWrite1h = a.CacheWrite1h + b.CacheWrite1h };

    public static ModelTokens operator -(ModelTokens a, ModelTokens b) =>
        new(a.Input - b.Input, a.Output - b.Output, a.CacheWrite - b.CacheWrite, a.CacheRead - b.CacheRead) { CacheWrite1h = a.CacheWrite1h - b.CacheWrite1h };

    public long Total => Input + Output + CacheWrite + CacheRead;
}

/// <summary>
/// What one model did in a session, as the agent's own files record it.
/// </summary>
/// <param name="Model">The model's id ("claude-opus-5-5", "mai-code-2-flash").</param>
/// <param name="DisplayName">The name the agent shows for it (GitHub Copilot CLI's <c>modelDisplayName</c>), or null.</param>
/// <param name="Calls">Model calls (API responses).</param>
/// <param name="NanoAiu">GitHub Copilot CLI's nano AIU for those calls (10⁹ are one AI credit); 0 for Claude Code.</param>
internal sealed record ModelTally(string Model, string? DisplayName, int Calls, ModelTokens Tokens, double NanoAiu = 0)
{
    /// <summary>Claude Code: the part of <see cref="Calls"/> made by subagents (<c>subagents/*.jsonl</c>); the rest is the main transcript's.</summary>
    public int SubagentCalls { get; init; }

    /// <summary>Claude Code: the part of <see cref="Tokens"/> used by subagents.</summary>
    public ModelTokens SubagentTokens { get; init; }

    /// <summary>Claude Code: how many subagent transcripts used this model.</summary>
    public int SubagentFiles { get; init; }
}

/// <summary>Copilot Fusion moved to another model: from <see cref="From"/> (null for its first pick) to <see cref="To"/>, at <see cref="AtUtc"/> when the event says.</summary>
internal readonly record struct FusionSwitch(string? From, string To, DateTime? AtUtc);

/// <summary>
/// GitHub Copilot CLI's Copilot Fusion (auto mode) in a session: how often it picked a model (<see cref="Picks"/>, one per
/// <c>session.auto_mode_resolved</c>), how often that was another model than the one before (<see cref="Switches"/>; the
/// first pick isn't a switch), and the last <see cref="AgentModelUsageCatalog.MaxFusionSwitches"/> switches, oldest first.
/// </summary>
internal sealed record FusionHistory(int Picks, int Switches, IReadOnlyList<FusionSwitch> Recent)
{
    /// <summary>The last switch, or null when Fusion never switched.</summary>
    public FusionSwitch? Last => Recent.Count > 0 ? Recent[^1] : null;
}

/// <summary>
/// A session's use per model, most used first. <see cref="FusionModel"/>: the model GitHub Copilot CLI's Copilot Fusion
/// (auto mode) picked last, or null; <see cref="Fusion"/> its picks and switches, or null when it never picked.
/// </summary>
internal sealed record ModelUsageSnapshot(IReadOnlyList<ModelTally> Models, string? FusionModel = null, FusionHistory? Fusion = null)
{
    public static readonly ModelUsageSnapshot Empty = new([]);
}

/// <summary>
/// Reads the model usage records out of the agents' JSON lines files, one line at a time:
/// <list type="bullet">
/// <item>Claude Code: an <c>assistant</c> record's <c>message.id</c>, <c>message.model</c> and <c>message.usage</c>
/// (<c>input_tokens</c>, <c>output_tokens</c>, <c>cache_creation_input_tokens</c>, <c>cache_read_input_tokens</c>, and
/// <c>cache_creation.ephemeral_1h_input_tokens</c>, the 1-hour part of the cache writes). One
/// API response can be split over several records with the same message id: <see cref="ModelUsageReader"/> counts each id
/// once. The message content is skipped by the JSON reader without being turned into strings. <c>&lt;synthetic&gt;</c>
/// (a message Claude Code made up itself) isn't a model.</item>
/// <item>GitHub Copilot CLI (1.0.121), <c>events.jsonl</c>: <c>session.usage_record</c> (<c>data.usage.model</c>,
/// <c>modelDisplayName</c>, <c>copilotUsage.totalNanoAiu</c> and the token counts),
/// <c>session.auto_mode_resolved</c> (<c>data.chosenModel</c>: Copilot Fusion's pick) and <c>session.shutdown</c>
/// (<c>data.accountingSnapshot.modelMetrics</c>, used only when a session has no usage records).</item>
/// </list>
/// A line that doesn't parse (cut off, malformed) is passed over.
/// </summary>
internal static class ModelUsageLines
{
    public const string SyntheticModel = "<synthetic>";
    public const int MaxModelChars = 100;

    /// <summary>One Claude Code response's usage: its message id (null when it has none), the model and the tokens.</summary>
    public readonly record struct ClaudeUsage(string? MessageId, string Model, ModelTokens Tokens);

    /// <summary>A Claude Code record's usage, or null when it isn't an assistant record with a usable model and usage.</summary>
    public static ClaudeUsage? ReadClaude(ReadOnlySpan<byte> line)
    {
        if (line.IndexOf("\"usage\""u8) < 0) return null; // most records: no JSON parsing at all
        string? type = null;
        ClaudeMessage message = default;
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("type"u8)) type = NextString(ref reader);
                else if (reader.ValueTextEquals("message"u8)) message = ReadMessage(ref reader);
                else SkipValue(ref reader);
            }
        }
        catch (JsonException) { return null; }
        if (type != "assistant" || !message.HasUsage || !UsableModel(message.Model)) return null;
        return new ClaudeUsage(message.Id, message.Model!, message.Tokens);
    }

    private static bool UsableModel(string? model) => model is { Length: > 0 and <= MaxModelChars } && model != SyntheticModel;

    private struct ClaudeMessage
    {
        public string? Id, Model;
        public ModelTokens Tokens;
        public bool HasUsage;
    }

    private static ClaudeMessage ReadMessage(ref Utf8JsonReader reader)
    {
        var m = new ClaudeMessage();
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return m;
        }
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("id"u8)) m.Id = NextString(ref reader);
            else if (reader.ValueTextEquals("model"u8)) m.Model = NextString(ref reader);
            else if (reader.ValueTextEquals("usage"u8)) (m.Tokens, m.HasUsage) = ReadClaudeTokens(ref reader);
            else SkipValue(ref reader);
        }
        return m;
    }

    private static (ModelTokens, bool) ReadClaudeTokens(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return (default, false);
        }
        long input = 0, output = 0, write = 0, read = 0, hour = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("input_tokens"u8)) input = NextCount(ref reader);
            else if (reader.ValueTextEquals("output_tokens"u8)) output = NextCount(ref reader);
            else if (reader.ValueTextEquals("cache_creation_input_tokens"u8)) write = NextCount(ref reader);
            else if (reader.ValueTextEquals("cache_read_input_tokens"u8)) read = NextCount(ref reader);
            else if (reader.ValueTextEquals("cache_creation"u8)) hour = ReadHourWrites(ref reader);
            else SkipValue(ref reader);
        }
        return (new ModelTokens(input, output, write, read) { CacheWrite1h = Math.Min(hour, write) }, true);
    }

    /// <summary>The 1-hour cache writes of a usage's <c>cache_creation</c> object; 0 when it isn't an object or doesn't say.</summary>
    private static long ReadHourWrites(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return 0;
        }
        long hour = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("ephemeral_1h_input_tokens"u8)) hour = NextCount(ref reader);
            else SkipValue(ref reader);
        }
        return hour;
    }

    private static string? NextString(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    private static long NextCount(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long n) && n >= 0) return n;
        reader.Skip();
        return 0;
    }

    private static void SkipValue(ref Utf8JsonReader reader)
    {
        reader.Read();
        reader.Skip();
    }

    // ---- GitHub Copilot CLI -------------------------------------------------------------------

    /// <summary>What a Copilot CLI event line says about models.</summary>
    public abstract record CopilotEvent;

    /// <summary>One model call: <c>session.usage_record</c>.</summary>
    public sealed record CopilotCall(ModelTally Usage) : CopilotEvent;

    /// <summary>Copilot Fusion picked a model: <c>session.auto_mode_resolved</c>, at the event's <c>timestamp</c> when it has one.</summary>
    public sealed record CopilotFusion(string Model, DateTime? AtUtc) : CopilotEvent;

    /// <summary>The session's totals per model when it ended: <c>session.shutdown</c>.</summary>
    public sealed record CopilotShutdown(IReadOnlyList<ModelTally> Models) : CopilotEvent;

    /// <summary>An events.jsonl line's model event, or null for every other line.</summary>
    public static CopilotEvent? ReadCopilot(ReadOnlySpan<byte> line)
    {
        // Only these lines are parsed; they are small (a few KB), the conversation's lines are passed over unread.
        if (line.IndexOf("\"session.usage_record\""u8) < 0 && line.IndexOf("\"session.auto_mode_resolved\""u8) < 0
            && line.IndexOf("\"session.shutdown\""u8) < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            return Text(root, "type") switch
            {
                "session.usage_record" => Get(data, "usage") is { } u && CopilotTally(u, Text(u, "model"), 1) is { } t ? new CopilotCall(t) : null,
                "session.auto_mode_resolved" => Text(data, "chosenModel") is { } m && UsableModel(m) ? new CopilotFusion(m, Time(Text(root, "timestamp"))) : null,
                "session.shutdown" => Shutdown(data),
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    private static CopilotShutdown? Shutdown(JsonElement data)
    {
        if (Get(data, "accountingSnapshot") is not { } snapshot || Get(snapshot, "modelMetrics") is not { ValueKind: JsonValueKind.Object } metrics) return null;
        var models = new List<ModelTally>();
        foreach (var p in metrics.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object) continue;
            var requests = Get(p.Value, "requests");
            int calls = (int)Math.Min(int.MaxValue, Number(requests, "count"));
            var usage = Get(p.Value, "usage") ?? p.Value;
            if (CopilotTally(usage, p.Name, calls) is { } t)
                models.Add(t with { NanoAiu = Number(p.Value, "totalNanoAiu") });
        }
        return new CopilotShutdown(models);
    }

    /// <summary>A model's tokens and nano AIU from a usage object (a usage record's or a shutdown's).</summary>
    private static ModelTally? CopilotTally(JsonElement usage, string? model, int calls)
    {
        if (!UsableModel(model) || usage.ValueKind != JsonValueKind.Object) return null;
        string? display = Text(usage, "modelDisplayName") is { Length: > 0 and <= MaxModelChars } d ? d : null;
        long input = (long)Number(usage, "inputTokens"), read = (long)Number(usage, "cacheReadTokens");
        // Copilot's inputTokens include the cached ones: fresh input is what is left.
        var tokens = new ModelTokens(Math.Max(0, input - read), (long)Number(usage, "outputTokens"), (long)Number(usage, "cacheWriteTokens"), read);
        return new ModelTally(model!, display, calls, tokens, Number(Get(usage, "copilotUsage"), "totalNanoAiu"));
    }

    private static DateTime? Time(string? text) =>
        text is { Length: > 0 } && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? t : null;

    private static JsonElement? Get(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var e) && e.ValueKind != JsonValueKind.Null ? e : null;

    private static string? Text(JsonElement o, string name) => Get(o, name) is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

    /// <summary>A finite, not negative number, else 0.</summary>
    private static double Number(JsonElement? o, string name) =>
        o is { } obj && Get(obj, name) is { ValueKind: JsonValueKind.Number } e && e.TryGetDouble(out double v) && double.IsFinite(v) && v >= 0 ? v : 0;
}

/// <summary>
/// A JSON lines file read a piece at a time: each read hands over the whole lines written since the last one and
/// remembers where it got to, so a long session's file is read once, not again on every refresh. A line still being
/// written (no newline yet) waits for the next read. Lines longer than <see cref="MaxLineBytes"/> are passed over.
/// </summary>
internal sealed class JsonLinesTail(string path)
{
    public const int ChunkBytes = 1 << 20, MaxLineBytes = 16 << 20;

    public delegate void LineHandler(ReadOnlySpan<byte> line);

    public string Path { get; } = path;

    /// <summary>Where the next read starts: just after the last whole line handed over.</summary>
    public long Offset { get; private set; }

    /// <summary>
    /// Hands each new whole line to <paramref name="onLine"/>. False when the file got shorter than what was read (it was
    /// rewritten): nothing is read, and the caller starts over. A file that doesn't exist (yet) has no lines.
    /// </summary>
    public bool ReadNew(LineHandler onLine)
    {
        if (!File.Exists(Path)) return true;
        using var handle = File.OpenHandle(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = RandomAccess.GetLength(handle);
        if (length < Offset) return false;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        try
        {
            ReadFrom(handle, length, ref buffer, onLine);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return true;
    }

    private void ReadFrom(Microsoft.Win32.SafeHandles.SafeFileHandle handle, long length, ref byte[] buffer, LineHandler onLine)
    {
        long pos = Offset;
        int filled = 0;
        bool skipping = false; // inside a line too long to keep
        while (pos < length)
        {
            if (filled == buffer.Length) (buffer, filled, skipping) = Grow(buffer, filled, skipping);
            int n = RandomAccess.Read(handle, buffer.AsSpan(filled, (int)Math.Min(buffer.Length - filled, length - pos)), pos);
            if (n <= 0) break;
            pos += n;
            filled += n;
            int last = buffer.AsSpan(0, filled).LastIndexOf((byte)'\n');
            if (last < 0) continue;
            var lines = buffer.AsSpan(0, last + 1);
            if (skipping)
            {
                lines = lines[(lines.IndexOf((byte)'\n') + 1)..];
                skipping = false;
            }
            Split(lines, onLine);
            int rest = filled - (last + 1);
            buffer.AsSpan(last + 1, rest).CopyTo(buffer);
            filled = rest;
            Offset = pos - rest;
        }
    }

    /// <summary>A bigger buffer for a long line, or past <see cref="MaxLineBytes"/>, an empty one that skips the rest of it.</summary>
    private static (byte[], int, bool) Grow(byte[] buffer, int filled, bool skipping)
    {
        if (skipping || buffer.Length >= MaxLineBytes) return (buffer, 0, true);
        byte[] bigger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
        buffer.AsSpan(0, filled).CopyTo(bigger);
        ArrayPool<byte>.Shared.Return(buffer);
        return (bigger, filled, false);
    }

    private static void Split(ReadOnlySpan<byte> lines, LineHandler onLine)
    {
        while (!lines.IsEmpty)
        {
            int nl = lines.IndexOf((byte)'\n');
            var line = nl < 0 ? lines : lines[..nl];
            lines = nl < 0 ? default : lines[(nl + 1)..];
            if (line.Length > 1) onLine(line);
        }
    }
}

/// <summary>
/// One session's use per model, kept up to date from its files (<see cref="JsonLinesTail"/>: each refresh reads only what
/// was written since the last one). Claude Code: the transcript and its subagents' transcripts
/// (<c>&lt;id&gt;/subagents/*.jsonl</c>), each response counted once by its message id across all of them (in the part,
/// main or subagents, of the file it was seen in last), with the subagents' part kept apart. GitHub Copilot CLI:
/// <c>events.jsonl</c>, and Copilot Fusion's picks. When a file got shorter, everything is read again. Not thread-safe: one refresh at a time
/// (<see cref="AgentModelUsageCatalog"/> sees to that).
/// </summary>
internal sealed class ModelUsageReader(string agent)
{
    private readonly Dictionary<string, JsonLinesTail> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelTally> _models = new(StringComparer.Ordinal);
    /// <summary>Claude Code: what each message id was counted as, so a split response counts once.</summary>
    private readonly Dictionary<string, (string Model, ModelTokens Tokens, bool Subagent)> _messages = new(StringComparer.Ordinal);
    /// <summary>Claude Code: the subagent transcripts that used each model.</summary>
    private readonly Dictionary<string, HashSet<string>> _subagentFiles = new(StringComparer.Ordinal);
    /// <summary>GitHub Copilot CLI: the last shutdown's totals, for a session without usage records.</summary>
    private IReadOnlyList<ModelTally>? _shutdown;
    private string? _fusion;
    private int _fusionPicks, _fusionSwitches;
    private readonly Queue<FusionSwitch> _recentSwitches = new();
    /// <summary>The file being read, and whether it is a subagent's transcript.</summary>
    private string _file = "";
    private bool _inSubagent;

    public string Agent => agent;

    /// <summary>Held while a refresh runs.</summary>
    public Lock Gate { get; } = new();

    /// <summary>Reads what is new in <paramref name="files"/> (the session's files now) and returns the totals.</summary>
    public ModelUsageSnapshot Refresh(IReadOnlyList<string> files)
    {
        if (!ReadAll(files))
        {
            Reset();
            ReadAll(files);
        }
        IEnumerable<ModelTally> models = _models.Count > 0 || _shutdown is null
            ? _models.Values.Where(m => m.Calls > 0).Select(m => m with { SubagentFiles = _subagentFiles.GetValueOrDefault(m.Model)?.Count ?? 0 })
            : _shutdown;
        var fusion = _fusionPicks > 0 ? new FusionHistory(_fusionPicks, _fusionSwitches, [.. _recentSwitches]) : null;
        return new ModelUsageSnapshot([.. models.OrderByDescending(m => m.Tokens.Total).ThenBy(m => m.Model, StringComparer.Ordinal)], _fusion, fusion);
    }

    /// <summary>A Claude Code subagent's transcript: a file in a <c>subagents</c> folder.</summary>
    public static bool IsSubagentFile(string file) => Path.GetFileName(Path.GetDirectoryName(file)) == "subagents";

    private bool ReadAll(IReadOnlyList<string> files)
    {
        foreach (string file in files)
        {
            if (!_files.TryGetValue(file, out var tail)) _files[file] = tail = new JsonLinesTail(file);
            (_file, _inSubagent) = (file, IsSubagentFile(file));
            if (!tail.ReadNew(OnLine)) return false;
        }
        return true;
    }

    private void Reset()
    {
        _files.Clear();
        _models.Clear();
        _messages.Clear();
        _subagentFiles.Clear();
        _shutdown = null;
        _fusion = null;
        (_fusionPicks, _fusionSwitches) = (0, 0);
        _recentSwitches.Clear();
    }

    private void OnLine(ReadOnlySpan<byte> line)
    {
        if (agent == AgentSessionFiles.ClaudeAgent) OnClaude(line);
        else OnCopilot(line);
    }

    private void OnClaude(ReadOnlySpan<byte> line)
    {
        if (ModelUsageLines.ReadClaude(line) is not { } u) return;
        if (u.MessageId is { } id)
        {
            // A response split over several records: take back what it was counted as, then count its latest numbers.
            if (_messages.TryGetValue(id, out var before)) Add(new ModelTally(before.Model, null, -1, default(ModelTokens) - before.Tokens), before.Subagent);
            _messages[id] = (u.Model, u.Tokens, _inSubagent);
        }
        Add(new ModelTally(u.Model, null, 1, u.Tokens), _inSubagent);
        if (!_inSubagent) return;
        if (!_subagentFiles.TryGetValue(u.Model, out var files)) _subagentFiles[u.Model] = files = new HashSet<string>(StringComparer.Ordinal);
        files.Add(_file);
    }

    /// <summary>A Copilot Fusion pick: counted, and a switch when it is another model than the last pick.</summary>
    private void OnFusion(ModelUsageLines.CopilotFusion pick)
    {
        _fusionPicks++;
        if (_fusion is not null && pick.Model != _fusion)
        {
            _fusionSwitches++;
            _recentSwitches.Enqueue(new FusionSwitch(_fusion, pick.Model, pick.AtUtc));
            if (_recentSwitches.Count > AgentModelUsageCatalog.MaxFusionSwitches) _recentSwitches.Dequeue();
        }
        _fusion = pick.Model;
    }

    private void OnCopilot(ReadOnlySpan<byte> line)
    {
        switch (ModelUsageLines.ReadCopilot(line))
        {
            case ModelUsageLines.CopilotCall call: Add(call.Usage); break;
            case ModelUsageLines.CopilotFusion fusion: OnFusion(fusion); break;
            case ModelUsageLines.CopilotShutdown shutdown: _shutdown = shutdown.Models; break;
        }
    }

    /// <summary>Adds a call's numbers to its model (negative ones take a call back out); <paramref name="subagent"/>: to its subagents' part too.</summary>
    private void Add(ModelTally call, bool subagent = false)
    {
        if (!_models.TryGetValue(call.Model, out var t)) t = new ModelTally(call.Model, call.DisplayName, 0, default);
        _models[call.Model] = t with
        {
            DisplayName = call.DisplayName ?? t.DisplayName,
            Calls = t.Calls + call.Calls,
            Tokens = t.Tokens + call.Tokens,
            NanoAiu = t.NanoAiu + call.NanoAiu,
            SubagentCalls = t.SubagentCalls + (subagent ? call.Calls : 0),
            SubagentTokens = subagent ? t.SubagentTokens + call.Tokens : t.SubagentTokens,
        };
    }
}

/// <summary>
/// Every session's use per model that erikterm was asked about, one reader per session, shared by every window. Reading
/// happens off the UI thread (<see cref="ReadAsync"/>); a read already running for the session is shared. At most
/// <see cref="MaxSessions"/> readers are kept, the least recently used dropped first (their sessions are read anew when
/// asked about again).
/// </summary>
internal sealed class AgentModelUsageCatalog(IReadOnlyList<string> claudeHomes, IReadOnlyList<string> copilotHomes)
{
    public const int MaxSessions = 48;

    /// <summary>The Copilot Fusion switches a session keeps (the count goes on past them).</summary>
    public const int MaxFusionSwitches = 20;

    private static AgentModelUsageCatalog? s_process;

    /// <summary>The catalog of this machine's agents' folders (main thread).</summary>
    public static AgentModelUsageCatalog Process => s_process ??= new AgentModelUsageCatalog(AgentSessionFiles.ClaudeHomes(), AgentSessionFiles.CopilotHomes());

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (ModelUsageReader Reader, string? Main, long Used)> _readers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<ModelUsageSnapshot?>> _running = new(StringComparer.Ordinal);
    private long _clock;

    /// <summary>
    /// The session's use per model, read in the background. <paramref name="file"/> is the agent's file for it when known
    /// (the session browser's <see cref="PastSession.File"/>), else it is looked up.
    /// </summary>
    public Task<ModelUsageSnapshot?> ReadAsync(string agent, string sessionId, string? file = null)
    {
        string key = agent + "\n" + sessionId;
        lock (_gate)
        {
            if (_running.TryGetValue(key, out var running) && !running.IsCompleted) return running;
            return _running[key] = Task.Run(() => Read(agent, sessionId, file));
        }
    }

    /// <summary>The session's use per model (any thread; reads of one session don't overlap). Null for an agent or id it can't read.</summary>
    public ModelUsageSnapshot? Read(string agent, string sessionId, string? file = null)
    {
        if (!AgentSessionFiles.Supports(agent) || !AgentResume.IsSessionId(sessionId)) return null;
        var (reader, main) = Reader(agent, sessionId, file);
        lock (reader.Gate)
        {
            try
            {
                main ??= MainFile(agent, sessionId);
                if (main is null) return ModelUsageSnapshot.Empty;
                Remember(agent + "\n" + sessionId, main);
                return reader.Refresh(Files(agent, sessionId, main));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null; // gone or locked: tried again next time
            }
        }
    }

    private (ModelUsageReader Reader, string? Main) Reader(string agent, string sessionId, string? file)
    {
        string key = agent + "\n" + sessionId;
        lock (_gate)
        {
            if (!_readers.TryGetValue(key, out var entry)) entry = (new ModelUsageReader(agent), file, 0);
            _readers[key] = entry with { Main = entry.Main ?? file, Used = ++_clock };
            if (_readers.Count > MaxSessions)
                foreach (var old in _readers.OrderBy(r => r.Value.Used).Take(_readers.Count - MaxSessions).Select(r => r.Key).ToList()) _readers.Remove(old);
            return (entry.Reader, entry.Main ?? file);
        }
    }

    private void Remember(string key, string main)
    {
        lock (_gate)
            if (_readers.TryGetValue(key, out var entry) && entry.Main is null) _readers[key] = entry with { Main = main };
    }

    /// <summary>
    /// The session's own file: Copilot CLI's <c>session-state/&lt;id&gt;/events.jsonl</c>, or Claude Code's transcript
    /// <c>projects/&lt;folder&gt;/&lt;id&gt;.jsonl</c> (the folder is the session's directory with every other character
    /// as '-', so it is looked for rather than worked out), in whichever profile's folder has it. Null when there is none.
    /// </summary>
    private string? MainFile(string agent, string sessionId)
    {
        if (agent == AgentSessionFiles.CopilotAgent)
            return copilotHomes.Select(home => Path.Combine(home, "session-state", sessionId, "events.jsonl")).FirstOrDefault(File.Exists);
        return claudeHomes.Select(home => new DirectoryInfo(Path.Combine(home, "projects"))).Where(projects => projects.Exists)
            .SelectMany(projects => projects.EnumerateDirectories())
            .Select(d => Path.Combine(d.FullName, sessionId + ".jsonl")).FirstOrDefault(File.Exists);
    }

    /// <summary>The files to read: Copilot CLI's events (from its folder, also when given its workspace.yaml); Claude Code's transcript and its subagents'.</summary>
    private static List<string> Files(string agent, string sessionId, string main)
    {
        string dir = Path.GetDirectoryName(main) ?? "";
        if (agent == AgentSessionFiles.CopilotAgent) return [Path.Combine(dir, "events.jsonl")];
        var files = new List<string> { main };
        var subagents = new DirectoryInfo(Path.Combine(dir, sessionId, "subagents"));
        if (subagents.Exists) files.AddRange(subagents.EnumerateFiles("*.jsonl").Select(f => f.FullName).Order(StringComparer.Ordinal));
        return files;
    }
}

/// <summary>Claude list prices in dollars per million tokens: input, output, a prompt-cache write (5 minutes) and a cache read.</summary>
internal readonly record struct ClaudePrice(double Input, double Output, double CacheWrite, double CacheRead)
{
    /// <summary>A prompt-cache write kept for an hour: twice the input price, for every model.</summary>
    public double CacheWrite1h => Input * 2;

    /// <summary>What <paramref name="t"/> costs at these prices.</summary>
    public double Cost(ModelTokens t) =>
        (t.Input * Input + t.Output * Output + (t.CacheWrite - t.CacheWrite1h) * CacheWrite + t.CacheWrite1h * CacheWrite1h + t.CacheRead * CacheRead) / 1e6;
}

/// <summary>
/// Anthropic's list prices for the current Claude models (first-party API rates, as published in December 2026: Claude
/// API pricing). Only used to split a Claude Code session's total (its status line's <c>total_cost_usd</c>) over the
/// models it used, in proportion to what each one's tokens cost at these prices; the shares are estimates. Cache writes
/// are priced by how long they are kept: 1.25× input for 5 minutes, 2× input for an hour. A model id matches the longest prefix in the table (from "claude-" on, so
/// "us.anthropic.claude-opus-5-5" and "claude-opus-5-5[1m]" match too; the prefix must end where a version number ends),
/// so a dated or new point version matches its line or its family; a model that matches nothing is priced as the current
/// Opus (<see cref="Unknown"/>): an agent's main model, rather than a cheap one that would get almost no share.
/// </summary>
internal static class ClaudePrices
{
    private static readonly ClaudePrice OpusNow = new(4, 20, 5, 0.20);

    /// <summary>What a model that matches nothing in the table is priced as.</summary>
    public static readonly ClaudePrice Unknown = OpusNow;

    /// <summary>Longest prefix first; each family's last line is its fallback.</summary>
    private static readonly (string Prefix, ClaudePrice Price)[] Table =
    [
        ("claude-fable-5-2", new(8, 40, 10, 0.20)),
        ("claude-fable-5-1", new(10, 50, 12.5, 0.25)),
        ("claude-fable-5", new(10, 50, 12.5, 1.00)),
        ("claude-fable", new(8, 40, 10, 0.20)),
        ("claude-mythos-5-2", new(8, 40, 10, 0.20)),
        ("claude-mythos-5-1", new(10, 50, 12.5, 0.25)),
        ("claude-mythos-5", new(10, 50, 12.5, 1.00)),
        ("claude-mythos", new(8, 40, 10, 0.20)),
        ("claude-opus-5-6", OpusNow),
        ("claude-opus-5-5", OpusNow),
        ("claude-opus-5", new(5, 25, 6.25, 0.50)),
        ("claude-opus-4", new(5, 25, 6.25, 0.50)),
        ("claude-opus", OpusNow),
        ("claude-sonnet-5-6", new(2, 10, 2.5, 0.10)),
        ("claude-sonnet-5-5", new(2, 10, 2.5, 0.10)),
        ("claude-sonnet-5", new(2, 10, 2.5, 0.20)),
        ("claude-sonnet-4", new(3, 15, 3.75, 0.30)),
        ("claude-sonnet", new(2, 10, 2.5, 0.10)),
        ("claude-haiku-5-5", new(0.10, 0.50, 0.125, 0.01)),
        ("claude-haiku-4", new(1, 5, 1.25, 0.10)),
        ("claude-haiku", new(0.10, 0.50, 0.125, 0.01)),
    ];

    /// <summary>The list price of <paramref name="model"/>.</summary>
    public static ClaudePrice For(string model)
    {
        int at = model.IndexOf("claude-", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return Unknown;
        var id = model.AsSpan(at);
        foreach (var (prefix, price) in Table)
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (id.Length == prefix.Length || !char.IsAsciiDigit(id[prefix.Length])))
                return price;
        return Unknown;
    }
}

/// <summary>
/// What one model of a session cost: <see cref="CostUsd"/> (always an estimate, null when unknown). Claude Code:
/// <see cref="SubagentCostUsd"/>, <see cref="SubagentCalls"/> and <see cref="SubagentFiles"/> are the subagents' part of it
/// (the rest is the main transcript's), and <see cref="Subagents"/> says the agent has subagents at all; <see cref="Tokens"/>
/// all of its tokens.
/// </summary>
internal readonly record struct ModelCost(string Model, string Name, double? CostUsd, int Calls,
    double? SubagentCostUsd = null, int SubagentCalls = 0, int SubagentFiles = 0, ModelTokens Tokens = default, bool Subagents = false)
{
    /// <summary>The main transcript's answers (Claude Code), or all of them.</summary>
    public int MainCalls => Calls - SubagentCalls;
}

/// <summary>A session's use per model turned into what each model cost, and the texts the views show for it.</summary>
internal static class ModelCosts
{
    /// <summary>Nano AIU in one AI credit, and what one credit costs (as Cli/AgentCli.cs's CopilotBilling).</summary>
    private const double NanoAiuPerCredit = 1e9, UsdPerCredit = 0.01;

    /// <summary>
    /// Each model's cost, the most expensive first. GitHub Copilot CLI: its AI credits as dollars. Claude Code: <paramref name="sessionTotalUsd"/>
    /// (the status line's total) split over the models in proportion to their tokens' list price (<see cref="ClaudePrices"/>),
    /// so the shares add up to it; without a total, the list price itself.
    /// </summary>
    public static List<ModelCost> Of(string agent, ModelUsageSnapshot usage, double? sessionTotalUsd)
    {
        var costs = agent == AgentSessionFiles.CopilotAgent ? Copilot(usage) : Claude(usage, sessionTotalUsd);
        costs.Sort(MostFirst);
        return costs;
    }

    /// <summary>The higher cost first, then more calls.</summary>
    private static int MostFirst(ModelCost a, ModelCost b)
    {
        int c = b.CostUsd.GetValueOrDefault().CompareTo(a.CostUsd.GetValueOrDefault());
        return c != 0 ? c : b.Calls.CompareTo(a.Calls);
    }

    private static List<ModelCost> Copilot(ModelUsageSnapshot usage) =>
    [
        .. usage.Models.Select(m => new ModelCost(m.Model, Name(m.Model, m.DisplayName),
            m.NanoAiu / NanoAiuPerCredit * UsdPerCredit, m.Calls, Tokens: m.Tokens)),
    ];

    private static List<ModelCost> Claude(ModelUsageSnapshot usage, double? sessionTotalUsd)
    {
        var weights = usage.Models.Select(m => ClaudePrices.For(m.Model).Cost(m.Tokens)).ToArray();
        double sum = weights.Sum();
        double? total = sessionTotalUsd is { } t && double.IsFinite(t) && t >= 0 ? t : null;
        var costs = new List<ModelCost>(usage.Models.Count);
        for (int i = 0; i < usage.Models.Count; i++)
        {
            var m = usage.Models[i];
            double? cost = Share(weights[i], sum, total, usage.Models.Count);
            costs.Add(new ModelCost(m.Model, Name(m.Model, m.DisplayName), cost, m.Calls, SubagentPart(m, cost, weights[i]),
                m.SubagentCalls, m.SubagentFiles, m.Tokens, Subagents: true));
        }
        return costs;
    }

    /// <summary>
    /// The subagents' part of a model's <paramref name="cost"/>: the same share of it as their tokens' list price is of the
    /// model's (<paramref name="weight"/>); by calls when the model's tokens cost nothing; null without subagents or a cost.
    /// </summary>
    private static double? SubagentPart(ModelTally m, double? cost, double weight)
    {
        if (cost is not { } c || m.SubagentCalls <= 0) return null;
        if (weight > 0) return c * ClaudePrices.For(m.Model).Cost(m.SubagentTokens) / weight;
        return m.Calls > 0 ? c * m.SubagentCalls / m.Calls : null;
    }

    /// <summary>A model's part of the total; its list price when there is no total; null when neither says anything.</summary>
    private static double? Share(double weight, double sum, double? total, int models)
    {
        if (total is not { } t) return sum > 0 ? weight : null;
        if (sum > 0) return t * weight / sum;
        return models == 1 ? t : null; // no tokens to weigh by: only a single model can take it all
    }

    /// <summary>
    /// A model's name for display: the agent's own when it has one, a Claude id as "Opus 5.5" ("claude-haiku-4-5-20251001"
    /// → "Haiku 4.5"), anything else as it is.
    /// </summary>
    public static string Name(string model, string? displayName = null)
    {
        if (displayName is { Length: > 0 }) return displayName;
        int at = model.IndexOf("claude-", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return model;
        string id = model[(at + "claude-".Length)..];
        int bracket = id.IndexOf('[');
        if (bracket >= 0) id = id[..bracket];
        string[] parts = id.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !char.IsAsciiLetter(parts[0][0])) return model; // an older "claude-3-5-sonnet" id
        var version = parts.Skip(1).TakeWhile(p => p.Length is > 0 and <= 2 && p.All(char.IsAsciiDigit));
        string family = char.ToUpperInvariant(parts[0][0]) + parts[0][1..];
        string v = string.Join('.', version);
        return v.Length > 0 ? $"{family} {v}" : family;
    }

    /// <summary>An estimated cost: "~$1.20" ("~$12" from ten dollars); "" when it isn't known.</summary>
    public static string Cost(double? costUsd) => costUsd is { } c && AgentUsage.Cost(c) is { } text ? "~" + text : "";

    /// <summary>
    /// Where a Claude Code model ran: "main", "2 subagents", "main · 1 subagent"; "" for an agent without subagents
    /// (GitHub Copilot CLI).
    /// </summary>
    public static string Where(ModelCost c)
    {
        if (!c.Subagents) return "";
        string subagents = c.SubagentFiles == 1 ? "1 subagent" : $"{c.SubagentFiles} subagents";
        if (c.SubagentCalls <= 0) return "main";
        return c.MainCalls > 0 ? $"main · {subagents}" : subagents;
    }

    /// <summary>A token count in short: "950", "34k", "1.2M".</summary>
    public static string TokenCount(long n)
    {
        var inv = CultureInfo.InvariantCulture;
        if (n >= 1_000_000) return (n / 1e6).ToString(n >= 10_000_000 ? "0" : "0.#", inv) + "M";
        if (n >= 1_000) return (n / 1e3).ToString(n >= 10_000 ? "0" : "0.#", inv) + "k";
        return n.ToString(inv);
    }

    /// <summary>Tokens in and out: "1.2M in · 34k out" (in counts the cached input too).</summary>
    public static string Tokens(ModelTokens t) => $"{TokenCount(t.Input + t.CacheWrite + t.CacheRead)} in · {TokenCount(t.Output)} out";

    /// <summary>"1 answer", "42 answers".</summary>
    public static string Answers(int n) => n == 1 ? "1 answer" : n.ToString(CultureInfo.InvariantCulture) + " answers";

    /// <summary>
    /// How a model was used, for the details: its tokens, then for Claude Code its answers in the main transcript and in
    /// subagents ("1.2M in · 34k out · main: 40 answers · subagents: 3 answers"), for another agent its calls ("· 7 calls").
    /// </summary>
    public static string Usage(ModelCost c)
    {
        var parts = new List<string>(3) { Tokens(c.Tokens) };
        if (!c.Subagents) parts.Add(c.Calls == 1 ? "1 call" : c.Calls.ToString(CultureInfo.InvariantCulture) + " calls");
        if (c.Subagents && c.MainCalls > 0) parts.Add("main: " + Answers(c.MainCalls));
        if (c.Subagents && c.SubagentCalls > 0) parts.Add("subagents: " + Answers(c.SubagentCalls));
        return string.Join(" · ", parts);
    }

    /// <summary>A time of day in local time, "09:12".</summary>
    public static string Clock(DateTime utc) => utc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The box's Fusion line: "Fusion → GPT-5.4 · 09:12" (without the time when the event had none).</summary>
    public static string FusionLine(FusionSwitch s, Func<string, string> name) =>
        s.AtUtc is { } at ? $"Fusion → {name(s.To)} · {Clock(at)}" : $"Fusion → {name(s.To)}";

    /// <summary>The details' switches shown, the last ones.</summary>
    public const int ShownSwitches = 3;

    /// <summary>
    /// The details' Switches line: "Fusion picked GPT-5.4 at 09:12, MAI Code 2 Flash at 10:05 (2 switches)", the last
    /// <see cref="ShownSwitches"/>; null when Fusion never switched.
    /// </summary>
    public static string? Switches(FusionHistory? fusion, Func<string, string> name)
    {
        if (fusion is not { Switches: > 0 } f || f.Recent.Count == 0) return null;
        var picks = f.Recent.Skip(Math.Max(0, f.Recent.Count - ShownSwitches))
            .Select(s => s.AtUtc is { } at ? $"{name(s.To)} at {Clock(at)}" : name(s.To));
        string count = f.Switches == 1 ? "1 switch" : $"{f.Switches.ToString(CultureInfo.InvariantCulture)} switches";
        return $"Fusion picked {string.Join(", ", picks)} ({count})";
    }

    /// <summary>A model id's name as the session's models show it (their display name), for the Fusion texts.</summary>
    public static Func<string, string> Names(ModelUsageSnapshot usage) =>
        id => Name(id, usage.Models.FirstOrDefault(m => m.Model == id)?.DisplayName);
}
