using System.ComponentModel;
using System.Diagnostics;
using ErikTerm.App.Panes;

namespace ErikTerm.App;

/// <summary>
/// Opens a link with the desktop's handler: xdg-open (Linux), open (macOS); on Windows the shell's handler for the
/// link's scheme (the default browser for https), and explorer for <c>file:</c> links.
/// The URI is passed as a single argv entry — never through a command shell — and only for schemes a
/// terminal has business opening. A <c>file:</c> link is opened only when it names this machine and a file that
/// wouldn't run as a program (<see cref="ProgramFiles"/>): the opener starts executables, scripts and shortcuts.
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

    /// <summary>
    /// Whether Windows' shell opens <paramref name="target"/> itself (ShellExecute: the handler registered for its scheme,
    /// the default browser for https). explorer.exe isn't used for those: it reads its command line by rules of its own
    /// (a comma separates its arguments) and opens a folder window for what it doesn't take for a link. A <c>file:</c>
    /// link still goes to explorer, after <see cref="Refusal"/>.
    /// </summary>
    internal static bool ShellOpens(string target, bool windows) =>
        windows && !target.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The browser $BROWSER names for a web link (http or https) on Windows, or null: there the shell would otherwise
    /// pick the default browser, and $BROWSER is how one is chosen by hand (and how a test catches the link).
    /// </summary>
    internal static string? Browser(string target, string? browserVariable)
    {
        if (browserVariable is not { Length: > 0 } browser || browser.AsSpan().ContainsAny('\0', '\n', '\r')) return null;
        bool web = target.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || target.StartsWith("http:", StringComparison.OrdinalIgnoreCase);
        return web ? browser.Trim() : null;
    }

    /// <summary>
    /// The program file $BROWSER names on Windows: a bare name looked up on PATH; a path as it is, or with .exe added when
    /// only that exists (CreateProcess adds .exe to a bare name, never to a path); null when there is none.
    /// </summary>
    internal static string? BrowserProgram(string browser)
    {
        if (Path.GetFileName(browser) == browser) return Integrations.ToolRunner.Find(browser);
        if (!Path.HasExtension(browser) && File.Exists(browser + ".exe")) return browser + ".exe";
        return File.Exists(browser) ? browser : null;
    }

    /// <summary>The opener (<see cref="SystemOpener"/>) started with the link as its one argument, no shell.</summary>
    internal static ProcessStartInfo OpenerStartInfo(string opener, string target)
    {
        var psi = new ProcessStartInfo(opener) { UseShellExecute = false };
        psi.ArgumentList.Add(target);
        return psi;
    }

    /// <summary>Starts the opener; returns an error message, or null on success.</summary>
    public static string? Open(string uri)
    {
        if (Normalize(uri) is not { } target) return "Not a link erikterm opens";
        if (Refusal(target, PaneCwd.IsLocalHost, OperatingSystem.IsWindows(), ProgramFiles.RunsProgram) is { } refused) return refused;
        bool shell = ShellOpens(target, OperatingSystem.IsWindows());
        string program = shell ? "Windows" : SystemOpener();
        try
        {
            ProcessStartInfo psi;
            if (shell && Browser(target, Environment.GetEnvironmentVariable("BROWSER")) is { } browser
                && BrowserProgram(browser) is { } browserPath)
                psi = OpenerStartInfo(browserPath, target);
            else if (shell) psi = new ProcessStartInfo(target) { UseShellExecute = true };
            else if (Integrations.ToolRunner.ProgramPath(program) is { } path) psi = OpenerStartInfo(path, target);
            else return $"{program}: not found";
            Process.Start(psi)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return $"{program}: {ex.Message}";
        }
    }
}
