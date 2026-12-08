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

    public const string Usage = """
        usage: erikterm prompt init zsh|bash|fish|pwsh
               erikterm prompt print --shell SHELL [--cwd DIR] [--exit N] [--duration-ms N] [--width N] [--first] [--local] [--config-file FILE]

        A shell prompt drawn by erikterm, in the colours of the terminal's scheme. Add to your shell's startup:

          zsh   (~/.zshrc)        eval "$(erikterm prompt init zsh)"
          bash  (~/.bashrc)       eval "$(erikterm prompt init bash)"
          fish  (config.fish)     erikterm prompt init fish | source
          pwsh  ($PROFILE)        erikterm prompt init pwsh | Out-String | Invoke-Expression

        The look is set in [prompt] in erikterm.toml (preset, segments, caps, glyphs, [prompt.segment.NAME], ...).
        Inside erikterm the running instance draws the prompt; elsewhere this command draws it itself.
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
                string exe = Environment.ProcessPath ?? "erikterm";
                var settings = LoadPrompt(null, env);
                Write(stdout, PromptInit.Script(shell, exe, settings.TwoLines, settings.Transient, PromptFacts.Here(env)));
                return 0;
            case "print":
                if (ParsePrint(args, env, out var query, out bool local, out string? configFile, out string? error) is false)
                {
                    stderr.WriteLine($"erikterm prompt: {error}");
                    return 2;
                }
                Write(stdout, Print(query, local, configFile, env));
                return 0;
            default:
                stderr.WriteLine($"erikterm prompt: unknown command '{args[0]}' (init, print)");
                return 2;
        }
    }

    /// <summary>The prompt: from the instance over ERIKTERM_SOCKET unless <paramref name="local"/>, else drawn here.</summary>
    public static string Print(PromptQuery query, bool local, string? configFile, Func<string, string?> env)
    {
        if (!local && env(IpcPaths.SocketVariable) is { Length: > 0 } socket && File.Exists(socket))
        {
            try
            {
                var response = IpcClient.Send(socket, new IpcRequest { Command = "prompt", ShellPrompt = query }, SocketTimeout);
                if (response is { Ok: true, Output: { } output }) return output;
            }
            catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or UnauthorizedAccessException) { /* drawn here instead */ }
        }
        var builder = new PromptBuilder(new LocalGitSource(LocalGitTimeoutMs), env);
        return builder.Prompt(PromptInput.From(query, DateTime.Now), LoadPrompt(configFile, env));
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

    private static object? ReadTable(string? configFile, Func<string, string?> env, string key)
    {
        string path = configFile is { Length: > 0 } f ? SettingsLoader.ExpandHome(f)
            : env("ERIKTERM_CONFIG_FILE") is { Length: > 0 } e ? SettingsLoader.ExpandHome(e) : SettingsLoader.DefaultPath();
        try
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path);
            if (!text.Contains(key, StringComparison.Ordinal)) return null; // most configs: no need to parse at all
            return Toml.Parse(text).TryGet(key, out var value, out _) ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TomlException) { return null; }
    }

    internal static bool ParsePrint(IReadOnlyList<string> args, Func<string, string?> env, out PromptQuery query, out bool local, out string? configFile, out string? error)
    {
        query = new PromptQuery { Path = env("PATH"), Facts = PromptFacts.Here(env) };
        local = false;
        configFile = null;
        error = null;
        int i = 1;
        while (i < args.Count)
        {
            string arg = args[i++];
            if (arg == "--local") local = true;
            else if (arg == "--first") query.First = true;
            else if (i >= args.Count) error = $"{arg} needs a value";
            else if (arg == "--config-file") configFile = args[i++];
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
