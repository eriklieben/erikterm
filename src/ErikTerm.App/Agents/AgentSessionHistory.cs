using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ErikTerm.App.Agents;

/// <summary>One past coding-agent session as the session browser lists it: metadata only, never the conversation.</summary>
/// <param name="Agent">The agent's id (claude-code, copilot-cli): what <see cref="AgentResume.Command"/> takes.</param>
/// <param name="Id">The session id its resume command takes.</param>
/// <param name="Directory">Where it ran, and where it resumes.</param>
/// <param name="Title">
/// The title the agent keeps as metadata (Claude Code: a /rename title, else its generated title, else a summary record;
/// Copilot CLI: its session name), or null.
/// </param>
/// <param name="Model">The model it last used, when the agent records that outside the conversation, else null.</param>
/// <param name="StartedUtc">When it started (its first record's time), else its file's time.</param>
/// <param name="UpdatedUtc">When it was last written.</param>
/// <param name="File">The agent's file for it.</param>
internal sealed record PastSession(string Agent, string Id, string Directory, string? Title, string? Model, DateTime StartedUtc, DateTime UpdatedUtc, string File)
{
    /// <summary>The git repository it ran in (its common .git folder, the same for every worktree), or null; set by the scan.</summary>
    public string? RepoKey { get; init; }

    /// <summary>Its directory no longer exists (a removed worktree): it can't be resumed there.</summary>
    public bool DirectoryGone { get; init; }

    /// <summary>
    /// The agent's folder it was found in when that isn't the one the agent uses by default (another profile:
    /// <c>~/.claude-work</c>, <c>~/.copilot-work</c>), so it resumes with CLAUDE_CONFIG_DIR or COPILOT_HOME set; else null.
    /// </summary>
    public string? Home { get; init; }

    /// <summary>The name it has in its agent team, for a Claude Code session started as a teammate; else null.</summary>
    public string? Teammate { get; init; }
}

/// <summary>
/// Reads a past session's metadata from the files the agents keep, without reading the conversation:
/// <list type="bullet">
/// <item>Claude Code: <c>~/.claude/projects/&lt;folder&gt;/&lt;id&gt;.jsonl</c>, one JSON record per line. Only the first
/// <see cref="HeadBytes"/> and the last <see cref="TailBytes"/> are read (transcripts reach hundreds of MB). Of each record
/// only <c>type</c>, <c>cwd</c>, <c>timestamp</c>, the title records (<c>custom-title</c>, <c>ai-title</c>, <c>summary</c>)
/// the model (<c>requestedModel</c>, <c>message.model</c>) and a teammate's name (<c>agentName</c>, <c>teamName</c>) are taken; everything else, the message content included,
/// is skipped by the JSON reader without being turned into strings.</item>
/// <item>GitHub Copilot CLI (1.0.107): <c>~/.copilot/session-state/&lt;id&gt;/workspace.yaml</c> (<c>id</c>, <c>cwd</c>,
/// <c>client_name</c>, <c>last_client_name</c>, <c>name</c> (its title, generated unless <c>user_named</c>),
/// <c>user_named</c>, <c>summary_count</c>, <c>fork_count</c>, <c>created_at</c>, <c>updated_at</c>); of these only
/// <c>cwd</c>, <c>name</c> and the times are used, plus the time <c>events.jsonl</c> was last written. The events are never
/// opened.</item>
/// </list>
/// </summary>
internal static class PastSessionFiles
{
    public const int HeadBytes = 16 * 1024, TailBytes = 96 * 1024;
    public const int MaxTitleChars = 200;
    public const int MaxWorkspaceBytes = 64 * 1024;
    private const string SyntheticModel = "<synthetic>";

    /// <summary>What a Claude Code transcript's records say, filled from its head and then its tail (later records win).</summary>
    internal sealed class ClaudeFacts
    {
        public string? Cwd, Model, CustomTitle, AiTitle, Summary, Teammate;
        public DateTime? FirstTimestamp;

        /// <summary>A title the user gave (/rename) before one Claude Code made, before an old-style summary record.</summary>
        public string? Title => CustomTitle ?? AiTitle ?? Summary;
    }

