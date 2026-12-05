namespace ErikTerm.App.Upgrade;

/// <summary>
/// The file a binary path leads to, as far as an update would change it: its final target (an install that swaps a
/// <c>current</c> symlink changes this), size and modification and birth times (a package that replaces the file in
/// place changes those). Equal identities: the same binary.
/// </summary>
internal readonly record struct BinaryIdentity(string Target, long Length, DateTime Modified, DateTime Born)
{
    /// <summary>The identity of what <paramref name="path"/> leads to now; null when it doesn't lead to a file.</summary>
    public static BinaryIdentity? Of(string path)
    {
        try
        {
            string target = RealPath(Path.GetFullPath(path));
            var file = new FileInfo(target);
            if (!file.Exists) return null;
            return new BinaryIdentity(target, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="path"/> with every symlink on the way followed (realpath(3)), so a swapped
    /// <c>…/current</c> directory link shows up as another target.
    /// </summary>
    internal static string RealPath(string path)
    {
        string root = Path.GetPathRoot(path) ?? "/";
        string resolved = root;
        var parts = new Queue<string>(path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries));
        int links = 0;
        while (parts.Count > 0)
        {
            string next = Path.Combine(resolved, parts.Dequeue());
            var info = new FileInfo(next);
            if (info.LinkTarget is { } target && ++links <= 40)
            {
                string full = Path.GetFullPath(target, resolved);
                string fullRoot = Path.GetPathRoot(full) ?? "/";
                var rest = parts.ToArray();
                parts = new Queue<string>(full[fullRoot.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Concat(rest));
                resolved = fullRoot;
                continue;
            }
            resolved = next;
        }
        return resolved;
    }
}

/// <summary>
/// Notices that the erikterm binary was replaced on disk (a new version installed) while this one runs: remembers the
/// launch path's <see cref="BinaryIdentity"/> at startup and compares when asked, at most every
/// <see cref="CheckEveryMs"/> (it is asked when a window gains focus). Each new binary is reported once.
/// </summary>
internal sealed class BinaryWatch(string? path, Func<string, BinaryIdentity?> identity)
{
    public const int CheckEveryMs = 30_000;

    private readonly BinaryIdentity? _started = path is null ? null : identity(path);
    private BinaryIdentity? _reported;
    private long _checkAt = long.MinValue;

    /// <summary>The launch path watched; null when it isn't known (then nothing is reported).</summary>
    public string? Path => path;

    /// <summary>
    /// True once for each new binary at <see cref="Path"/> (different from the one this process started from), when
    /// it is a file now. A path that is briefly gone (an install in progress) is checked again next time.
    /// </summary>
    public bool CheckChanged(long now)
    {
        if (path is null || _started is null || now < _checkAt) return false;
        _checkAt = now + CheckEveryMs;
        if (identity(path) is not { } current || current == _started || current == _reported) return false;
        _reported = current;
        return true;
    }

    /// <summary>The binary at <see cref="Path"/> differs from the one this process started from (no rate limit).</summary>
    public bool DiffersNow => path is not null && _started is not null && identity(path) is { } current && current != _started;
}
