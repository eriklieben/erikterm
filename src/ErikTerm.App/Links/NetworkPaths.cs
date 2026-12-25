namespace ErikTerm.App;

/// <summary>
/// Paths Windows doesn't look up on a local drive: a network path (<c>\\server\share</c>, also written
/// <c>//server/share</c>) and a device path (<c>\\?\</c>, <c>\\.\</c>, <c>\??\</c>). Windows answers any question about
/// a network path, even whether the file exists, by connecting to the server it names and signing the user in there.
/// Any program can print such a path, and hovering a link asks whether its file exists, so a link to one is neither
/// looked at nor opened (<see cref="FileUrl"/>, <see cref="Integrations.FileRefResolver"/>). A share that has a drive
/// letter is an ordinary path and still works.
/// <para>
/// A link on disk can lead to such a path from an ordinary one, at the file or at any folder above it, and Windows
/// follows it as soon as it is asked about the path. So before that question each part of the path is looked at by
/// itself (<see cref="LeadsToNetwork"/>): reading where a link points asks only the disk the link is on.
/// </para>
/// <para>
/// Elsewhere two leading slashes mean the same as one and a backslash is part of a name, so nothing is refused there:
/// the decision takes <c>windows</c>, which also lets a test on Linux make it.
/// </para>
/// </summary>
internal static class NetworkPaths
{
    /// <summary>True on Windows for a path that starts with two separators (of either kind) or with <c>\??\</c>.</summary>
    public static bool IsNetworkOrDevice(ReadOnlySpan<char> path, bool windows)
    {
        if (!windows || path.Length < 2 || !IsSeparator(path[0])) return false;
        if (IsSeparator(path[1])) return true;
        return path.Length >= 4 && path[1] == '?' && path[2] == '?' && IsSeparator(path[3]);
    }

    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>The most links followed for one path: more is a loop, or nothing a person set up.</summary>
    internal const int MaxLinks = 40;

    /// <summary>
    /// True on Windows when looking up the full path <paramref name="path"/> would go to a network or device path: it
    /// is one, or a link at the file or at a folder above it points to one, directly or through further links.
    /// <paramref name="linkTarget"/> answers for one path what it points to as a link (as written in the link, so
    /// possibly relative to the link's folder), null when it is no link or isn't there, without following anything;
    /// it is asked about a path only after every part above it has been cleared, from the drive down. Also true when
    /// there are more links than <see cref="MaxLinks"/>, and for a path or target this can't read (no drive letter).
    /// </summary>
    public static bool LeadsToNetwork(string path, Func<string, string?> linkTarget, bool windows)
    {
        if (!windows) return false;
        int links = 0;
        return LeadsToNetwork(path, linkTarget, ref links);
    }

    private static bool LeadsToNetwork(string path, Func<string, string?> linkTarget, ref int links)
    {
        if (IsNetworkOrDevice(path, windows: true)) return true;
        if (Parts(path) is not { } parts) return true;
        for (int i = 1; i < parts.Count; i++)
        {
            string prefix = string.Join('\\', parts.Take(i + 1)); // "C:\repo", then "C:\repo\dir", ...
            if (linkTarget(prefix) is not { } target) continue;
            if (++links > MaxLinks) return true;
            if (IsNetworkOrDevice(target, windows: true)) return true;
            // Where the link leads is looked at the same way before Windows gets to follow it for the next part.
            if (LeadsToNetwork(Join(parts, i, target), linkTarget, ref links)) return true;
        }
        return false;
    }

    /// <summary>The link's target as a full path: itself with a drive letter, on the link's drive when it starts at the root, else from the link's folder.</summary>
    private static string Join(List<string> parts, int link, string target)
    {
        if (target.Length >= 2 && target[1] == ':') return target;
        if (target.Length > 0 && IsSeparator(target[0])) return parts[0] + target;
        return string.Join('\\', parts.Take(link)) + "\\" + target;
    }

    /// <summary>
    /// The drive ("C:") and the names below it, with <c>.</c> and <c>..</c> worked out as Windows does before it
    /// looks anything up; null for a path that doesn't start with a drive letter and a separator.
    /// </summary>
    private static List<string>? Parts(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || !IsSeparator(path[2])) return null;
        var parts = new List<string> { path[..2] };
        foreach (string part in path[3..].Split(Separators))
        {
            if (part is "" or ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 1) parts.RemoveAt(parts.Count - 1);
        }
        return parts;
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';
}
