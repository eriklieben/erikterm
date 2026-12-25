using System.Globalization;
using System.Text;
using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.App.Cli;

/// <summary>
/// The folders whose dev container the user agreed to build (<see cref="DevcontainerReview"/>), kept across runs in
/// <c>$XDG_STATE_HOME/erikterm/devcontainer-trust</c> (default <c>~/.local/state</c>; Windows:
/// <c>%LOCALAPPDATA%\erikterm</c>), beside the git trust answers and written the same way: mode 0600, through a
/// temporary file, so a reader never sees half of it.
/// <para>
/// A folder is kept by its real path (<see cref="Key"/>) together with the fingerprint of what its configuration did
/// on this machine when the user said yes. A lookup with another fingerprint is a miss: the question is asked again
/// when those parts change. Only a yes is kept; a no is asked again the next time the user starts a build.
/// </para>
/// <para>One line per folder: the fingerprint, when the answer was given (Unix seconds) and the path, separated by tabs.</para>
/// </summary>
internal sealed class DevcontainerTrustStore(string path)
{
    public const string FileName = "devcontainer-trust";
    private const string Header = "# erikterm: folders whose dev container you agreed to build (delete a line to be asked again)";
    /// <summary>More than anyone answers by hand; past it the oldest answers go.</summary>
    internal const int MaxEntries = 2000;

    /// <summary>The file in the state folder, next to <see cref="GitTrustStore.DefaultPath"/>.</summary>
    public static string DefaultPath() => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(GitTrustStore.DefaultPath())!, FileName);

    /// <summary>What a folder is kept under: its full path with links followed, without a separator at the end.</summary>
    public static string Key(string folder) => System.IO.Path.TrimEndingDirectorySeparator(PromptPaths.RealPath(System.IO.Path.GetFullPath(folder)));

    public string Path => path;

    /// <summary>The fingerprint the user said yes to for <paramref name="folder"/> (<see cref="Key"/>), or null.</summary>
    public string? Remembered(string folder) => Read().TryGetValue(folder, out var entry) ? entry.Fingerprint : null;

    /// <summary>Keeps the user's yes for <paramref name="folder"/> with this <paramref name="fingerprint"/>; false when the file couldn't be written.</summary>
    public bool Remember(string folder, string fingerprint)
    {
        if (folder.Length == 0 || !System.IO.Path.IsPathFullyQualified(folder) || !IsFingerprint(fingerprint)) return false;
        var entries = Read(); // as the file is now: another erikterm may have written since
        entries[folder] = (fingerprint, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return Write(entries);
    }

    private static bool IsFingerprint(ReadOnlySpan<char> word) => word.Length is > 0 and <= 64 && !word.ContainsAnyExcept("0123456789abcdef");

    /// <summary>File names compare by case on Linux only, as the folders they name do.</summary>
    private Dictionary<string, (string Fingerprint, long At)> Read()
    {
        var entries = new Dictionary<string, (string, long)>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        if (SmallFile.ReadText(path) is not { } text) return entries;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan()[range].TrimEnd('\r');
            if (line.IsEmpty || line[0] == '#') continue;
            int first = line.IndexOf('\t'), second = first < 0 ? -1 : line[(first + 1)..].IndexOf('\t');
            if (second < 0) continue;
            second += first + 1;
            if (!IsFingerprint(line[..first]) || !long.TryParse(line[(first + 1)..second], NumberStyles.None, CultureInfo.InvariantCulture, out long at)) continue;
            string folder = GitTrustStore.Unescape(line[(second + 1)..]);
            if (System.IO.Path.IsPathFullyQualified(folder)) entries[folder] = (line[..first].ToString(), at);
        }
        return entries;
    }

    private bool Write(Dictionary<string, (string Fingerprint, long At)> entries)
    {
        string temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            string folder = System.IO.Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var text = new StringBuilder(Header).Append('\n');
            foreach (var (name, entry) in entries.OrderByDescending(e => e.Value.At).Take(MaxEntries).OrderBy(e => e.Key, StringComparer.Ordinal))
                text.Append(entry.Fingerprint).Append('\t').Append(entry.At.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(GitTrustStore.Escape(name)).Append('\n');
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try { File.Delete(temp); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { /* a stray temporary file does no harm */ }
            return false;
        }
    }
}
