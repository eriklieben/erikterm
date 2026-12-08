using System.ComponentModel;
using System.Diagnostics;
using ErikTerm.App.Panes;

namespace ErikTerm.App;

/// <summary>
/// Opens a link with the desktop's handler: xdg-open (Linux), open (macOS), explorer (Windows).
/// The URI is passed as a single argv entry — never through a shell — and only for schemes a
/// terminal has business opening. A <c>file:</c> link is opened only when it names this machine and a file that
/// wouldn't run as a program (<see cref="ProgramFiles"/>): the opener starts executables, scripts and shortcuts.
/// <c>erikterm:</c> links never get here (<see cref="InternalLink"/>): the scheme is deliberately not allowed.
/// </summary>
internal static class LinkOpener
{
    private static readonly string[] AllowedSchemes = ["http", "https", "ftp", "ftps", "file", "mailto", "sftp", "ssh", "git"];

    /// <summary>The URI to hand to the opener (www. gets https://), or null if it isn't one we open.</summary>
    public static string? Normalize(string uri)
    {
        uri = uri.Trim();
        if (uri.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) uri = "https://" + uri;
        int colon = uri.IndexOf(':');
        if (colon <= 0) return null;
        string scheme = uri[..colon].ToLowerInvariant();
        if (!AllowedSchemes.Contains(scheme)) return null;
        if (uri.AsSpan().ContainsAny('\0', '\n', '\r')) return null;
        return uri;
    }

    /// <summary>
    /// Why a normalized link must not reach the opener, or null: a <c>file:</c> link to another computer, a malformed
    /// one, or one to a file that <paramref name="runsProgram"/> says would start a program.
    /// </summary>
    public static string? Refusal(string uri, Func<string, bool> isLocalHost, bool windows, Func<string, bool> runsProgram)
    {
        if (!uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        if (FileUrl.Parse(uri, isLocalHost, windows) is not { } file) return "Not a file link erikterm opens";
        if (!file.Local) return $"The file is on another computer ({file.Host})";
        if (runsProgram(file.Path)) return RunsProgramMessage(file.Path);
        return null;
    }

    /// <summary>The toast text for a file that would run as a program.</summary>
    public static string RunsProgramMessage(string path) => $"erikterm doesn't run programs from links: {Path.GetFileName(path.TrimEnd('/', '\\'))}";

    /// <summary>The program that opens files and links on this platform.</summary>
    internal static string SystemOpener()
    {
        if (OperatingSystem.IsWindows()) return "explorer.exe";
        return OperatingSystem.IsMacOS() ? "open" : "xdg-open";
    }

    /// <summary>Starts the opener; returns an error message, or null on success.</summary>
    public static string? Open(string uri)
    {
        if (Normalize(uri) is not { } target) return "Not a link erikterm opens";
        if (Refusal(target, PaneCwd.IsLocalHost, OperatingSystem.IsWindows(), ProgramFiles.RunsProgram) is { } refused) return refused;
        string program = SystemOpener();
        try
        {
            if (Integrations.ToolRunner.ProgramPath(program) is not { } path) return $"{program}: not found";
            var psi = new ProcessStartInfo(path) { UseShellExecute = false };
            psi.ArgumentList.Add(target);
            Process.Start(psi)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return $"{program}: {ex.Message}";
        }
    }
}
