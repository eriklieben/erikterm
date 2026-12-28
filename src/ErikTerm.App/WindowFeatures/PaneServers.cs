using System.Net;
using ErikTerm.Core;
using ErikTerm.Pty;

namespace ErikTerm.App.WindowFeatures;

/// <summary>A pane to look in for servers, and where it is ("Window 2 · Tab 3").</summary>
internal readonly record struct ServerPane(PaneProcess Process, string Place);

/// <summary>A server found in a pane: its port, its program's name and its directory, both fit to show.</summary>
internal sealed record PaneServer(PanePort Port, string Name, string Directory);

/// <summary>
/// The servers running in panes: <see cref="ListeningPorts"/> plus a name and a directory for each. Names and paths are
/// other programs' text, so they are cleaned and cut before anything shows them.
/// </summary>
internal static class PaneServers
{
    internal const int MaxName = 60, MaxDirectory = 300;
    private const string Modules = "node_modules";

    /// <summary>Programs that run another one: their own name says little about the server.</summary>
    private static readonly HashSet<string> Runtimes = new(StringComparer.OrdinalIgnoreCase) { "node", "bun", "deno", "python", "ruby", "perl", "php", "dotnet", "java" };

    /// <summary>The address to open: the host (<see cref="PanePort.Host"/>) and the port, both from the system's table, nothing the server's process says.</summary>
#pragma warning disable S5332 // the server is on this computer, and development servers speak plain HTTP
    public static string Url(string host, int port) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"http://{host}:{port}");
#pragma warning restore S5332

    /// <summary>Whether a browser can open it: a link-local IPv6 address also needs an interface, which a URL can't name.</summary>
    public static bool CanBrowse(string host) => !(IPAddress.TryParse(host, out var ip) && ip.IsIPv6LinkLocal);

    /// <summary>Off the main thread: the servers in <paramref name="panes"/>; null when the system's list can't be read.</summary>
    public static List<PaneServer>? Find(IReadOnlyList<PaneProcess> panes)
    {
        if (ListeningPorts.Scan(panes) is not { } ports) return null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return ports.ConvertAll(p => new PaneServer(p, Name(ProcessInfo.CommandLine(p.ProcessId), ProcessInfo.NameOf(p.ProcessId)),
            Directory(ProcessInfo.WorkingDirectory(p.ProcessId), home)));
    }

    /// <summary>
    /// What to call a server: the npm package it is part of ("vite", also when node runs it), a runtime with its script
    /// or module ("python3 http.server", "node server.js"), else its program ("nginx"). Only the script's name is taken
    /// from the arguments; the others may hold secrets.
    /// </summary>
    internal static string Name(string[]? argv, string? processName)
    {
        string name = processName ?? "";
        if (argv is { Length: > 0 })
        {
            string program = ProgramName(argv);
            string? script = IsRuntime(program) ? Script(argv) : null;
            if (NpmPackage(script ?? argv[0]) is { } package) name = package;
            else if (script is not null) name = $"{program} {FileName(script)}";
            else if (program.Length > 0) name = program;
        }
        return AgentSignals.Clean(name, MaxName) ?? "unknown program";
    }

    /// <summary>A directory for the list, with the home directory as ~; empty when it isn't known.</summary>
    internal static string Directory(string? path, string home)
    {
        if (string.IsNullOrEmpty(path)) return "";
        if (home.Length > 0 && path.StartsWith(home, StringComparison.Ordinal) && (path.Length == home.Length || path[home.Length] is '/' or '\\'))
            path = "~" + path[home.Length..];
        return AgentSignals.Clean(path, MaxDirectory) ?? "";
    }

    /// <summary>The program's file name without .exe. A program that rewrote its arguments into a title ("nginx: master process …") gives the title's first word.</summary>
    private static string ProgramName(string[] argv)
    {
        string program = argv[0];
        if (argv.Length == 1 && program is not ['/', ..] && program.IndexOf(' ') is > 0 and var space && !program.AsSpan(0, space).ContainsAny('/', '\\'))
            return program[..space].TrimEnd(':');
        string file = FileName(program).TrimStart('-'); // a login shell's "-zsh"
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    /// <summary>"python3.13" and "python3" are python.</summary>
    private static bool IsRuntime(string program) => Runtimes.Contains(program.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.'));

    /// <summary>The script or module a runtime was given, or null: none, or code on the command line.</summary>
    private static string? Script(string[] argv)
    {
        bool isValue = false; // of the option before it
        foreach (string arg in argv.AsSpan(1))
        {
            if (isValue) { isValue = false; continue; }
            switch (arg)
            {
                case "-c" or "-e" or "--eval" or "-p" or "--print" or "-": return null;
                case "-r" or "--require" or "--import" or "--loader" or "-W" or "-X" or "-cp" or "-classpath": isValue = true; break;
                case ['-', ..] or "": break; // -m and -jar too: what follows them is the module or archive
                default: return arg;
            }
        }
        return null;
    }

    /// <summary>The package a file below node_modules belongs to: "vite" of …/node_modules/vite/bin/vite.js and …/node_modules/.bin/vite, or null.</summary>
    private static string? NpmPackage(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        int at = Array.LastIndexOf(parts, Modules);
        if (at < 0 || at + 2 >= parts.Length) return null;
        string first = parts[at + 1];
        if (first == ".bin") return parts[at + 2];
        return first.StartsWith('@') ? $"{first}/{parts[at + 2]}" : first;
    }

    /// <summary>The last part of a path of either kind (Path.GetFileName knows only this system's).</summary>
    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