    /// <summary>One record's fields that matter; the rest is skipped.</summary>
    private struct ClaudeRecord
    {
        public string? Type, Cwd, Timestamp, AiTitle, CustomTitle, Summary, Model, MessageModel, AgentName, TeamName;

        public readonly void ApplyTo(ClaudeFacts facts)
        {
            if (facts.Cwd is null && Cwd is { Length: > 0 }) facts.Cwd = Cwd;
            if (facts.FirstTimestamp is null && ParseTime(Timestamp) is { } at) facts.FirstTimestamp = at;
            // Without a team it isn't a teammate's name: an agent-name record repeats the session's title.
            if (TeamName is { Length: > 0 }) facts.Teammate ??= CleanTitle(AgentName);
            switch (Type)
            {
                case "custom-title": facts.CustomTitle = CleanTitle(CustomTitle) ?? facts.CustomTitle; break;
                case "ai-title": facts.AiTitle = CleanTitle(AiTitle) ?? facts.AiTitle; break;
                case "summary": facts.Summary = CleanTitle(Summary) ?? facts.Summary; break;
                case "assistant": facts.Model = UsableModel(Model) ?? UsableModel(MessageModel) ?? facts.Model; break;
            }
        }

        private static string? UsableModel(string? model) => model is { Length: > 0 and <= 100 } && model != SyntheticModel ? model : null;
    }

    /// <summary>
    /// The records in <paramref name="chunk"/>, one per line. <paramref name="startsMidLine"/>: the chunk was cut from the
    /// middle of the file, so its first line is a piece and is dropped. A cut-off last line doesn't parse and is ignored.
    /// </summary>
    public static void ReadClaudeChunk(ReadOnlySpan<byte> chunk, bool startsMidLine, ClaudeFacts facts)
    {
        if (startsMidLine)
        {
            int first = chunk.IndexOf((byte)'\n');
            chunk = first < 0 ? default : chunk[(first + 1)..];
        }
        while (!chunk.IsEmpty)
        {
            int nl = chunk.IndexOf((byte)'\n');
            var line = nl < 0 ? chunk : chunk[..nl];
            chunk = nl < 0 ? default : chunk[(nl + 1)..];
            if (line.Length > 1) ReadClaudeRecord(line, facts);
        }
    }

