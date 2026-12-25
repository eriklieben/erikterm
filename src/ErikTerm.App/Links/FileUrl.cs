using System.Globalization;
using System.Text.RegularExpressions;

namespace ErikTerm.App;

/// <summary>
/// A <c>file:</c> URL from a hyperlink (OSC 8): the decoded path, the host it names, and a line and column from its
/// fragment (<c>#L12</c>, <c>#L12C5</c>, <c>#12</c>, <c>#12:5</c>, <c>#L12-L20</c>). The OSC 8 spec asks terminals to
/// check the host: only an empty one, <c>localhost</c> or this machine's name is local (<see cref="Local"/>), and a
/// link to another computer's file is never opened.
/// <para>
/// The path is what a program chose to print, and it ends up in places that give some characters a meaning: typed
/// into a running Neovim as keys, where a control character is a key press, and on Windows handed to the file
/// system, where a network path is a server to contact. Neither kind is a file link (<see cref="Parse"/> returns null).
/// </para>
/// </summary>
internal sealed partial record FileUrl(string Path, string Host, bool Local, int Line, int Column)
{
    private const int MaxLine = 100_000_000;

    /// <summary>
    /// Parses <paramref name="uri"/>; null when it isn't a well-formed <c>file:</c> URL: no path, or a control
    /// character (C0, DEL or C1) in the decoded path or the host, so <c>%1b</c> can't bring in an ESC.
    /// On Windows (<paramref name="windows"/>) <c>/C:/src</c> becomes <c>C:/src</c>, as for OSC 7 (PaneCwd), and a
    /// network or device path (<c>file:////server/share/x</c>, <see cref="NetworkPaths"/>) is null too.
    /// </summary>
    public static FileUrl? Parse(string uri, Func<string, bool> isLocalHost, bool windows)
    {
        if (!uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = uri[5..];
        string fragment = "";
        if (rest.IndexOf('#') is >= 0 and var hash) { fragment = rest[(hash + 1)..]; rest = rest[..hash]; }
        if (rest.IndexOf('?') is >= 0 and var query) rest = rest[..query];
        if (!SplitHost(rest, out string host, out string encoded)) return null;
        string path = Uri.UnescapeDataString(encoded); // a bad escape stays as it is
        if (path.Any(char.IsControl) || host.Any(char.IsControl)) return null;
        if (windows && path.Length >= 3 && path[0] == '/' && path[2] == ':' && char.IsAsciiLetter(path[1])) path = path[1..];
        if (NetworkPaths.IsNetworkOrDevice(path, windows)) return null;
        var (line, col) = LineFromFragment(fragment);
        return new FileUrl(path, host, isLocalHost(host), line, col);
    }

    /// <summary>
    /// The file to open: the path itself when <paramref name="isFile"/> says it exists, else the path without a
    /// <c>:line[:col]</c> suffix (a program that printed <c>file:///src/a.c:12</c>), with that line when the fragment
    /// gave none. Null when neither is a file.
    /// </summary>
    public (string Path, int Line, int Column)? Resolve(Func<string, bool> isFile)
    {
        if (isFile(Path)) return (Path, Line, Column);
        if (LineSuffix().Match(Path) is not { Success: true } m || !isFile(m.Groups[1].Value)) return null;
        if (Line > 0) return (m.Groups[1].Value, Line, Column);
        return (m.Groups[1].Value, Number(m.Groups[2].Value), m.Groups[3].Success ? Number(m.Groups[3].Value) : 0);
    }

    private static bool SplitHost(string rest, out string host, out string path)
    {
        host = "";
        path = rest;
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            int slash = rest.IndexOf('/', 2);
            if (slash < 0) return false; // file://host with no path
            host = rest[2..slash];
            path = rest[slash..];
        }
        return path.StartsWith('/');
    }

    private static (int Line, int Column) LineFromFragment(string fragment)
    {
        if (FragmentLine().Match(fragment) is not { Success: true } m) return (0, 0);
        return (Number(m.Groups[1].Value), m.Groups[2].Success ? Number(m.Groups[2].Value) : 0);
    }

    private static int Number(string digits) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= MaxLine ? n : 0;

    [GeneratedRegex(@"^L?(\d{1,9})(?:[C:,](\d{1,9}))?(?:-L?\d{1,9})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FragmentLine();

    [GeneratedRegex(@"^(.*?[^:/\\]):(\d{1,9})(?::(\d{1,9}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex LineSuffix();
}
