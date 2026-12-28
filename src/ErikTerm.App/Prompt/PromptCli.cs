using System.Globalization;
using System.Net.Sockets;
using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>
/// <c>erikterm prompt</c>: <c>init SHELL</c> prints the hook a shell evaluates; <c>print</c> draws one prompt. Inside erikterm
/// (ERIKTERM_SOCKET set) the running instance draws it with its warm caches; on any socket problem, outside erikterm (another
/// terminal, ssh) or with --local it is drawn here, with git run on the spot under a time limit.
/// </summary>
internal static class PromptCli
{
    /// <summary>How long a prompt waits for erikterm before drawing it here.</summary>
    public static readonly TimeSpan SocketTimeout = TimeSpan.FromMilliseconds(100);
    /// <summary>How long git may take outside erikterm; past it only the branch shows.</summary>
    public const int LocalGitTimeoutMs = 300;

    public const string Usage = $$"""
        usage: erikterm prompt init zsh|bash|fish|pwsh
               erikterm prompt print --shell SHELL [--cwd DIR] [--exit N] [--duration-ms N] [--width N] [--first] [--local]
                                     [--serve SOCKET] [--config-file FILE]
               erikterm prompt serve [--socket SOCKET] [--config-file FILE]

        A shell prompt drawn by erikterm, in the colours of the terminal's scheme. Add to your shell's startup:

          zsh   (~/.zshrc)        {{ZshSetup}}
          bash  (~/.bashrc)       {{BashSetup}}
          fish  (config.fish)     {{FishSetup}}
          pwsh  ($PROFILE)        {{PwshSetup}}

        The look is set in [prompt] in erikterm.toml (preset, segments, caps, glyphs, [prompt.segment.NAME], ...).
        Inside erikterm the running instance draws the prompt; elsewhere a prompt service started on demand
        (erikterm prompt serve, one per user, gone after 30 minutes without a prompt) or this command itself.
        """;

    public static int Run(IReadOnlyList<string> args) =>
        Run(args, Console.OpenStandardOutput(), Console.Error, Environment.GetEnvironmentVariable);

    public static int Run(IReadOnlyList<string> args, Stream stdout, TextWriter stderr, Func<string, string?> env)
    {
        if (args.Count == 0 || args[0] is "-h" or "--help" or "help")
        {
            Write(stdout, Usage + "\n");
            return args.Count == 0 ? 2 : 0;
        }
        switch (args[0])
        {
            case "init":
                if (args.Count != 2 || PromptInput.ParseShell(args[1]) is not (var shell and not PromptShell.None))
                {
                    stderr.WriteLine("erikterm prompt: init needs a shell: zsh, bash, fish or pwsh");
                    return 2;
                }
                Write(stdout, Init(shell, Environment.ProcessPath ?? "erikterm", env));
                return 0;
            case "serve":
                return Serve(args, env, stderr);
            case "print":
                if (!ParsePrint(args, env, out var print, out string? error))
                {
                    stderr.WriteLine($"erikterm prompt: {error}");
                    return 2;
                }
                Write(stdout, Print(print.Query, print.Local, print.ConfigFile, env, print.Service));
                return 0;
            default:
                stderr.WriteLine($"erikterm prompt: unknown command '{args[0]}' (init, print, serve)");
                return 2;
        }
    }

    /// <summary>The setup line for each shell's startup file: the cached init when it is there (<see cref="PromptInitCache"/>), else the init.</summary>
    public const string ZshSetup = "source \"${XDG_CACHE_HOME:-$HOME/.cache}/erikterm/prompt-init.zsh\" 2>/dev/null || eval \"$(erikterm prompt init zsh)\"";
    public const string BashSetup = "source \"${XDG_CACHE_HOME:-$HOME/.cache}/erikterm/prompt-init.bash\" 2>/dev/null || eval \"$(erikterm prompt init bash)\"";
    public const string FishSetup = "erikterm prompt init fish | source";
    public const string PwshSetup = "if ([IO.File]::Exists(($__ErikTermInit = [IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'), 'erikterm', 'prompt-init.ps1')))) { . $__ErikTermInit } else { erikterm prompt init pwsh | Out-String | Invoke-Expression }";

