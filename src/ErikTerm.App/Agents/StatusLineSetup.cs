using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Agents;

/// <summary>A coding agent whose settings can run erikterm's status line, and its settings file.</summary>
internal sealed record StatusLineAgent(string Id, string Name, string HomeVariable, string HomeFolder)
{
    public static readonly StatusLineAgent Claude = new(AgentSessionFiles.ClaudeAgent, "Claude Code", "CLAUDE_CONFIG_DIR", ".claude");
    public static readonly StatusLineAgent Copilot = new(AgentSessionFiles.CopilotAgent, "Copilot CLI", "COPILOT_HOME", ".copilot");
    public static readonly StatusLineAgent[] All = [Claude, Copilot];

    /// <summary>The agent with this id ("claude-code", "copilot-cli"), or null.</summary>
    public static StatusLineAgent? ById(string? id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>Its settings.json: in $CLAUDE_CONFIG_DIR or $COPILOT_HOME when set, else in ~/.claude or ~/.copilot.</summary>
    public string SettingsPath(Func<string, string?> env, string home) =>
        Path.Combine(env(HomeVariable) is { Length: > 0 } dir ? dir : Path.Combine(home, HomeFolder), "settings.json");
}

/// <summary>What an agent's settings say about its status line.</summary>
internal enum StatusLineState
{
    /// <summary>No statusLine (or no settings file yet).</summary>
    NotSetUp,
    /// <summary>The command runs <c>erikterm cli statusline</c>, on its own or wrapping another.</summary>
    SetUp,
    /// <summary>Another status line (a prompt theme, a script): set-up wraps it with --passthrough.</summary>
    Other,
    /// <summary>The file can't be read or changed safely (not JSON, comments, a statusLine that isn't a command); <see cref="StatusLineCheck.Problem"/> says why.</summary>
    Unusable,
}

/// <summary>An agent's settings file as found: its state, the status line command there is, or why it can't be changed.</summary>
internal sealed record StatusLineCheck(StatusLineAgent Agent, string Path, StatusLineState State, string? Command = null, string? Problem = null)
{
    /// <summary>Set-up would change the file: there is no status line of erikterm's yet, and the file can be changed.</summary>
    public bool CanSetUp => State is StatusLineState.NotSetUp or StatusLineState.Other;
}

/// <summary>What <see cref="StatusLineSetup.Apply"/> did (or, dry, would do) to one agent's settings.</summary>
internal sealed record StatusLineResult(StatusLineCheck Check, bool Changed, string Message, bool Failed = false, string? NewCommand = null);

/// <summary>
/// Sets up erikterm's status line in Claude Code's and GitHub Copilot CLI's settings.json, and takes it out again. With
/// no status line it adds <c>erikterm cli statusline</c>; another one keeps working inside it (<c>--passthrough</c>, quoted
/// for the shell the agents run it with: /bin/sh, on Windows cmd.exe). Every other key stays as it was, in its place; the
/// file is written indented and atomically, with a backup of the first version erikterm changed. A file that doesn't
/// parse as plain JSON (comments, trailing commas) is never written.
/// </summary>
internal static partial class StatusLineSetup
{
    public const string BackupSuffix = ".erikterm-backup";
    public const string Subcommand = "cli statusline";
    private const string StatusLineKey = "statusLine";
    private const string CommandKey = "command";
    private const string PassthroughFlag = "--passthrough";
    private const int MaxFileBytes = 1 << 20;

    // erikterm (a name or a path, perhaps quoted, perhaps erikterm.exe, ErikTerm.App or an .AppImage), "cli", an optional
    // --socket, then "statusline".
    [GeneratedRegex("""(?:^|[\s"'\\/])erikterm[\w.-]*["']?\s+cli\s+(?:--socket(?:=|\s+)\S+\s+)?statusline(?=\s|$)""", RegexOptions.IgnoreCase)]
    private static partial Regex OursPattern();

    /// <summary>Whether the command runs erikterm's status line, in any form (a full path, --passthrough).</summary>
    public static bool IsOurs(string? command) => command is not null && OursPattern().IsMatch(command);

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>The agent's settings file and what it says; no file reads as not set up.</summary>
    public static StatusLineCheck Inspect(StatusLineAgent agent, string path)
    {
        string? text;
        try
        {
            if (!File.Exists(path)) return new(agent, path, StatusLineState.NotSetUp);
            if (new FileInfo(path).Length > MaxFileBytes) return new(agent, path, StatusLineState.Unusable, Problem: "it is larger than 1 MB");
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(agent, path, StatusLineState.Unusable, Problem: $"it can't be read ({ex.Message})");
        }
        return Inspect(agent, path, text, out _);
    }

