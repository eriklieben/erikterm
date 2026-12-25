using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ErikTerm.App.Integrations;

internal readonly record struct ToolResult(int ExitCode, string Stdout, string Stderr, bool TimedOut, string? StartError)
{
    public bool Ok => ExitCode == 0 && !TimedOut && StartError is null;
}

/// <summary>
/// Runs the developer tools erikterm integrates with (git, gh, nvim, delta, xdg-open) — always as an argv list,
/// never through a shell — with a timeout, stdin closed (nothing can prompt) and output captured. Availability is
/// looked up on $PATH once per tool.
/// </summary>
internal static class ToolRunner
{
    private static readonly ConcurrentDictionary<string, string?> Found = new(StringComparer.Ordinal);

    /// <summary>The full path of a tool on $PATH (cached), or null when it isn't installed.</summary>
    public static string? Find(string name) => Found.GetOrAdd(name, static n => Search(n, Environment.GetEnvironmentVariable("PATH")));

    public static bool Has(string name) => Find(name) is not null;

    internal static string? Search(string name, string? pathVar) => Search(name, pathVar, OperatingSystem.IsWindows());

    internal static string? Search(string name, string? pathVar, bool windows)
    {
        if (name.Contains('/')) return File.Exists(name) ? name : null;
        foreach (var dir in (pathVar ?? "/usr/local/bin:/usr/bin:/bin").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (InDirectory(Path.Combine(dir, name), windows) is { } found) return found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* an unreadable PATH entry: try the next directory */ }
        }
        return null;
    }

    /// <summary>The program <paramref name="candidate"/> (a PATH directory plus the name) names, or null when there is none.</summary>
    private static string? InDirectory(string candidate, bool windows)
    {
        if (windows) return InWindowsDirectory(candidate);
        if (OperatingSystem.IsWindows()) return File.Exists(candidate) ? candidate : null; // a Unix lookup run on Windows: no execute bit to read
        const UnixFileMode Executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return File.Exists(candidate) && (File.GetUnixFileMode(candidate) & Executable) != 0 ? candidate : null;
    }

    /// <summary>
    /// On Windows only what CreateProcess can start (<see cref="WindowsLaunch"/>): name.exe; for a name without an
    /// extension then name.cmd or name.bat (which run through cmd.exe); a name with an extension as it is. Never an
    /// extensionless file: npm, VS Code and the Azure CLI put a bash script for Git Bash beside their .cmd launcher.
    /// </summary>
    private static string? InWindowsDirectory(string candidate)
    {
        if (File.Exists(candidate + ".exe")) return candidate + ".exe"; // before a same-named script CreateProcess can't start
        if (Path.HasExtension(candidate)) return File.Exists(candidate) ? candidate : null;
        foreach (string batch in (ReadOnlySpan<string>)[".cmd", ".bat"])
            if (File.Exists(candidate + batch)) return candidate + batch;
        return null;
    }

    /// <summary>
    /// The Python the Azure CLI's Windows launcher (<c>CLI2\wbin\az.cmd</c>) starts, or null when
    /// <paramref name="program"/> isn't that launcher. Windows has no az.exe: wbin holds az.cmd and a bash script named
    /// az for Git Bash, which CreateProcess can't start. erikterm starts the Python itself, as az.cmd does
    /// (<c>..\python.exe -IBm azure.cli</c>), because through cmd.exe the arguments (a WIQL query with quotes and
    /// brackets) would be parsed again by cmd's own rules.
    /// </summary>
    internal static string? AzurePython(string program)
    {
        if (!string.Equals(Path.GetFileName(program), "az.cmd", StringComparison.OrdinalIgnoreCase) || !File.Exists(program)) return null;
        string? dir = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(program)));
        string? python = dir is null ? null : Path.Combine(dir, "python.exe");
        return python is not null && File.Exists(python) ? python : null;
    }

    /// <summary>
    /// What the npm .cmd shim <paramref name="program"/> runs (node.exe and the script, see <see cref="Pty.NpmShim"/>),
    /// or null when it isn't one; node is looked up on <paramref name="pathVar"/> when it isn't beside the shim.
    /// A pane starts that directly (WindowsCommandLine.Launch), so cmd.exe never parses an agent's prompt.
    /// </summary>
    internal static Pty.NpmShimTarget? ResolveNpmShim(string program, string? pathVar, bool windows) =>
        windows ? Pty.NpmShim.Resolve(program, File.Exists, name => Search(name, pathVar, windows)) : null;

    /// <summary>
    /// True when <paramref name="path"/> (what <see cref="Search(string, string?, bool)"/> found) can be an agent's pane
    /// process with its arguments as they are: anything off Windows; on Windows an .exe, or an npm .cmd shim that
    /// erikterm runs without cmd.exe (<see cref="ResolveNpmShim"/>). Never another .cmd / .bat, nor a script beside one.
    /// </summary>
    internal static bool StartsAgent(string path, string? pathVar, bool windows) =>
        !windows || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || ResolveNpmShim(path, pathVar, windows) is not null;

    /// <summary>The arguments az.cmd gives its Python before the user's.</summary>
    internal static readonly string[] AzurePythonArgs = ["-IBm", "azure.cli"];

    /// <summary>What to start for <paramref name="program"/> on this OS with this PATH (see the overload).</summary>
    internal static ProcessStartInfo StartInfo(string program, IReadOnlyList<string> argv) =>
        StartInfo(program, argv, Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows());

    /// <summary>
    /// What to start for <paramref name="program"/> (argv[0] is replaced by it): on Windows, for an npm .cmd shim
    /// (<see cref="ResolveNpmShim"/>, node looked up on <paramref name="pathVar"/>) its node.exe and script, so cmd.exe
    /// never parses the arguments again (a folder named <c>R&amp;D</c>); for the Azure CLI's launcher its Python;
    /// else the program itself. Any other .cmd still runs through cmd.exe.
    /// </summary>
    internal static ProcessStartInfo StartInfo(string program, IReadOnlyList<string> argv, string? pathVar, bool windows)
    {
        if (ResolveNpmShim(program, pathVar, windows) is { } shim)
        {
            var direct = new ProcessStartInfo(shim.Program) { UseShellExecute = false };
            foreach (string a in shim.Argv(argv).Skip(1)) direct.ArgumentList.Add(a);
            return direct;
        }
        string? python = AzurePython(program);
        var psi = new ProcessStartInfo(python ?? program) { UseShellExecute = false };
        if (python is not null)
        {
            foreach (string a in AzurePythonArgs) psi.ArgumentList.Add(a);
            if (Environment.GetEnvironmentVariable("AZ_INSTALLER") is null) psi.Environment["AZ_INSTALLER"] = "MSI"; // as az.cmd sets it
        }
        for (int i = 1; i < argv.Count; i++) psi.ArgumentList.Add(argv[i]);
        return psi;
    }

    /// <summary>Quiet, non-interactive, no locks taken behind the user's back. git also gets <see cref="GitHardening"/>.</summary>
    private static readonly (string Key, string Value)[] QuietEnvironment =
    [
        ("GIT_OPTIONAL_LOCKS", "0"), ("GIT_TERMINAL_PROMPT", "0"), ("GIT_PAGER", "cat"), ("PAGER", "cat"),
        ("GH_PROMPT_DISABLED", "1"), ("GH_NO_UPDATE_NOTIFIER", "1"), ("GH_SPINNER_DISABLED", "1"), ("NO_COLOR", "1"), ("CLICOLOR", "0"),
        ("GIT_ASKPASS", ""), ("SSH_ASKPASS", ""),
    ];

    /// <summary>
    /// Runs <paramref name="argv"/> to completion or <paramref name="timeoutMs"/>, whichever comes first (the process tree is
    /// killed then). <paramref name="optionalLocks"/>: let git take its optional locks (git status then writes the refreshed
    /// index back, which keeps the next run fast; the prompt wants that). <paramref name="git"/>: what a git may do
    /// beyond <see cref="GitHardening"/>'s defaults (hooks, fetching missing objects), for a command the user asked for.
    /// </summary>
    public static ToolResult Run(IReadOnlyList<string> argv, string? cwd, int timeoutMs, int maxOutputChars = 1 << 20, bool optionalLocks = false,
        GitPermissions git = GitPermissions.None)
    {
        if (ProgramPath(argv[0]) is not { } program) return new ToolResult(-1, "", "", false, $"{argv[0]} isn't on PATH");
        var psi = QuietStartInfo(program, argv, cwd, optionalLocks, git, OperatingSystem.IsWindows());

        Process process;
        try { process = Process.Start(psi) ?? throw new InvalidOperationException("not started"); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return new ToolResult(-1, "", "", false, ex.Message);
        }
        using (process)
        {
            try { process.StandardInput.Close(); } catch (IOException) { /* it closed its end already */ }
            var stdout = ReadCapped(process.StandardOutput, maxOutputChars);
            var stderr = ReadCapped(process.StandardError, 64 * 1024);
            bool exited = process.WaitForExit(timeoutMs);
            if (!exited)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { /* it exited on its own, or can't be killed: reported as timed out either way */ }
                try { process.WaitForExit(500); } catch (InvalidOperationException) { /* it is gone: reported as timed out either way */ }
                return new ToolResult(-1, "", "", true, null);
            }
            process.WaitForExit(); // flush the redirected streams
            string o = stdout.Wait(1000) ? stdout.Result : "", e = stderr.Wait(1000) ? stderr.Result : "";
            return new ToolResult(process.ExitCode, o, e, false, null);
        }
    }

    /// <summary>
    /// Redirected, windowless and with <see cref="QuietEnvironment"/>; the arguments after the program, in <paramref name="cwd"/>
    /// when it exists. git gets <see cref="GitHardening"/>'s options before its own arguments (and its argument for
    /// status and diff among them), here, so that no call site can leave them out.
    /// </summary>
    internal static ProcessStartInfo QuietStartInfo(string program, IReadOnlyList<string> argv, string? cwd, bool optionalLocks, GitPermissions git, bool windows)
    {
        bool isGit = GitHardening.IsGit(argv[0]);
        var psi = StartInfo(program, isGit ? GitHardening.Argv(argv, git, windows) : argv);
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        psi.CreateNoWindow = true;
        if (cwd is not null && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        foreach (var (k, v) in QuietEnvironment) psi.Environment[k] = v;
        if (optionalLocks) psi.Environment.Remove("GIT_OPTIONAL_LOCKS");
        if (isGit) GitHardening.Environment(psi.Environment, git);
        return psi;
    }

    /// <summary>Never the bare name: Process.Start would also look in the current directory, which may be a repository being reviewed.</summary>
    public static string? ProgramPath(string name) =>
        IsBareName(name, OperatingSystem.IsWindows())
            ? Find(name) ?? Search(name, Environment.GetEnvironmentVariable("PATH"))
            : GivenPath(name, OperatingSystem.IsWindows());

    /// <summary><see cref="ProgramPath(string)"/> without the cache, for <paramref name="pathVar"/>, as on Windows when <paramref name="windows"/>.</summary>
    internal static string? ProgramPath(string name, string? pathVar, bool windows) =>
        IsBareName(name, windows) ? Search(name, pathVar, windows) : GivenPath(name, windows);

    private static bool IsBareName(string name, bool windows) =>
        windows ? name.AsSpan().IndexOfAny('/', '\\') < 0 && !(name.Length >= 2 && name[1] == ':') : !name.Contains('/');

    /// <summary>
    /// A program given by its path: as it is, but on Windows the .exe beside a path without an extension when there is
    /// one. CreateProcess adds .exe to a bare name, never to a path, so <c>C:\tools\hx</c> would start nothing.
    /// </summary>
    private static string GivenPath(string path, bool windows) =>
        windows && !Path.HasExtension(path) && File.Exists(path + ".exe") ? path + ".exe" : path;

    /// <summary>
    /// Reads the stream to its end on a thread of its own. Not async reads on the thread pool: when the pool is busy
    /// (background work, or Run itself called from pool threads) their completions queue behind other work, so a tool
    /// that exited at once came back as success with empty output once the second Run waits for it had passed.
    /// </summary>
    private static Task<string> ReadCapped(StreamReader reader, int max) =>
        Task.Factory.StartNew(() => Drain(reader, max), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static string Drain(StreamReader reader, int max)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        try
        {
            int n;
            while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
                if (sb.Length < max) sb.Append(buffer, 0, Math.Min(n, max - sb.Length)); // keep draining past the cap
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* the stream broke or was closed: keep what was read */ }
        return sb.ToString();
    }

    /// <summary>Starts a program detached (xdg-open): no waiting, no output.</summary>
    public static string? Launch(IReadOnlyList<string> argv, string? cwd = null)
    {
        try
        {
            if (ProgramPath(argv[0]) is not { } program) return $"{argv[0]}: not found";
            var psi = StartInfo(program, argv);
            if (cwd is not null && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
            Process.Start(psi)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return $"{argv[0]}: {ex.Message}";
        }
    }
}