    /// <summary>The init script for <paramref name="shell"/>, also written to its cache file for the setup line.</summary>
    internal static string Init(PromptShell shell, string exe, Func<string, string?> env)
    {
        string? service = PromptServer.DefaultSocket(env, exe);
        string script = PromptInit.Script(shell, exe, service, PromptFacts.Here(env).Os ?? "linux");
        PromptInitCache.Write(shell, exe, script, env);
        return script;
    }

    /// <summary><c>prompt serve [--socket PATH] [--config-file FILE]</c>.</summary>
    private static int Serve(IReadOnlyList<string> args, Func<string, string?> env, TextWriter stderr)
    {
        string? socket = null, configFile = null;
        for (int i = 1; i < args.Count; i += 2)
        {
            if (i + 1 >= args.Count) { stderr.WriteLine($"erikterm prompt: {args[i]} needs a value"); return 2; }
            switch (args[i])
            {
                case "--socket": socket = args[i + 1]; break;
                case "--config-file": configFile = args[i + 1]; break;
                default: stderr.WriteLine($"erikterm prompt: unknown option {args[i]}"); return 2;
            }
        }
        return PromptServer.Serve(socket, configFile, env, stderr);
    }

    /// <summary>
    /// The prompt: from the instance over ERIKTERM_SOCKET, else from the prompt service on <paramref name="serve"/> (started
    /// when it doesn't answer, for the next prompts), else drawn here. <paramref name="local"/>: not asked (the shell just
    /// did), drawn here.
    /// </summary>
    public static string Print(PromptQuery query, bool local, string? configFile, Func<string, string?> env, string? serve = null)
    {
        if (!local && (Ask(env(IpcPaths.SocketVariable), query, ownOnly: true) ?? Ask(serve, query, ownOnly: true)) is { } answer) return answer;
        if (serve is { Length: > 0 }) PromptServer.StartInBackground(serve, configFile);
        Integrations.GitTrust.UseConfigFile(ConfigPath(configFile, env)); // git_trusted_folders and git_trust_after_command of the same file as [prompt]
        var settings = LoadPrompt(configFile, env);
        var builder = new PromptBuilder(new LocalGitSource(LocalGitTimeoutMs, lines: settings.Segments.Contains("diff")), env);
        return builder.Prompt(PromptInput.From(query, DateTime.Now), settings);
    }