    /// <summary>What <paramref name="text"/> (a settings file's content) says; <paramref name="root"/> is it parsed, or null when unusable.</summary>
    public static StatusLineCheck Inspect(StatusLineAgent agent, string path, string text, out JsonObject? root)
    {
        root = null;
        if (Parse(text, out var parsed) is { } problem) return new(agent, path, StatusLineState.Unusable, Problem: problem);
        root = parsed;
        if (root is null || root[StatusLineKey] is not { } node) return new(agent, path, StatusLineState.NotSetUp);
        if (node is not JsonObject line || line[CommandKey] is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            root = null;
            return new(agent, path, StatusLineState.Unusable, Problem: "its statusLine isn't a command");
        }
        string command = value.GetValue<string>();
        return new(agent, path, IsOurs(command) ? StatusLineState.SetUp : StatusLineState.Other, command);
    }

    /// <summary>
    /// The text as a JSON object (null for an empty file); a reason when it isn't one, or has comments or trailing commas,
    /// which writing it back would lose.
    /// </summary>
    private static string? Parse(string text, out JsonObject? root)
    {
        root = null;
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow });
            if (node is JsonObject o) { root = o; return null; }
            return "it isn't a JSON object";
        }
        catch (JsonException)
        {
            return Lenient(text)
                ? "it has comments or trailing commas, which erikterm would lose: add the status line by hand"
                : "it isn't valid JSON";
        }
    }

    private static bool Lenient(string text)
    {
        try
        {
            JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return true;
        }
        catch (JsonException) { return false; }
    }

    // ---- Changing ---------------------------------------------------------------------------------

    /// <summary>
    /// The status line command set-up writes: <paramref name="erikterm"/> <c>cli statusline</c>, wrapping
    /// <paramref name="theirs"/> with <c>--passthrough</c> when there is one.
    /// </summary>
    public static string Wrap(string erikterm, string? theirs, bool windows)
    {
        string ours = $"{erikterm} {Subcommand}";
        return string.IsNullOrWhiteSpace(theirs) ? ours : $"{ours} {PassthroughFlag} {ShellQuote.Quote(theirs, windows)}";
    }

    /// <summary>The command a status line of erikterm's wraps (its --passthrough), or null when it wraps none.</summary>
    public static string? Unwrap(string command, bool windows)
    {
        var m = OursPattern().Match(command);
        if (!m.Success) return null;
        string rest = command[(m.Index + m.Length)..];
        int at = rest.IndexOf(PassthroughFlag, StringComparison.Ordinal);
        if (at < 0) return null;
        rest = rest[(at + PassthroughFlag.Length)..];
        if (rest.StartsWith('=')) rest = rest[1..];
        string? theirs = ShellQuote.FirstWord(rest.TrimStart(), windows);
        return string.IsNullOrEmpty(theirs) ? null : theirs;
    }

    /// <summary>
    /// The settings with erikterm's status line in (<paramref name="uninstall"/>: out again); null when there is nothing to
    /// change. The root may be null (no file yet).
    /// </summary>
    public static string? Change(JsonObject? root, StatusLineCheck check, string erikterm, bool windows, bool uninstall, out string? newCommand, string newline = "\n")
    {
        root ??= new JsonObject();
        bool changed = uninstall ? TakeOut(root, check, windows, out newCommand) : PutIn(root, check, erikterm, windows, out newCommand);
        return changed ? Write(root, newline) : null;
    }

    /// <summary>Takes erikterm's status line out of <paramref name="root"/>, putting back the one it wrapped; false when there is none.</summary>
    private static bool TakeOut(JsonObject root, StatusLineCheck check, bool windows, out string? newCommand)
    {
        newCommand = null;
        if (check.State != StatusLineState.SetUp || root[StatusLineKey] is not JsonObject mine) return false;
        if (Unwrap(check.Command!, windows) is { } theirs) mine[CommandKey] = newCommand = theirs;
        else root.Remove(StatusLineKey);
        return true;
    }

    /// <summary>Puts erikterm's status line in <paramref name="root"/>, wrapping the agent's own; false when it can't be set up.</summary>
    private static bool PutIn(JsonObject root, StatusLineCheck check, string erikterm, bool windows, out string? newCommand)
    {
        newCommand = null;
        if (!check.CanSetUp) return false;
        newCommand = Wrap(erikterm, check.Command, windows);
        if (root[StatusLineKey] is JsonObject line)
        {
            if (line["type"] is null) line["type"] = "command";
            line[CommandKey] = newCommand;
        }
        else root[StatusLineKey] = new JsonObject { ["type"] = "command", [CommandKey] = newCommand };
        return true;
    }

    /// <summary>The settings indented by two spaces, with characters such as ' and &amp; left as they are.</summary>
    public static string Write(JsonObject root, string newline = "\n")
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = newline }))
            root.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.ToArray()) + newline;
    }

    /// <summary>
    /// Sets up (or, <paramref name="uninstall"/>, takes out) erikterm's status line in the agent's settings file; with
    /// <paramref name="dryRun"/> only says what it would do. The first time erikterm changes a file it keeps a copy
    /// next to it (settings.json.erikterm-backup).
    /// </summary>
    public static StatusLineResult Apply(StatusLineAgent agent, string path, string erikterm, bool windows, bool uninstall, bool dryRun)
    {
        string text = "";
        bool exists;
        try
        {
            exists = File.Exists(path);
            if (exists && new FileInfo(path).Length > MaxFileBytes) return Unusable(new(agent, path, StatusLineState.Unusable, Problem: "it is larger than 1 MB"));
            if (exists) text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unusable(new(agent, path, StatusLineState.Unusable, Problem: $"it can't be read ({ex.Message})"));
        }
        var check = Inspect(agent, path, text, out var root);
        if (check.State == StatusLineState.Unusable) return Unusable(check);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (Change(root, check, erikterm, windows, uninstall, out string? command, newline) is not { } updated)
            return new(check, false, Unchanged(check, uninstall));
        if (dryRun) return new(check, false, "would " + Describe(check, uninstall, command, done: false), NewCommand: command);
        try
        {
            if (exists && !File.Exists(path + BackupSuffix)) File.Copy(path, path + BackupSuffix);
            KeepMode(path, exists, () => PreferencesStore.WriteAtomic(path, updated));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(check, false, $"couldn't write it: {ex.Message}", Failed: true);
        }
        return new(check, true, Describe(check, uninstall, command, done: true), NewCommand: command);
    }

    /// <summary>Runs <paramref name="write"/>, then gives the file back the permissions it had (the write makes it 0600).</summary>
    private static void KeepMode(string path, bool exists, Action write)
    {
        if (OperatingSystem.IsWindows() || !exists)
        {
            write();
            return;
        }
        var mode = File.GetUnixFileMode(path);
        write();
        File.SetUnixFileMode(path, mode);
    }

    private static StatusLineResult Unusable(StatusLineCheck check) => new(check, false, $"left alone: {check.Problem}", Failed: true);

    private static string Unchanged(StatusLineCheck check, bool uninstall) => (uninstall, check.State) switch
    {
        (false, _) => "already runs erikterm's status line",
        (true, StatusLineState.Other) => "has no status line of erikterm's (its own is left alone)",
        _ => "has no status line of erikterm's",
    };

    /// <summary>"added erikterm's status line: …", or as <paramref name="done"/> is false "add erikterm's status line: …".</summary>
    private static string Describe(StatusLineCheck check, bool uninstall, string? command, bool done)
    {
        if (uninstall && command is null) return (done ? "removed" : "remove") + " erikterm's status line";
        if (uninstall) return $"put back your status line: {command}";
        if (check.State == StatusLineState.Other) return $"{(done ? "wrapped" : "wrap")} your status line: {command}";
        return $"{(done ? "added" : "add")} erikterm's status line: {command}";
    }

    // ---- erikterm's own command -------------------------------------------------------------------

    /// <summary>
    /// How the agents should start erikterm: "erikterm" when that name on PATH is this program, else this program's full
    /// path (an AppImage's own file rather than its temporary mount), quoted when it has spaces.
    /// </summary>
    public static string ErikTermCommand(Func<string, string?> env, string? processPath, bool windows)
    {
        string? self = env("APPIMAGE") is { Length: > 0 } image ? image : processPath;
        if (self is null) return "erikterm";
        if (OnPath(env, windows) is { } found && SameFile(found, self)) return "erikterm";
        return ShellQuote.NeedsQuotes(self, windows) ? ShellQuote.Quote(self, windows) : self;
    }

    private static string? OnPath(Func<string, string?> env, bool windows)
    {
        string name = windows ? "erikterm.exe" : "erikterm";
        foreach (string dir in (env("PATH") ?? "").Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir.Trim('"'), name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static bool SameFile(string a, string b)
    {
        try { return string.Equals(Resolve(a), Resolve(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Resolve(string path) =>
        new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
}

/// <summary>
/// Quoting one word for the shell an agent runs its status line with, and reading it back: /bin/sh (single quotes,
/// a ' as '\''), and on Windows cmd.exe, which hands the program its command line as typed: double quotes with the
/// C runtime's backslash rules, and a ^ before each of cmd's &amp; | &lt; &gt; ^ that cmd would see outside quotes.
/// cmd still expands %VARIABLES% anywhere, as it did in the original command.
/// </summary>
internal static class ShellQuote
{
    private const string CmdSpecial = "&|<>^";

    public static bool NeedsQuotes(string word, bool windows) =>
        word.Length == 0 || word.Any(c => char.IsWhiteSpace(c) || (windows ? c is '"' || CmdSpecial.Contains(c) : "'\"\\$`!*?[]{}()<>|&;#~".Contains(c)));

    public static string Quote(string word, bool windows) => windows ? Cmd(word) : "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>The first word of <paramref name="text"/> as the shell would pass it on; null when there is none.</summary>
    public static string? FirstWord(string text, bool windows)
    {
        if (text.Length == 0) return null;
        return windows ? FirstCmdWord(text) : FirstShWord(text);
    }

    private static string Cmd(string word)
    {
        var argv = new StringBuilder("\"");
        int i = 0;
        while (i < word.Length)
        {
            int slashes = 0;
            while (i < word.Length && word[i] == '\\') { slashes++; i++; }
            if (i == word.Length) { argv.Append('\\', slashes * 2); break; }
            if (word[i] == '"') argv.Append('\\', slashes * 2 + 1).Append('"');
            else argv.Append('\\', slashes).Append(word[i]);
            i++;
        }
        argv.Append('"');
        // cmd.exe's view: each " turns its quoting on or off; outside it, its special characters need a ^.
        var line = new StringBuilder(argv.Length + 8);
        bool quoted = false;
        foreach (char c in argv.ToString())
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && CmdSpecial.Contains(c)) line.Append('^');
            line.Append(c);
        }
        return line.ToString();
    }

    /// <summary>cmd.exe's carets taken out (outside its quotes), then the first argument by the C runtime's rules.</summary>
    private static string FirstCmdWord(string text) => FirstCrtArg(StripCarets(text));

    /// <summary>The command line as cmd.exe passes it on: a ^ outside its quotes takes the next character as is.</summary>
    private static string StripCarets(string text)
    {
        var line = new StringBuilder(text.Length);
        bool cmdQuoted = false;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '"') cmdQuoted = !cmdQuoted;
            else if (c == '^' && !cmdQuoted && i + 1 < text.Length)
            {
                i++;
                c = text[i];
            }
            line.Append(c);
            i++;
        }
        return line.ToString();
    }

    /// <summary>The first argument by the C runtime's rules: 2n backslashes before a " are n and a quote, 2n+1 are n and a literal ".</summary>
    private static string FirstCrtArg(string s)
    {
        var word = new StringBuilder();
        bool quoted = false;
        int i = 0;
        while (i < s.Length)
        {
            int slashes = 0;
            while (i < s.Length && s[i] == '\\') { slashes++; i++; }
            if (i < s.Length && s[i] == '"')
            {
                word.Append('\\', slashes / 2);
                if (slashes % 2 == 1) word.Append('"');
                else quoted = !quoted;
                i++;
                continue;
            }
            word.Append('\\', slashes);
            if (i == s.Length || (!quoted && char.IsWhiteSpace(s[i]))) break;
            word.Append(s[i]);
            i++;
        }
        return word.ToString();
    }

    /// <summary>The first word as /bin/sh reads it: '…' as is, "…" with \ before $ ` " \, a \ outside quotes taking the next character.</summary>
    private static string FirstShWord(string text)
    {
        var word = new StringBuilder();
        int i = 0;
        while (i < text.Length && !char.IsWhiteSpace(text[i]))
        {
            char c = text[i];
            if (c == '\'') i = SingleQuoted(text, i, word);
            else if (c == '"') i = DoubleQuoted(text, i, word);
            else if (c == '\\' && i + 1 < text.Length)
            {
                i++;
                word.Append(text[i]);
            }
            else word.Append(c);
            i++;
        }
        return word.ToString();
    }

    /// <summary>A '…' from <paramref name="open"/> on, as is; returns where its closing ' is (the end when it has none).</summary>
    private static int SingleQuoted(string text, int open, StringBuilder word)
    {
        int end = text.IndexOf('\'', open + 1);
        if (end < 0) end = text.Length;
        word.Append(text, open + 1, end - open - 1);
        return end;
    }

    /// <summary>A "…" from <paramref name="open"/> on, with a \ before $ ` " \ taken out; returns where its closing " is.</summary>
    private static int DoubleQuoted(string text, int open, StringBuilder word)
    {
        int i = open + 1;
        while (i < text.Length && text[i] != '"')
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '$' or '`' or '"' or '\\') i++;
            word.Append(text[i]);
            i++;
        }
        return i;
    }
}