    private static void ReadClaudeRecord(ReadOnlySpan<byte> line, ClaudeFacts facts)
    {
        var record = new ClaudeRecord();
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                ReadClaudeField(ref reader, ref record);
            if (reader.TokenType != JsonTokenType.EndObject) return;
        }
        catch (JsonException)
        {
            return; // a cut-off or malformed line
        }
        record.ApplyTo(facts);
    }

    private static void ReadClaudeField(ref Utf8JsonReader reader, ref ClaudeRecord record)
    {
        if (reader.ValueTextEquals("type"u8)) record.Type = NextString(ref reader);
        else if (reader.ValueTextEquals("cwd"u8)) record.Cwd = NextString(ref reader);
        else if (reader.ValueTextEquals("timestamp"u8)) record.Timestamp = NextString(ref reader);
        else if (reader.ValueTextEquals("aiTitle"u8)) record.AiTitle = NextString(ref reader);
        else if (reader.ValueTextEquals("customTitle"u8)) record.CustomTitle = NextString(ref reader);
        else if (reader.ValueTextEquals("summary"u8)) record.Summary = NextString(ref reader);
        else if (reader.ValueTextEquals("agentName"u8)) record.AgentName = NextString(ref reader);
        else if (reader.ValueTextEquals("teamName"u8)) record.TeamName = NextString(ref reader);
        else if (reader.ValueTextEquals("requestedModel"u8)) record.Model = NextString(ref reader);
        else if (reader.ValueTextEquals("message"u8)) record.MessageModel = ReadMessageModel(ref reader);
        else SkipValue(ref reader);
    }

    /// <summary>The <c>model</c> of an assistant record's message; its content is skipped unread.</summary>
    private static string? ReadMessageModel(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return null;
        }
        string? model = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("model"u8)) model = NextString(ref reader);
            else SkipValue(ref reader);
        }
        return model;
    }

    private static string? NextString(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    private static void SkipValue(ref Utf8JsonReader reader)
    {
        reader.Read();
        reader.Skip();
    }

    private static DateTime? ParseTime(string? text) =>
        text is { Length: > 0 } && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? t : null;

    /// <summary>A title fit for one line: control characters and runs of white space become one space, at most <see cref="MaxTitleChars"/>; null when nothing is left.</summary>
    public static string? CleanTitle(string? title)
    {
        if (title is null) return null;
        var sb = new StringBuilder(Math.Min(title.Length, MaxTitleChars));
        bool space = false;
        foreach (char c in title)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = sb.Length > 0; continue; }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
            if (sb.Length >= MaxTitleChars) break;
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>A Claude Code transcript's session, or null when it isn't one (an id that isn't usable, no directory recorded).</summary>
    public static PastSession? ReadClaude(string file, long size, DateTime writtenUtc)
    {
        string id = Path.GetFileNameWithoutExtension(file);
        if (!AgentResume.IsSessionId(id)) return null;
        var facts = new ClaudeFacts();
        using (var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (size <= HeadBytes + TailBytes)
            {
                ReadPart(handle, 0, (int)size, facts, startsMidLine: false);
            }
            else
            {
                ReadPart(handle, 0, HeadBytes, facts, startsMidLine: false);
                ReadPart(handle, size - TailBytes, TailBytes, facts, startsMidLine: true);
            }
        }
        if (facts.Cwd is null) return null;
        return new PastSession(AgentSessionFiles.ClaudeAgent, id, facts.Cwd, facts.Title, facts.Model, facts.FirstTimestamp ?? writtenUtc, writtenUtc, file) { Teammate = facts.Teammate };
    }

    private static void ReadPart(Microsoft.Win32.SafeHandles.SafeFileHandle handle, long offset, int length, ClaudeFacts facts, bool startsMidLine)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
        try
        {
            int filled = 0;
            while (filled < length)
            {
                int n = RandomAccess.Read(handle, buffer.AsSpan(filled, length - filled), offset + filled);
                if (n <= 0) break;
                filled += n;
            }
            ReadClaudeChunk(buffer.AsSpan(0, filled), startsMidLine, facts);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// A Copilot CLI session from its <c>workspace.yaml</c>: the id is the folder's name (what the lock files and
    /// <c>--resume</c> use); null without a usable id or a directory.
    /// </summary>
    public static PastSession? ReadCopilot(string id, string workspaceYaml, string file, DateTime writtenUtc)
    {
        if (!AgentResume.IsSessionId(id)) return null;
        var fields = TopLevelYaml(workspaceYaml);
        string? cwd = fields.GetValueOrDefault("cwd") is { Length: > 0 } c ? c : fields.GetValueOrDefault("git_root"); // git_root: older versions, if any
        if (cwd is not { Length: > 0 }) return null;
        var started = ParseTime(fields.GetValueOrDefault("created_at")) ?? writtenUtc;
        var updated = ParseTime(fields.GetValueOrDefault("updated_at")) is { } u && u > writtenUtc ? u : writtenUtc;
        string? title = CleanTitle(fields.GetValueOrDefault("name")) ?? CleanTitle(fields.GetValueOrDefault("summary"));
        return new PastSession(AgentSessionFiles.CopilotAgent, id, cwd, title, null, started, updated, file);
    }

    /// <summary>
    /// The top-level <c>key: value</c> pairs of a small YAML file: plain, single- and double-quoted scalars, and a block
    /// scalar (<c>|</c>, <c>&gt;</c>) as its lines joined by spaces. Nested mappings and lists are passed over.
    /// </summary>
    public static Dictionary<string, string> TopLevelYaml(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] lines = text.Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i++].TrimEnd('\r');
            int colon = line.IndexOf(':');
            if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line[0] is '#' or '-' || colon <= 0) continue;
            string key = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (value.StartsWith('|') || value.StartsWith('>'))
            {
                var block = new List<string>();
                while (i < lines.Length && (lines[i].Length == 0 || char.IsWhiteSpace(lines[i][0]))) block.Add(lines[i++].Trim());
                fields[key] = string.Join(' ', block.Where(b => b.Length > 0));
            }
            else fields[key] = Scalar(value);
        }
        return fields;
    }

    private static string Scalar(string value)
    {
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(value, AgentSessionJsonContext.Default.String) ?? ""; }
            catch (JsonException) { return value[1..^1]; }
        }
        int comment = value.IndexOf(" #", StringComparison.Ordinal);
        return comment >= 0 ? value[..comment].TrimEnd() : value;
    }

    /// <summary>
    /// The git repository a directory is in: the nearest <c>.git</c> folder up from it, or for a worktree (a <c>.git</c>
    /// file pointing at <c>&lt;repo&gt;/.git/worktrees/&lt;name&gt;</c>) the main repository's <c>.git</c>, so a repository
    /// and its worktrees share one key. Null outside a repository, or when it can't be read.
    /// </summary>
    public static string? RepoKey(string directory)
    {
        try
        {
            for (string? d = Path.GetFullPath(directory); d is not null; d = Path.GetDirectoryName(d))
            {
                string git = Path.Combine(d, ".git");
                if (System.IO.Directory.Exists(git)) return git;
                if (System.IO.File.Exists(git)) return LinkedGitDir(git, d);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // not readable: no repository
        }
        return null;
    }

    private static string? LinkedGitDir(string gitFile, string worktree)
    {
        // A worktree's .git file is one short line; the folder supplies it, so it is read as any such file (a regular file, with a limit).
        string? line = Prompt.GitLines.Read(gitFile, maxBytes: 4096).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
        if (line is null) return null;
        string target = Path.GetFullPath(Path.Combine(worktree, line["gitdir:".Length..].Trim()))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? parent = Path.GetDirectoryName(target);
        return parent is not null && Path.GetFileName(parent) == "worktrees" ? Path.GetDirectoryName(parent) : target;
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class AgentSessionJsonContext : System.Text.Json.Serialization.JsonSerializerContext;

/// <summary>
/// Every past Claude Code and GitHub Copilot CLI session on this machine, for the session browser. A scan runs off the UI
/// thread (<see cref="ScanAsync"/>); each file is read again only when its time or size changed since the last scan, so
/// opening the browser again costs a directory listing and a stat per session. One catalog serves every window.
/// </summary>
internal sealed class AgentSessionCatalog(IReadOnlyList<string> claudeHomes, IReadOnlyList<string> copilotHomes)
{
    /// <summary>The catalog of one Claude Code folder and one Copilot CLI folder.</summary>
    public AgentSessionCatalog(string claudeHome, string copilotHome) : this([claudeHome], [copilotHome]) { }

    private readonly record struct Entry(DateTime WrittenUtc, long Size, PastSession? Session);

    private static AgentSessionCatalog? s_process;

    /// <summary>The catalog of this machine's agents' folders (main thread).</summary>
    public static AgentSessionCatalog Process => s_process ??= new AgentSessionCatalog(AgentSessionFiles.ClaudeHomes(), AgentSessionFiles.CopilotHomes());

    private readonly Lock _gate = new();
    private Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private Task<IReadOnlyList<PastSession>>? _running;

    /// <summary>The last scan's sessions, newest first (empty before the first scan finished).</summary>
    public IReadOnlyList<PastSession> Last { get; private set; } = [];

    /// <summary>How many files the last scan had to read (the others came from the cache).</summary>
    public int FilesRead { get; private set; }

    /// <summary>A scan in the background; one already running is shared (main thread).</summary>
    public Task<IReadOnlyList<PastSession>> ScanAsync()
    {
        if (_running is { IsCompleted: false } running) return running;
        return _running = Task.Run(Scan);
    }

    /// <summary>Every session, newest first. Any thread; scans don't overlap.</summary>
    public IReadOnlyList<PastSession> Scan()
    {
        lock (_gate)
        {
            var next = new Dictionary<string, Entry>(_cache.Count, StringComparer.Ordinal);
            var found = new List<PastSession>(_cache.Count);
            int read = 0;
            for (int i = 0; i < claudeHomes.Count; i++) ScanClaude(claudeHomes[i], i == 0 ? null : claudeHomes[i], next, found, ref read);
            for (int i = 0; i < copilotHomes.Count; i++) ScanCopilot(copilotHomes[i], i == 0 ? null : copilotHomes[i], next, found, ref read);
            _cache = next; // files that are gone drop out
            FilesRead = read;
            var places = new Dictionary<string, (string? Repo, bool Gone)>(StringComparer.Ordinal);
            var sessions = found.Select(s => Place(s, places)).OrderByDescending(s => s.UpdatedUtc).ToList();
            Last = sessions;
            return sessions;
        }
    }

    /// <summary>The session with its repository and whether its directory still exists (looked up once per directory per scan).</summary>
    private static PastSession Place(PastSession s, Dictionary<string, (string? Repo, bool Gone)> places)
    {
        if (!places.TryGetValue(s.Directory, out var place))
            places[s.Directory] = place = (PastSessionFiles.RepoKey(s.Directory), !Directory.Exists(s.Directory));
        return s.RepoKey == place.Repo && s.DirectoryGone == place.Gone ? s : s with { RepoKey = place.Repo, DirectoryGone = place.Gone };
    }

    private void ScanClaude(string claudeHome, string? profileHome, Dictionary<string, Entry> next, List<PastSession> found, ref int read)
    {
        var projects = new DirectoryInfo(Path.Combine(claudeHome, "projects"));
        if (!projects.Exists) return;
        try
        {
            foreach (var folder in projects.EnumerateDirectories())
                foreach (var file in folder.EnumerateFiles("*.jsonl"))
                    Take(file, next, found, ref read, () => InHome(PastSessionFiles.ReadClaude(file.FullName, file.Length, file.LastWriteTimeUtc), profileHome));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a folder went away or can't be listed: what was found so far stands
        }
    }

    private void ScanCopilot(string copilotHome, string? profileHome, Dictionary<string, Entry> next, List<PastSession> found, ref int read)
    {
        var state = new DirectoryInfo(Path.Combine(copilotHome, "session-state"));
        if (!state.Exists) return;
        try
        {
            foreach (var folder in state.EnumerateDirectories())
            {
                var workspace = new FileInfo(Path.Combine(folder.FullName, "workspace.yaml"));
                if (!workspace.Exists || workspace.Length > PastSessionFiles.MaxWorkspaceBytes) continue;
                var events = new FileInfo(Path.Combine(folder.FullName, "events.jsonl"));
                var written = events.Exists && events.LastWriteTimeUtc > workspace.LastWriteTimeUtc ? events.LastWriteTimeUtc : workspace.LastWriteTimeUtc;
                Take(workspace, next, found, ref read,
                    () => InHome(PastSessionFiles.ReadCopilot(folder.Name, File.ReadAllText(workspace.FullName), workspace.FullName, workspace.LastWriteTimeUtc), profileHome), written);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // as for Claude Code
        }
    }

    private static PastSession? InHome(PastSession? session, string? profileHome) =>
        session is null || profileHome is null ? session : session with { Home = profileHome };

    /// <summary>The file's session, from the cache when its time and size are the same; <paramref name="updated"/> moves its last-active time later.</summary>
    private void Take(FileInfo file, Dictionary<string, Entry> next, List<PastSession> found, ref int read, Func<PastSession?> parse, DateTime? updated = null)
    {
        PastSession? session;
        if (_cache.TryGetValue(file.FullName, out var cached) && cached.WrittenUtc == file.LastWriteTimeUtc && cached.Size == file.Length)
        {
            session = cached.Session;
        }
        else
        {
            read++;
            try { session = parse(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // gone or locked: tried again next time
            }
        }
        next[file.FullName] = new Entry(file.LastWriteTimeUtc, file.Length, session);
        if (session is null) return;
        found.Add(updated is { } at && at > session.UpdatedUtc ? session with { UpdatedUtc = at } : session);
    }
}