    /// <summary>
    /// Whether <paramref name="socket"/> is itself a socket of this user (not a link to one) and its folder a real
    /// folder of this user with nothing for group or others: the rule erikterm keeps its sockets by
    /// (<see cref="IpcPaths.EnsureDirectory"/>), and the one the shells' hooks check before they ask a socket
    /// themselves (<see cref="PromptInit"/>). Windows, where the folder is in the user's own profile: whether it exists.
    /// </summary>
    internal static bool IsOwnSocket(string socket)
    {
        if (!IpcPaths.IsSocketOfOurs(socket)) return false;
        try
        {
            return Path.GetDirectoryName(Path.GetFullPath(socket)) is { Length: > 0 } dir && IpcPaths.DirectoryProblem(dir) is null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// The prompt from the socket at <paramref name="socket"/>, or null (none there, no answer in time).
    /// <paramref name="ownOnly"/>: only from a socket that is ours, in a folder that is ours alone
    /// (<see cref="IsOwnSocket"/>). Both sockets a prompt asks are checked so: the path of the instance's comes from the
    /// environment and the service's is made from the runtime folder's, and without XDG_RUNTIME_DIR that folder is in
    /// the shared temp directory, where another user could have made the folder and a socket first; what answers there
    /// would get this shell's folder and PATH and write its prompt.
    /// </summary>
    internal static string? Ask(string? socket, PromptQuery query, bool ownOnly = false)
    {
        if (socket is not { Length: > 0 } || !File.Exists(socket)) return null;
        if (ownOnly && !IsOwnSocket(socket)) return null;
        try
        {
            var response = IpcClient.Send(socket, new IpcRequest { Command = "prompt", ShellPrompt = query }, SocketTimeout);
            return response is { Ok: true, Output: { } output } ? output : null;
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// [prompt] from the config file (--config-file, $ERIKTERM_CONFIG_FILE, the usual place): only that table is read, so a
    /// prompt doesn't pay for the rest. Problems are left to erikterm itself to report; defaults stand in.
    /// </summary>
    public static PromptSettings LoadPrompt(string? configFile, Func<string, string?> env) =>
        ReadTable(configFile, env, PromptConfig.PromptKey) is { } value ? PromptConfig.ReadPrompt(value, _ => { }) : new PromptSettings();

    /// <summary>[statusline] the same way: the status line drawn outside erikterm.</summary>
    public static StatuslineSettings LoadStatusline(string? configFile, Func<string, string?> env) =>
        ReadTable(configFile, env, PromptConfig.StatuslineKey) is { } value ? PromptConfig.ReadStatusline(value, _ => { }) : new StatuslineSettings();

    /// <summary>The config file the prompt reads: --config-file, $ERIKTERM_CONFIG_FILE, or the usual place.</summary>
    internal static string ConfigPath(string? configFile, Func<string, string?> env)
    {
        if (configFile is { Length: > 0 } f) return SettingsLoader.ExpandHome(f);
        return env("ERIKTERM_CONFIG_FILE") is { Length: > 0 } e ? SettingsLoader.ExpandHome(e) : SettingsLoader.DefaultPath();
    }

    private static object? ReadTable(string? configFile, Func<string, string?> env, string key)
    {
        string path = ConfigPath(configFile, env);
        try
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path);
            if (!text.Contains(key, StringComparison.Ordinal)) return null; // most configs: no need to parse at all
            return Toml.Parse(text).TryGet(key, out var value, out _) ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TomlException) { return null; }
    }

    /// <summary>What <c>prompt print</c> was asked: the query, and how to answer it.</summary>
    internal sealed class PrintOptions
    {
        public PromptQuery Query { get; init; } = new();
        public bool Local { get; set; }
        public string? ConfigFile { get; set; }
        /// <summary>--serve: the prompt service's socket, asked and started when it isn't there.</summary>
        public string? Service { get; set; }
    }

    internal static bool ParsePrint(IReadOnlyList<string> args, Func<string, string?> env, out PrintOptions print, out string? error)
    {
        print = new PrintOptions { Query = new PromptQuery { Path = env("PATH"), Facts = PromptFacts.Here(env) } };
        var query = print.Query;
        error = null;
        int i = 1;
        while (i < args.Count)
        {
            string arg = args[i++];
            if (arg == "--local") print.Local = true;
            else if (arg == "--first") query.First = true;
            else if (i >= args.Count) error = $"{arg} needs a value";
            else if (arg == "--config-file") print.ConfigFile = args[i++];
            else if (arg == "--serve") print.Service = args[i++];
            else error = Option(query, arg, args[i++]);
            if (error is not null) return false;
        }
        if (PromptInput.ParseShell(query.Shell) == PromptShell.None) { error = "--shell must be zsh, bash, fish or pwsh"; return false; }
        query.Cwd ??= Environment.CurrentDirectory;
        return true;
    }

    /// <summary>Sets an option with a value on <paramref name="query"/>; the error, or null.</summary>
    private static string? Option(PromptQuery query, string arg, string value)
    {
        string? error = null;
        switch (arg)
        {
            case "--shell": query.Shell = value; break;
            case "--cwd": query.Cwd = value; break;
            case "--exit": query.Exit = Int(value, ref error, arg); break;
            case "--duration-ms": query.DurationMs = Int(value, ref error, arg) is >= 0 and var ms ? ms : null; break;
            case "--width": query.Width = Int(value, ref error, arg); break;
            default: error = $"unknown option {arg}"; break;
        }
        return error;
    }

    private static int? Int(string value, ref string? error, string arg)
    {
        if (int.TryParse(value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n)) return n;
        if (value.Length == 0) return null; // a shell that had no value to give
        error = $"{arg}: expected a whole number";
        return null;
    }

    /// <summary>UTF-8 straight to the stream: Windows' console code page would garble the glyphs.</summary>
    private static void Write(Stream stdout, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        stdout.Write(bytes, 0, bytes.Length);
        stdout.Flush();
    }
}
