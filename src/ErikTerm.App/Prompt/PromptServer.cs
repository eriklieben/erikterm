using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>
/// <c>erikterm prompt serve</c>: the prompt service outside erikterm. A shell's hook starts it once, on demand (through
/// <c>erikterm prompt print --serve SOCKET</c>), and from then on asks it the way it asks a running erikterm: the same
/// <c>prompt</c> requests on a Unix socket, answered with git from a cache that refreshes in the background, so a prompt
/// costs no process and no git run. One per user and erikterm binary, in the user's private runtime folder
/// (<see cref="IpcPaths.Directory"/>, 0700; the socket 0600, and a peer of another user is refused where the system says
/// who it is). It answers nothing but prompts, follows changes to <c>[prompt]</c> in the config file, leaves when nothing
/// asked for <see cref="IdleTimeout"/>, and when its binary was replaced (an update) it answers that request and leaves,
/// so the next prompt starts the new one.
/// </summary>
internal sealed partial class PromptServer : IDisposable
{
    /// <summary>The service leaves after this long without a request.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

    private readonly string _socket;
    private readonly Func<(long, long)?> _stamp;
    private readonly (long, long)? _startStamp;
    private readonly ConfigWatch _config;
    private readonly PromptService _service;
    private readonly ManualResetEventSlim _stop = new();
    private IpcServer? _server;
    private long _lastRequest = Environment.TickCount64;

    /// <param name="socket">Where to listen.</param>
    /// <param name="configFile">The config file whose [prompt] table to follow (--config-file), or null for the usual one.</param>
    /// <param name="env">The environment (the config file's place).</param>
    /// <param name="stamp">The binary's stamp now (tests: a stand-in); it changing means the binary was replaced.</param>
    public PromptServer(string socket, string? configFile, Func<string, string?> env, Func<(long, long)?>? stamp = null)
    {
        _socket = socket;
        _stamp = stamp ?? (() => PromptInitCache.ExeStamp(Environment.ProcessPath));
        _startStamp = _stamp();
        _config = new ConfigWatch(configFile, env);
        Integrations.GitTrust.Folders = Integrations.GitTrust.FromConfigFile(PromptCli.ConfigPath(configFile, env)); // git_trusted_folders of the same file as [prompt]
        _service = new PromptService(_config.Current);
    }

    /// <summary>Set once the service is leaving (idle, its binary replaced, or <see cref="Stop"/>).</summary>
    public bool Stopping => _stop.IsSet;

    /// <summary>Listens; an IOException or SocketException when it can't (another service has the socket, a bad folder).</summary>
    public void Start()
    {
        var server = new IpcServer(_socket, r => Task.FromResult(Handle(r)), Handle, sameUserOnly: true);
        server.Start();
        _server = server;
    }

    internal IpcResponse Handle(IpcRequest r)
    {
        Interlocked.Exchange(ref _lastRequest, Environment.TickCount64);
        if (r.Command != "prompt") return IpcResponse.Failure("the prompt service answers prompts only");
        var response = _service.Prompt(r);
        if (_stamp() != _startStamp) _ = Task.Delay(200).ContinueWith(_ => Stop(), TaskScheduler.Default); // replaced by an update: this answer is the last, once it is out
        return response;
    }

    /// <summary>Stops listening (the socket file goes) and wakes <see cref="Wait"/>.</summary>
    public void Stop()
    {
        Interlocked.Exchange(ref _server, null)?.Dispose();
        _stop.Set();
    }

    /// <summary>Blocks until the service stops or has been idle for <paramref name="idle"/>; then stops it.</summary>
    public void Wait(TimeSpan idle)
    {
        while (!_stop.IsSet)
        {
            long quietMs = Environment.TickCount64 - Interlocked.Read(ref _lastRequest);
            long leftMs = (long)idle.TotalMilliseconds - quietMs;
            if (leftMs <= 0 || !File.Exists(_socket)) break; // its socket deleted: nobody can reach it any more
            _stop.Wait(TimeSpan.FromMilliseconds(Math.Min(leftMs, 10_000)));
        }
        Stop();
    }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    // ---- Running it -----------------------------------------------------------------------------------------------

