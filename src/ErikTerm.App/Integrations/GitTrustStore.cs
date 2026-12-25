using System.Globalization;
using System.Text;
using ErikTerm.App.Prompt;

namespace ErikTerm.App.Integrations;

/// <summary>What is kept about a repository whose configuration is not plain (<see cref="GitConfigAllowList"/>).</summary>
internal enum GitTrustAnswer
{
    /// <summary>The user answered the question with "trust": erikterm's own git runs there as in any repository.</summary>
    Trusted,
    /// <summary>The user ran a git command there themselves (git_trust_after_command); counts as trusted while that setting is on.</summary>
    Used,
    /// <summary>The user answered "keep branch only": not asked again, and a git command typed there later doesn't change it.</summary>
    Declined,
}

/// <summary>
/// The answers to "trust this repository's git configuration?", kept across restarts in
/// <c>$XDG_STATE_HOME/erikterm/git-trust</c> (default <c>~/.local/state</c>; Windows: <c>%LOCALAPPDATA%\erikterm</c>):
/// mode 0600, written atomically, and read by the windows, the prompt service and a fresh <c>erikterm prompt print</c>
/// alike, each again when the file changed. Only a repository whose configuration is not plain is ever looked up, so
/// an ordinary repository costs no read.
/// <para>
/// A repository is its shared git directory by its real path (<see cref="Key"/>), so the answer holds for all its
/// worktrees and however the folder was reached. The answer is not tied to what the configuration held when it was
/// given: git changes the file through ordinary commands (a new remote, a branch that follows another), and a
/// repository you work in is one you run git in yourself, with whatever its configuration says by then. Another
/// repository put at the same path later inherits the answer; "stop trusting" takes it back.
/// </para>
/// <para>One line per repository: the answer, when it was given (Unix seconds) and the path, separated by tabs.</para>
/// </summary>
internal sealed class GitTrustStore(string path)
{
    public const string FileName = "git-trust";
    private const string Header = "# erikterm: repositories whose git configuration you answered about (see git_trusted_folders in the documentation)";
    /// <summary>More than anyone answers by hand; past it the oldest answers go.</summary>
    internal const int MaxEntries = 2000;

    private static GitTrustStore s_default = new(DefaultPath());
    private static int s_epoch;

    /// <summary>The store of this process: the file in the state folder, unless a test put another in its place.</summary>
    public static GitTrustStore Default
    {
        get => Volatile.Read(ref s_default);
        set => Volatile.Write(ref s_default, value);
    }

    /// <summary>Goes up whenever this process changes an answer: what was worked out from the answers before is out of date.</summary>
    public static int Epoch => Volatile.Read(ref s_epoch);

