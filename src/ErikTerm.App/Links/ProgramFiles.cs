namespace ErikTerm.App;

/// <summary>The desktop the system opener belongs to: what it runs when handed a file differs per platform.</summary>
internal enum LinkPlatform { Linux, MacOS, Windows }

/// <summary>
/// Files the system opener would <em>run</em> rather than show: a Ctrl+click on a <c>file:</c> link must never start
/// a program, since any program, file or remote host can print the link. Windows runs whatever its extension says
/// (executables, scripts, installers, shortcuts, and everything in PATHEXT); xdg-open and open start .desktop
/// entries, app bundles and Terminal scripts, and anything with an execute bit is a program on Linux and macOS.
/// </summary>
internal static class ProgramFiles
{
    private static readonly string[] WindowsExtensions =
    [
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msc", ".msi", ".msp", ".mst", ".scr", ".pif", ".lnk", ".url", ".cpl", ".hta", ".reg", ".inf", ".scf", ".jar",
        ".appref-ms", ".application", ".appx", ".appxbundle", ".msix", ".msixbundle", ".gadget", ".settingcontent-ms",
        ".library-ms", ".search-ms", ".diagcab", ".xbap", ".sys", ".dll", ".ocx",
        // Not programs by name, but opening one installs or runs something: compiled help, an app installer, a site shortcut, an Excel add-in, a theme.
        ".chm", ".appinstaller", ".website", ".xll", ".theme", ".themepack",
    ];

    private static readonly string[] MacExtensions =
    [
        ".app", ".command", ".tool", ".terminal", ".pkg", ".mpkg", ".workflow", ".action", ".scpt", ".scptd",
        ".applescript", ".jar", ".dmg", ".prefpane", ".webloc", ".inetloc", ".fileloc",
        // Opening one installs it: a configuration profile, a screen saver.
        ".mobileconfig", ".saver",
    ];

    private static readonly string[] LinuxExtensions =
    [
        ".desktop", ".appimage", ".flatpakref", ".flatpakrepo", ".snap", ".deb", ".rpm", ".run", ".jar",
        // Wine registers these with xdg-open when it is installed.
        ".exe", ".com", ".bat", ".cmd", ".msi", ".lnk",
    ];

    /// <summary>The platform erikterm runs on.</summary>
    public static LinkPlatform Current
    {
        get
        {
            if (OperatingSystem.IsWindows()) return LinkPlatform.Windows;
            return OperatingSystem.IsMacOS() ? LinkPlatform.MacOS : LinkPlatform.Linux;
        }
    }

    /// <summary>
    /// True when opening <paramref name="path"/> would start a program on <paramref name="platform"/>: its extension
    /// (Windows also PATHEXT, given as <paramref name="pathExt"/>), or on Linux and macOS
    /// <paramref name="hasExecuteBit"/> (false for directories).
    /// </summary>
    public static bool RunsProgram(string path, LinkPlatform platform, Func<string, bool> hasExecuteBit, string? pathExt = null)
    {
        if (platform == LinkPlatform.Windows)
        {
            // Windows drops trailing dots and spaces ("a.exe." is a.exe), and "file.txt:x.exe" names a stream.
            string trimmed = path.TrimEnd('.', ' ');
            if (trimmed.IndexOf(':', DriveLength(trimmed)) >= 0) return true;
            string ext = Path.GetExtension(trimmed);
            return ext.Length > 0 && (Has(WindowsExtensions, ext) || InPathExt(ext, pathExt));
        }
        string extension = Path.GetExtension(path.TrimEnd('/'));
        if (Has(platform == LinkPlatform.MacOS ? MacExtensions : LinuxExtensions, extension)) return true;
        return hasExecuteBit(path);
    }

    /// <summary>
    /// <see cref="RunsProgram(string, LinkPlatform, Func{string, bool}, string?)"/> for this machine, for the path and
    /// for where a symbolic link to it finally points.
    /// </summary>
    public static bool RunsProgram(string path)
    {
        var platform = Current;
        string? pathExt = platform == LinkPlatform.Windows ? Environment.GetEnvironmentVariable("PATHEXT") : null;
        if (RunsProgram(path, platform, HasExecuteBit, pathExt)) return true;
        return LinkTarget(path) is { } target && RunsProgram(target, platform, HasExecuteBit, pathExt);
    }

    /// <summary>A regular file with any execute bit (never true on Windows, nor for a directory).</summary>
    public static bool HasExecuteBit(string path)
    {
        if (OperatingSystem.IsWindows()) return false;
        var info = new FileInfo(path); // one stat: Exists and the mode come from the same one
        if (!info.Exists) return false;
        const UnixFileMode any = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (info.UnixFileMode & any) != 0;
    }

    private static string? LinkTarget(string path)
    {
        try { return (File.ResolveLinkTarget(path, returnFinalTarget: true) ?? Directory.ResolveLinkTarget(path, returnFinalTarget: true))?.FullName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static int DriveLength(string path) => path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) ? 2 : 0;

    private static bool Has(string[] list, string ext) => list.Contains(ext, StringComparer.OrdinalIgnoreCase);

    private static bool InPathExt(string ext, string? pathExt) =>
        pathExt is { Length: > 0 } && pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));
}
