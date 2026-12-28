using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace ErikTerm.App.Ipc;

/// <summary>
/// Listens on a Unix domain socket and answers newline-delimited JSON requests. Each connection may
/// send any number of requests; each gets one response line, in order. Socket I/O happens on pool
/// threads; <paramref name="handler"/> decides where the work runs (the app posts to its
/// <see cref="RequestQueue{TRequest,TResponse}"/> so it runs on the main thread). The socket file is
/// created 0600 (in a 0700 directory) and removed on <see cref="Dispose"/>.
/// <para>
/// A few accept loops look at a connection's first request themselves: one that has already arrived and that
/// <paramref name="quick"/> answers (a shell's prompt) is answered right there, without handing the
/// connection from thread to thread, which costs more than drawing the prompt; anything else goes on
/// the usual way. An accept loop never waits on a client for longer than <see cref="FirstLineWaitMs"/> in all:
/// a client that sends slowly, or nothing, is then read on a task of its own and keeps nobody else from connecting.
/// </para>
/// </summary>
/// <param name="quick">Answers a request on the accepting thread, or null to leave it to <paramref name="handler"/>.</param>
/// <param name="sameUserOnly">Hang up on a peer whose user the system names and isn't ours (the prompt service).</param>
internal sealed class IpcServer(string path, Func<IpcRequest, Task<IpcResponse>> handler, Func<IpcRequest, IpcResponse?>? quick = null,
    bool sameUserOnly = false) : IDisposable
{
    /// <summary>Accept loops: prompts of several shells at once each get one.</summary>
    private const int AcceptLoops = 3;
    /// <summary>
    /// The longest the accepting thread waits for a first request before handing the connection on: for the whole line,
    /// not for each read. A shell sends its request as it connects, so it is nearly always there within a millisecond.
    /// A prompt's client gives up after 100 ms (Prompt/PromptCli.SocketTimeout): up to then, waiting here is quicker
    /// than the hand-over, which on a busy machine costs the answer its time; beyond it nobody is waiting for a quick
    /// answer any more.
    /// </summary>
    private const int FirstLineWaitMs = 100;
    /// <summary>The most the accepting thread reads of a first request; a longer one is read after the hand-over.</summary>
    private const int FirstLineInlineBytes = 64 * 1024;

    /// <summary>Requests longer than this are refused (and the connection closed).</summary>
    public const int MaxLineBytes = 16 << 20;

    private Socket? _listener;
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    public string Path { get; } = path;

    public void Start()
    {
        IpcPaths.CheckSocketPath(Path); // an IOException (which StartIpc reports), not an ArgumentOutOfRangeException from Bind
        if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } dir) IpcPaths.EnsureDirectory(dir);
        // A file left by a crashed instance with our pid (pids get reused) is ours to replace.
        if (File.Exists(Path) && !IpcPaths.IsAlive(Path)) File.Delete(Path);

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(Path));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(16);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
        _listener = listener;
        var token = _stop.Token; // taken here: the loops may first run after Dispose
        // AcceptAsync, not a blocking Accept: on macOS closing the listener doesn't wake a thread blocked in accept,
        // so Dispose (and with it erikterm's exit) would wait forever.
        for (int i = 0; i < AcceptLoops; i++)
            _ = Task.Run(() => AcceptLoop(listener, token), CancellationToken.None);
    }

    private async Task AcceptLoop(Socket listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }
            if (sameUserOnly && PeerUid(client) is { } uid && UnixFiles.Supported && uid != UnixFiles.EffectiveUid)
            {
                client.Dispose();
                continue;
            }
            long connected = Stopwatch.GetTimestamp();
            var (rest, answered) = ReadFirst(client, connected);
            if (answered is { RawFollowUp: null, RawUpdates: null })
            {
                client.Dispose(); // answered in full
                continue;
            }
            _ = Task.Run(() => Serve(client, rest, answered, connected, token), CancellationToken.None); // Serve must run even when stopping: it owns the client socket
        }
    }

    /// <summary>
    /// What the client sent first, read right here: up to its first newline, for at most <see cref="FirstLineWaitMs"/>
    /// in all, and never blocking in a read (a time limit per read would let a client that sends a byte now and then
    /// keep this thread, and with it an accept loop, for as long as it likes). A whole request that <c>quick</c>
    /// answers is answered right away. Returns what is left for <see cref="Serve"/>: the bytes not yet handled, and a
    /// raw answer already sent (Serve sends its follow-up, if any, and ends the connection).
    /// </summary>
    private (byte[] Unread, IpcResponse? Answered) ReadFirst(Socket client, long connected)
    {
        if (quick is null) return ([], null);
        var got = new MemoryStream();
        var buffer = new byte[4096];
        int nl = -1;
        try
        {
            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * FirstLineWaitMs / 1000;
            while (nl < 0 && got.Length < FirstLineInlineBytes)
            {
                long left = deadline - Stopwatch.GetTimestamp();
                if (left <= 0 || !client.Poll((int)(left * 1_000_000 / Stopwatch.Frequency), SelectMode.SelectRead)) break;
                int waiting = client.Available;
                if (waiting <= 0) break; // readable with nothing to read: the client hung up
                int n = client.Receive(buffer, 0, Math.Min(buffer.Length, waiting), SocketFlags.None);
                if (n == 0) break;
                int at = Array.IndexOf(buffer, (byte)'\n', 0, n);
                if (at >= 0) nl = (int)got.Length + at;
                got.Write(buffer, 0, n);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { return (got.ToArray(), null); }
        return nl < 0 ? (got.ToArray(), null) : AnswerQuick(client, got.ToArray(), nl, connected);
    }

    /// <summary>The first request, answered here when <c>quick</c> can (see <see cref="ReadFirst"/>).</summary>
    private (byte[] Unread, IpcResponse? Answered) AnswerQuick(Socket client, byte[] got, int nl, long connected)
    {
        string line = Encoding.UTF8.GetString(got, 0, nl).TrimEnd('\r');
        if (IpcJson.DecodeRequest(line) is not { } request) return (got, null);
        request.FromPid = PeerPid(client);
        request.ConnectedAt = connected;
        IpcResponse? response;
        try { response = quick!(request); }
        catch (Exception ex) { response = IpcResponse.Failure(ex.Message); }
        if (response is null) return (got, null);
        try
        {
            if (response.RawOutput is { } raw)
            {
                client.Send(Encoding.UTF8.GetBytes(raw));
                if (response.RawFollowUp is { IsCompletedSuccessfully: true, Result: null }) response.RawFollowUp = null; // nothing to redraw
                if (response.RawFollowUp is null && response.RawUpdates is null) client.Shutdown(SocketShutdown.Send);
                return ([], response);
            }
            client.Send(Encoding.UTF8.GetBytes(IpcJson.Encode(response) + "\n"));
        }
        catch (SocketException) { return ([], response); } // gone: Serve finds the connection closed
        return (got[(nl + 1)..], null);
    }

    private async Task Serve(Socket client, byte[] rest, IpcResponse? answered, long connected, CancellationToken token)
    {
        using var _ = client;
        int peer = PeerPid(client); // who is asking: the kernel says, so a program can't claim another's pane
        await using var stream = new NetworkStream(client, ownsSocket: false);
        var reader = new LineReader(stream, rest);
        Task<string?>? nextLine = null; // already being read: the way to notice a client leaving during a late reply
        try
        {
            if (answered is not null)
            {
                await FinishRawAsync(client, stream, reader, answered, token).ConfigureAwait(false);
                return;
            }
            while (!token.IsCancellationRequested)
            {
                string? line = await (nextLine ?? ReadLine(reader, token)).ConfigureAwait(false);
                nextLine = null;
                if (line is null) return;
                if (line.Length == 0) continue;

                IpcResponse response = await Respond(line, peer, connected).ConfigureAwait(false);
                while (response.Later is { } later) // a question's answer may itself come later (wait --text of another pane)
                {
                    nextLine ??= ReadLine(reader, token);
                    if (await ClientLeft(later, nextLine).ConfigureAwait(false)) return;
                    response = await later.Task.ConfigureAwait(false);
                }
                if (response.RawOutput is { } raw) // a shell's prompt: the text alone (and its redraw), then the connection ends
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(raw), token).ConfigureAwait(false);
                    await FinishRawAsync(client, stream, reader, response, token).ConfigureAwait(false);
                    return;
                }
                byte[] bytes = Encoding.UTF8.GetBytes(IpcJson.Encode(response) + "\n");
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            // Client went away or sent garbage: drop the connection.
        }
    }

    /// <summary>
    /// After a raw answer: its follow-up (a redraw) and then its updates as they come, until the shell hangs up (it closes
    /// its end when it moves on: the next prompt, a command, or exit); then the end of the connection.
    /// </summary>
    private static async Task FinishRawAsync(Socket client, NetworkStream stream, LineReader reader, IpcResponse response, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var left = ReadLine(reader, stop.Token); // ends when the shell closes its end
            string? more = null;
            if (response.RawFollowUp is { } followUp)
            {
                if (await Task.WhenAny(followUp, left).ConfigureAwait(false) != followUp) return;
                more = followUp.IsCompletedSuccessfully ? followUp.Result : null;
                if (more is not null) await stream.WriteAsync(Encoding.UTF8.GetBytes(more), token).ConfigureAwait(false);
            }
            if (response.RawUpdates is not { } updates) return;
            await using var texts = updates(more, stop.Token).GetAsyncEnumerator(stop.Token);
            while (true)
            {
                var next = texts.MoveNextAsync().AsTask();
                if (await Task.WhenAny(next, left).ConfigureAwait(false) != next || !await next.ConfigureAwait(false)) return;
                await stream.WriteAsync(Encoding.UTF8.GetBytes(texts.Current), token).ConfigureAwait(false);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try { client.Shutdown(SocketShutdown.Send); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { /* the shell is gone already */ }
        }
    }

    /// <summary>
    /// The user at the other end of a Unix socket: SO_PEERCRED (Linux), LOCAL_PEERCRED (macOS). Null when the system won't
    /// say (Windows, where the socket's folder is the user's own).
    /// </summary>
    internal static uint? PeerUid(Socket client)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return null;
            Span<byte> cred = stackalloc byte[OperatingSystem.IsMacOS() ? 76 : 12]; // xucred { version, uid, ... } / ucred { pid, uid, gid }
            int n = OperatingSystem.IsMacOS()
                ? client.GetRawSocketOption(0 /* SOL_LOCAL */, 1 /* LOCAL_PEERCRED */, cred)
                : client.GetRawSocketOption(1 /* SOL_SOCKET */, 17 /* SO_PEERCRED */, cred);
            return n >= 8 ? BitConverter.ToUInt32(cred[4..]) : null;
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The process at the other end of a Unix socket: SO_PEERCRED (Linux), LOCAL_PEERPID (macOS),
    /// SIO_AF_UNIX_GETPEERPID (Windows). 0 when the system won't say.
    /// </summary>
    internal static int PeerPid(Socket client)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                byte[] pid = new byte[4];
                client.IOControl(0x58000100, null, pid);
                return BitConverter.ToInt32(pid);
            }
            if (OperatingSystem.IsMacOS())
            {
                Span<byte> pid = stackalloc byte[4];
                return client.GetRawSocketOption(0 /* SOL_LOCAL */, 2 /* LOCAL_PEERPID */, pid) == 4 ? BitConverter.ToInt32(pid) : 0;
            }
            Span<byte> cred = stackalloc byte[12]; // struct ucred { pid, uid, gid }
            return client.GetRawSocketOption(1 /* SOL_SOCKET */, 17 /* SO_PEERCRED */, cred) >= 4 ? BitConverter.ToInt32(cred) : 0;
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException or NotSupportedException)
        {
            return 0;
        }
    }

    private static Task<string?> ReadLine(LineReader reader, CancellationToken token) => reader.ReadLineAsync(token).AsTask();

    /// <summary>Waits for a late reply; true (and the reply is cancelled) when the client hung up first.</summary>
    private static async Task<bool> ClientLeft(TaskCompletionSource<IpcResponse> later, Task<string?> nextLine)
    {
        await Task.WhenAny(later.Task, nextLine).ConfigureAwait(false);
        if (!nextLine.IsCompleted || nextLine is { Status: TaskStatus.RanToCompletion, Result: not null }) return false; // no, or it just sent another request
        later.TrySetCanceled();
        return true;
    }

    private async Task<IpcResponse> Respond(string line, int peer, long connected)
    {
        if (IpcJson.DecodeRequest(line) is not { } request)
            return IpcResponse.Failure("malformed request (expected one JSON object per line)");
        request.FromPid = peer;
        request.ConnectedAt = connected;
        try
        {
            return await handler(request).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return IpcResponse.Failure("erikterm is shutting down");
        }
        catch (Exception ex)
        {
            return IpcResponse.Failure(ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _stop.Dispose();
        _listener?.Dispose();
        _listener = null;
        try { File.Delete(Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nothing listens on the leftover file any more */ }
    }
}

/// <summary>Reads '\n'-terminated UTF-8 lines with a length cap (StreamReader has none).</summary>
internal sealed class LineReader(Stream stream, byte[]? pending = null, int maxBytes = IpcServer.MaxLineBytes)
{
    private byte[] _buffer = pending is { Length: > 0 } ? [.. pending] : new byte[8192];
    private int _start, _end = pending?.Length ?? 0;
    private readonly MemoryStream _line = new();

    /// <summary>The next line without its terminator, or null at end of stream (a final unterminated line is returned first).</summary>
    public async ValueTask<string?> ReadLineAsync(CancellationToken token = default)
    {
        while (true)
        {
            int nl = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (nl >= 0)
            {
                KeepBuffered(nl);
                _start = nl + 1;
                return Take();
            }
            KeepBuffered(_end);
            _start = _end = 0;
            if (_buffer.Length < 8192) _buffer = new byte[8192]; // the bytes handed over at the start are used up
            if (_line.Length > maxBytes) throw new InvalidDataException("line too long");
            int n = await stream.ReadAsync(_buffer, token).ConfigureAwait(false);
            if (n == 0) return _line.Length > 0 ? Take() : null;
            _end = n;
        }
    }

    /// <summary>Memory only, so nothing here to await.</summary>
    private void KeepBuffered(int end) => _line.Write(_buffer, _start, end - _start);

    private string Take()
    {
        var bytes = _line.GetBuffer().AsSpan(0, (int)_line.Length);
        if (bytes.Length > 0 && bytes[^1] == '\r') bytes = bytes[..^1];
        string s = Encoding.UTF8.GetString(bytes);
        _line.SetLength(0);
        return s;
    }
}