    public static string DefaultPath()
    {
        if (OperatingSystem.IsWindows())
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "erikterm", FileName);
        string state = Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } x && System.IO.Path.IsPathRooted(x)
            ? x
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        return System.IO.Path.Combine(state, "erikterm", FileName);
    }

    /// <summary>What a repository is kept under: its shared git directory with links followed, without a separator at the end.</summary>
    public static string Key(string commonDir) => System.IO.Path.TrimEndingDirectorySeparator(PromptPaths.RealPath(System.IO.Path.GetFullPath(commonDir)));

    private sealed record Entry(GitTrustAnswer Answer, long At);

    private readonly Lock _gate = new();
    private Dictionary<string, Entry> _entries = NewTable();
    private (long Length, long Ticks) _read = (-2, 0);

    public string Path => path;

    /// <summary>File names compare by case on Linux only, as the folders they name do.</summary>
    private static Dictionary<string, Entry> NewTable() => new(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

    /// <summary>The answer kept for <paramref name="repository"/> (<see cref="Key"/>), or null.</summary>
    public GitTrustAnswer? Lookup(string repository)
    {
        lock (_gate) return Current().TryGetValue(repository, out var entry) ? entry.Answer : null;
    }

    /// <summary>Keeps the user's answer for <paramref name="repository"/>, in place of whatever was there; false when the file couldn't be written.</summary>
    public bool Answer(string repository, GitTrustAnswer answer) => Change(repository, _ => answer);

    /// <summary>
    /// Notes that the user ran git in <paramref name="repository"/> themselves. An answer they gave stays as it is:
    /// "keep branch only" is not undone by typing a command.
    /// </summary>
    public bool NoteUsed(string repository) => Change(repository, old => old ?? GitTrustAnswer.Used);

    /// <summary>Drops what is kept for <paramref name="repository"/>: it is asked about again.</summary>
    public bool Forget(string repository) => Change(repository, _ => null);

    private bool Change(string repository, Func<GitTrustAnswer?, GitTrustAnswer?> change)
    {
        if (repository.Length == 0 || !System.IO.Path.IsPathFullyQualified(repository)) return false;
        lock (_gate)
        {
            _read = (-2, 0); // another process may have written since: the change is made to the file as it is now
            var entries = Current();
            GitTrustAnswer? old = entries.TryGetValue(repository, out var entry) ? entry.Answer : null;
            var now = change(old);
            if (now == old) return true;
            if (now is { } answer) entries[repository] = new Entry(answer, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            else entries.Remove(repository);
            Interlocked.Increment(ref s_epoch);
            return Write(entries);
        }
    }

    /// <summary>The answers, read again when the file's size or time changed. Called under the lock.</summary>
    private Dictionary<string, Entry> Current()
    {
        var stamp = Stamp();
        if (stamp == _read) return _entries;
        (_entries, _read) = (Read(), stamp);
        return _entries;
    }

    private (long Length, long Ticks) Stamp()
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (-1, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (-1, 0);
        }
    }

    private Dictionary<string, Entry> Read()
    {
        var entries = NewTable();
        if (SmallFile.ReadText(path) is not { } text) return entries;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan()[range].TrimEnd('\r');
            if (line.IsEmpty || line[0] == '#') continue;
            int first = line.IndexOf('\t'), second = first < 0 ? -1 : line[(first + 1)..].IndexOf('\t');
            if (second < 0) continue;
            second += first + 1;
            if (AnswerOf(line[..first]) is not { } answer || !long.TryParse(line[(first + 1)..second], NumberStyles.None, CultureInfo.InvariantCulture, out long at)) continue;
            string repository = Unescape(line[(second + 1)..]);
            if (System.IO.Path.IsPathFullyQualified(repository)) entries[repository] = new Entry(answer, at);
        }
        return entries;
    }

    private static GitTrustAnswer? AnswerOf(ReadOnlySpan<char> word) => word switch
    {
        "trusted" => GitTrustAnswer.Trusted,
        "used" => GitTrustAnswer.Used,
        "declined" => GitTrustAnswer.Declined,
        _ => null,
    };

    private static string Word(GitTrustAnswer answer) => answer switch
    {
        GitTrustAnswer.Trusted => "trusted",
        GitTrustAnswer.Used => "used",
        _ => "declined",
    };

    /// <summary>0600, through a temporary file beside it, so a reader never sees half of it. Called under the lock.</summary>
    private bool Write(Dictionary<string, Entry> entries)
    {
        string temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            string folder = System.IO.Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var text = new StringBuilder(Header).Append('\n');
            foreach (var (repository, entry) in entries.OrderByDescending(e => e.Value.At).Take(MaxEntries).OrderBy(e => e.Key, StringComparer.Ordinal))
                text.Append(Word(entry.Answer)).Append('\t').Append(entry.At.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Escape(repository)).Append('\n');
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            _read = Stamp();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try { File.Delete(temp); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { /* a stray temporary file does no harm */ }
            _read = (-2, 0); // what is in memory isn't what is in the file: read it again next time
            return false;
        }
    }

    /// <summary>A path on one line: a backslash, a tab and the line breaks as <c>\\</c>, <c>\t</c>, <c>\n</c>, <c>\r</c>.</summary>
    internal static string Escape(string text)
    {
        if (text.AsSpan().IndexOfAny("\\\t\n\r") < 0) return text;
        var sb = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '\t': sb.Append(@"\t"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    internal static string Unescape(ReadOnlySpan<char> text)
    {
        if (text.IndexOf('\\') < 0) return text.ToString();
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i++];
            if (c != '\\' || i >= text.Length) { sb.Append(c); continue; }
            char next = text[i++];
            sb.Append(next switch { 't' => '\t', 'n' => '\n', 'r' => '\r', _ => next });
        }
        return sb.ToString();
    }
}
