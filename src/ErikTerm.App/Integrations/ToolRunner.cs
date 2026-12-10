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
        if (windows)
        {
            if (File.Exists(candidate + ".exe")) return candidate + ".exe"; // before a same-named script CreateProcess can't start
            if (AzurePython(candidate + ".cmd") is not null) return candidate + ".cmd"; // before az's bash script for Git Bash
            return File.Exists(candidate) ? candidate : null;
        }
        const UnixFileMode Executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return File.Exists(candidate) && (File.GetUnixFileMode(candidate) & Executable) != 0 ? candidate : null;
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

    /// <summary>The arguments az.cmd gives its Python before the user's.</summary>
    internal static readonly string[] AzurePythonArgs = ["-IBm", "azure.cli"];

    /// <summary>What to start for <paramref name="program"/>: itself, or for the Azure CLI's launcher its Python.</summary>
    internal static ProcessStartInfo StartInfo(string program, IReadOnlyList<string> argv)
    {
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

    /// <summary>Quiet, non-interactive, no locks taken behind the user's back.</summary>
    private static readonly (string Key, string Value)[] QuietEnvironment =
    [
        ("GIT_OPTIONAL_LOCKS", "0"), ("GIT_TERMINAL_PROMPT", "0"), ("GIT_PAGER", "cat"), ("PAGER", "cat"),
        ("GH_PROMPT_DISABLED", "1"), ("GH_NO_UPDATE_NOTIFIER", "1"), ("GH_SPINNER_DISABLED", "1"), ("NO_COLOR", "1"), ("CLICOLOR", "0"),
        ("GIT_ASKPASS", ""), ("SSH_ASKPASS", ""),
    ];

    /// <summary>
    /// Runs <paramref name="argv"/> to completion or <paramref name="timeoutMs"/>, whichever comes first (the process tree is
    /// killed then). <paramref name="optionalLocks"/>: let git take its optional locks (git status then writes the refreshed
    /// index back, which keeps the next run fast; the prompt wants that).
    /// </summary>
    public static ToolResult Run(IReadOnlyList<string> argv, string? cwd, int timeoutMs, int maxOutputChars = 1 << 20, bool optionalLocks = false)
    {
        if (ProgramPath(argv[0]) is not { } program) return new ToolResult(-1, "", "", false, $"{argv[0]} isn't on PATH");
        var psi = QuietStartInfo(program, argv, cwd, optionalLocks);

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

    /// <summary>Redirected, windowless and with <see cref="QuietEnvironment"/>; the arguments after the program, in <paramref name="cwd"/> when it exists.</summary>
    private static ProcessStartInfo QuietStartInfo(string program, IReadOnlyList<string> argv, string? cwd, bool optionalLocks)
    {
        var psi = StartInfo(program, argv);
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        psi.CreateNoWindow = true;
        if (cwd is not null && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        foreach (var (k, v) in QuietEnvironment) psi.Environment[k] = v;
        if (optionalLocks) psi.Environment.Remove("GIT_OPTIONAL_LOCKS");
        return psi;
    }

    /// <summary>Never the bare name: Process.Start would also look in the current directory, which may be a repository being reviewed.</summary>
    public static string? ProgramPath(string name) =>
        Path.GetFileName(name) != name ? name : Find(name) ?? Search(name, Environment.GetEnvironmentVariable("PATH"));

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
