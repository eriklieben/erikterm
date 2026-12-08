namespace ErikTerm.App.Prompt;

/// <summary>File lookups the prompt's segments share: a program on the shell's PATH, its real path, and the path shown.</summary>
internal static class PromptPaths
{
    /// <summary>
    /// The first <paramref name="name"/> in <paramref name="pathVar"/>'s folders (the shell's PATH, which fnm, nvm and volta
    /// change per folder), or null. On Windows also NAME.cmd's folder is not taken: only real executables count.
    /// </summary>
    public static string? FindOnPath(string name, string? pathVar)
    {
        if (string.IsNullOrEmpty(pathVar)) return null;
        foreach (var range in pathVar.AsSpan().Split(Path.PathSeparator))
        {
            var dir = pathVar.AsSpan(range).Trim();
            if (dir.IsEmpty) continue;
            try
            {
                string candidate = Path.Join(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* an unreadable PATH entry: the next one */ }
        }
        return null;
    }

    /// <summary><paramref name="path"/> with every symlink (and Windows junction) on the way followed; the path itself when that fails.</summary>
    public static string RealPath(string path)
    {
        try { return Upgrade.BinaryIdentity.RealPath(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return path; }
    }

    /// <summary>
    /// <paramref name="cwd"/> and its parents up to <paramref name="repoRoot"/> (that one included); just <paramref name="cwd"/>
    /// outside a repository, or when it isn't under the root.
    /// </summary>
    public static IEnumerable<string> UpTo(string cwd, string? repoRoot)
    {
        string? dir = cwd;
        int depth = 0;
        while (dir is not null && depth++ < 64)
        {
            yield return dir;
            if (repoRoot is null || SamePath(dir, repoRoot)) yield break;
            dir = Path.GetDirectoryName(dir);
        }
    }

    /// <summary>The nearest <paramref name="name"/> in <paramref name="cwd"/> or a parent up to the root; null when there is none.</summary>
    public static string? Nearest(string cwd, string? repoRoot, string name)
    {
        foreach (string dir in UpTo(cwd, repoRoot))
        {
            string file = Path.Combine(dir, name);
            if (File.Exists(file)) return file;
        }
        return null;
    }

    /// <summary>A file's or folder's last write time (UTC); default when it doesn't exist or can't be read.</summary>
    public static DateTime WriteTime(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path) ? File.GetLastWriteTimeUtc(path) : default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return default; }
    }

    internal static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('/', '\\'), b.TrimEnd('/', '\\'), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>"~/Repository/erikterm": the home folder as ~ (with the platform's separator after it).</summary>
    public static string Tilde(string cwd, string? home)
    {
        if (string.IsNullOrEmpty(home)) return cwd;
        home = home.TrimEnd('/', '\\');
        if (home.Length == 0) return cwd;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(cwd.TrimEnd('/', '\\'), home, comparison)) return "~";
        if (cwd.Length > home.Length && cwd.StartsWith(home, comparison) && cwd[home.Length] is '/' or '\\') return "~" + cwd[home.Length..];
        return cwd;
    }

    /// <summary>
    /// The short path style: the folders between the first part (~, /, C:) and the last one stay when their name is at
    /// most <paramref name="maxFolderLength"/> characters; longer ones become "..".
    /// </summary>
    public static string ShortFolders(string path, int maxFolderLength)
    {
        char sep = path.Contains('\\') && !path.Contains('/') ? '\\' : '/';
        var parts = path.Split(sep);
        if (parts.Length <= 2) return path;
        for (int i = 1; i < parts.Length - 1; i++)
            if (parts[i].Length > maxFolderLength) parts[i] = "..";
        return string.Join(sep, parts);
    }

    /// <summary>The last folder of a path ("~" for home, "/" for the root).</summary>
    public static string Folder(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        if (trimmed.Length == 0) return path.Length > 0 ? path[..1] : path;
        int cut = trimmed.LastIndexOfAny(['/', '\\']);
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }

    /// <summary>
    /// A path cut to at most <paramref name="max"/> characters by leaving out folders after the first: "~/…/erikterm/src".
    /// The last folder always stays.
    /// </summary>
    public static string Shorten(string path, int max)
    {
        if (path.Length <= max || max <= 0) return path;
        char sep = path.Contains('\\') && !path.Contains('/') ? '\\' : '/';
        var parts = path.Split(sep);
        if (parts.Length <= 2) return path;
        // Keep the first part (~, /, C:) and as many of the last ones as fit. They never all fit (with "/…/" the line would
        // be longer than the path, which already is too long), so at least the second part is always left out.
        string head = parts[0];
        int keep = parts.Length - 1;
        int length = head.Length + 3 + parts[^1].Length; // head + "/…/" + last
        while (length + parts[keep - 1].Length + 1 <= max)
        {
            keep--;
            length += parts[keep].Length + 1;
        }
        return head + sep + "…" + sep + string.Join(sep, parts[keep..]);
    }
}
