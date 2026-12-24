namespace ErikTerm.App;

/// <summary>
/// Paths Windows doesn't look up on a local drive: a network path (<c>\\server\share</c>, also written
/// <c>//server/share</c>) and a device path (<c>\\?\</c>, <c>\\.\</c>, <c>\??\</c>). Windows answers any question about
/// a network path, even whether the file exists, by connecting to the server it names and signing the user in there.
/// Any program can print such a path, and hovering a link asks whether its file exists, so a link to one is neither
/// looked at nor opened (<see cref="FileUrl"/>, <see cref="Integrations.FileRefResolver"/>). A share that has a drive
/// letter is an ordinary path and still works.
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

    private static bool IsSeparator(char c) => c is '\\' or '/';
}
