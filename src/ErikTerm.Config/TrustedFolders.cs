namespace ErikTerm.Config;

/// <summary>
/// <c>git_trusted_folders</c>: folders whose repositories are yours to the point that erikterm's own git may run the
/// programs their configuration names (a content filter that isn't git-lfs or git-crypt, a merge driver, what a
/// submodule configures). An entry covers the folder and everything below it.
/// <code>
/// git_trusted_folders = ["~/src/work", "~/Repository/notebooks"]
/// </code>
/// </summary>
public static class TrustedFolders
{
    public const string Key = "git_trusted_folders";

    /// <summary>
    /// An entry as it is kept: ~ expanded, <c>..</c> resolved, no trailing separator. Null for one that isn't an
    /// absolute path, or that names the root of a drive or file system (which would trust everything).
    /// </summary>
    public static string? Normalize(string entry) =>
        Normalize(entry, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), OperatingSystem.IsWindows());

    /// <summary><see cref="Normalize(string)"/> for a given home folder, as on Windows when <paramref name="windows"/>.</summary>
    public static string? Normalize(string entry, string home, bool windows)
    {
        string text = SettingsLoader.ExpandHome(entry.Trim(), home, windows);
        if (text.Length == 0 || text.Any(char.IsControl) || !Path.IsPathFullyQualified(text)) return null;
        string full;
        try { full = Path.GetFullPath(text); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        string trimmed = Path.TrimEndingDirectorySeparator(full);
        return Path.GetPathRoot(full) is { } root && Path.TrimEndingDirectorySeparator(root).Length >= trimmed.Length ? null : trimmed;
    }

    /// <summary>
    /// True when <paramref name="path"/> is one of <paramref name="folders"/> (as <see cref="Normalize(string)"/> gives
    /// them) or below one. Whole path parts only: <c>~/src/work</c> doesn't cover <c>~/src/work-old</c>. Case counts,
    /// except on Windows.
    /// </summary>
    public static bool Contains(IReadOnlyList<string> folders, string path, bool windows)
    {
        if (folders.Count == 0) return false;
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string folder in folders)
        {
            if (!full.StartsWith(folder, comparison)) continue;
            if (full.Length == folder.Length || full[folder.Length] is '/' || (windows && full[folder.Length] == '\\')) return true;
        }
        return false;
    }
}
