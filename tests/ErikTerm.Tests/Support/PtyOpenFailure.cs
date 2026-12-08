using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ErikTerm.Tests;

/// <summary>
/// A test that can't open a pty says why it might be: how many ptys the tests have open and opened in all, the errno,
/// and the system's limit and use (macOS: kern.tty.ptmx_max and the /dev/ttys* devices; Linux: kernel/pty/max and nr).
/// The original failure stays the inner exception. Gathering the numbers never throws: what can't be read is "unknown".
/// </summary>
internal static partial class PtyOpenFailure
{
    /// <summary>What the system says about its ptys: a name and value for its limit and for how many are in use.</summary>
    internal sealed record SystemPtys(string LimitName, string Limit, string InUseName, string InUse);

    [GeneratedRegex(@"\b(posix_openpt|openpty|grantpt|unlockpt|ptsname(_r)?|/dev/ptmx|CreatePseudoConsole)\b")]
    private static partial Regex OpenCalls();

    [GeneratedRegex(@"errno (\d+)")]
    private static partial Regex ErrnoText();

    /// <summary>A failure to open the pty itself (not to start the program in it).</summary>
    public static bool Is(Exception ex) => ex is IOException && OpenCalls().IsMatch(ex.Message);

    public static IOException Explain(Exception ex, int openNow, int openedTotal) =>
        new(Message(ex.Message, openNow, openedTotal, Safe(Here)), ex);

    /// <summary>The original message, then the numbers.</summary>
    internal static string Message(string original, int openNow, int openedTotal, SystemPtys system)
    {
        string errno = ErrnoText().Match(original) is { Success: true } m ? m.Groups[1].Value : "unknown";
        string now = openNow < 0 ? "unknown" : openNow.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"{original} (errno {errno}). Tests have {now} pty(s) open now and opened {openedTotal} in this run; "
            + $"{system.LimitName} = {system.Limit}, {system.InUseName} = {system.InUse}.";
    }

    private static SystemPtys Safe(Func<SystemPtys> read)
    {
        try { return read(); }
        catch (Exception) { return new SystemPtys("pty limit", "unknown", "ptys in use", "unknown"); } // diagnostics only
    }

    private static SystemPtys Here()
    {
        if (OperatingSystem.IsMacOS())
            return new SystemPtys("kern.tty.ptmx_max", Try(MacPtmxMax), "/dev/ttys* devices", Try(() => Directory.GetFiles("/dev", "ttys*").Length.ToString()));
        if (OperatingSystem.IsLinux())
            return new SystemPtys("/proc/sys/kernel/pty/max", Try(() => File.ReadAllText("/proc/sys/kernel/pty/max").Trim()),
                "/proc/sys/kernel/pty/nr", Try(() => File.ReadAllText("/proc/sys/kernel/pty/nr").Trim()));
        return new SystemPtys("pty limit", "unknown", "ptys in use", "unknown");
    }

    /// <summary>The value, or "unknown" when reading it fails in any way.</summary>
    internal static string Try(Func<string> read)
    {
        try { return read() is { Length: > 0 } v ? v : "unknown"; }
        catch (Exception) { return "unknown"; } // diagnostics only
    }

    private static string MacPtmxMax()
    {
        int value = 0;
        nint size = sizeof(int);
        return sysctlbyname("kern.tty.ptmx_max", ref value, ref size, 0, 0) == 0 ? value.ToString() : "unknown";
    }

    [DllImport("libc", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern int sysctlbyname(string name, ref int oldp, ref nint oldlenp, nint newp, nint newlen);
}