    /// <summary>The socket for this binary in the user's runtime folder; null when there is no usable one (too long a path).</summary>
    public static string? DefaultSocket(Func<string, string?> env, string exe)
    {
        try
        {
            string path = Path.Combine(IpcPaths.Directory(env), $"prompt-{Fnv(exe):x8}.sock");
            IpcPaths.CheckSocketPath(path);
            return path;
        }
        catch (IOException) { return null; }
    }

    /// <summary>FNV-1a of the path: one service per erikterm binary, the same name in every shell.</summary>
    internal static uint Fnv(string text)
    {
        uint h = 2166136261;
        foreach (char c in text) h = (h ^ c) * 16777619;
        return h;
    }

    /// <summary><c>erikterm prompt serve [--socket PATH] [--config-file FILE]</c>: runs the service until it leaves.</summary>
    public static int Serve(string? socket, string? configFile, Func<string, string?> env, TextWriter stderr)
    {
        Detach();
        return Run(socket, configFile, env, stderr, IdleTimeout, Signals);
    }

    /// <summary>SIGTERM stops the service; SIGHUP (the terminal it was started from closed) doesn't.</summary>
    internal static IDisposable[] Signals(PromptServer server) =>
    [
        PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; server.Stop(); }),
        PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => c.Cancel = true),
    ];

    /// <summary>
    /// <see cref="Serve"/> in this process: the service on <paramref name="socket"/> (default <see cref="DefaultSocket"/>)
    /// until it has been <paramref name="idle"/>, with what <paramref name="hooks"/> sets up for it meanwhile.
    /// </summary>
    internal static int Run(string? socket, string? configFile, Func<string, string?> env, TextWriter stderr, TimeSpan idle,
        Func<PromptServer, IDisposable[]>? hooks = null)
    {
        socket ??= DefaultSocket(env, Environment.ProcessPath ?? "erikterm");
        if (socket is null)
        {
            stderr.WriteLine("erikterm prompt: no place for the prompt service's socket");
            return 1;
        }
        using var server = new PromptServer(socket, configFile, env);
        try
        {
            server.Start();
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            stderr.WriteLine($"erikterm prompt: no prompt service on {socket}: {ex.Message}");
            return 1;
        }
        var held = hooks?.Invoke(server) ?? [];
        try { server.Wait(idle); }
        finally { foreach (var h in held) h.Dispose(); }
        return 0;
    }

    /// <summary>
    /// Starts the service on <paramref name="socket"/> in the background, unless something already answers there. Its
    /// standard streams are pipes of its own, so the shell's <c>$(…)</c> that ran this doesn't wait for it.
    /// </summary>
    public static bool StartInBackground(string socket, string? configFile, string? exe = null)
    {
        if (IpcPaths.IsAlive(socket)) return true;
        var start = new ProcessStartInfo(exe ?? Environment.ProcessPath ?? "erikterm")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string a in (string[])["prompt", "serve", "--socket", socket]) start.ArgumentList.Add(a);
        if (configFile is { Length: > 0 })
        {
            start.ArgumentList.Add("--config-file");
            start.ArgumentList.Add(configFile);
        }
        try
        {
            using var p = Process.Start(start);
            p?.StandardInput.Close();
            return p is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>Unix: a session of its own (setsid), out of the reach of the terminal the shell that started it runs in.</summary>
    private static void Detach()
    {
        try
        {
            if (OperatingSystem.IsLinux()) _ = SetSid();
            else if (OperatingSystem.IsMacOS()) _ = MacSetSid();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { /* stays in the shell's session; SIGHUP is ignored anyway */ }
    }

    [LibraryImport("libc.so.6", EntryPoint = "setsid")]
    private static partial int SetSid();

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "setsid")]
    private static partial int MacSetSid();

    /// <summary>[prompt] and [statusline] of the config file, read again when the file changed.</summary>
    private sealed class ConfigWatch(string? configFile, Func<string, string?> env)
    {
        private readonly Lock _lock = new();
        private DateTime _read = DateTime.MinValue;
        private Settings _settings = new();

        public Settings Current()
        {
            DateTime changed = File.GetLastWriteTimeUtc(PromptCli.ConfigPath(configFile, env));
            lock (_lock)
            {
                if (changed == _read) return _settings;
                _settings = new Settings { Prompt = PromptCli.LoadPrompt(configFile, env), Statusline = PromptCli.LoadStatusline(configFile, env) };
                _read = changed;
                return _settings;
            }
        }
    }
}
