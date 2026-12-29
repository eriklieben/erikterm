using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ErikTerm.App.Cli;

/// <summary>
/// The web server of `erikterm cli ask`: the files of one folder, and the page's answers back. Only this computer
/// reaches it, everything is below a secret path, and a request must name the server's own address (so a site that
/// makes its name point here gets nothing) and, to answer, come from its own page. It ends with the command.
/// </summary>
internal sealed class AskServer : IDisposable
{
    public const int MaxHead = 16 * 1024, MaxBody = 256 * 1024, MaxImage = 20 * 1024 * 1024, MaxImages = 40;
    /// <summary>Where the user's images go, in the folder.</summary>
    public const string ImageFolder = "answers";
    private const int MaxClients = 32;
    private static readonly TimeSpan ClientTime = TimeSpan.FromSeconds(30);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<AskAnswers> _answers = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _clients = new(MaxClients);
    private readonly string _root, _page, _token, _host, _origin;
    private const string OriginHeader = "Origin", PlainText = "text/plain; charset=utf-8";
    private readonly Func<string, byte[]?> _own;
    private readonly Action<bool>? _permit;
    /// <summary>The images saved so far, as the page knows them: "answers/corner-house-1.png". Its own lock.</summary>
    private readonly HashSet<string> _images = [];

    /// <param name="root">The folder.</param>
    /// <param name="page">The file in it that is the page.</param>
    /// <param name="own">A file erikterm serves itself (ask.js, ask.css, the theme's colours, Mermaid); null: the folder's.</param>
    /// <param name="permit">The user allows Mermaid's download, or doesn't.</param>
    /// <param name="spot">Where to be, when that is free; null: anywhere.</param>
    public AskServer(string root, string page, Func<string, byte[]?> own, Action<bool>? permit = null, AskSpot? spot = null)
    {
        (_root, _page, _own, _permit) = (Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), page, own, permit);
        (_listener, _token) = Listen(spot);
        Spot = new AskSpot(((IPEndPoint)_listener.LocalEndpoint).Port, _token);
        _host = $"127.0.0.1:{Spot.Port}";
        #pragma warning disable S5332 // the server is on this computer and only it can connect: nothing to encrypt
        _origin = "http://" + _host;
        #pragma warning restore S5332
        _ = AcceptAsync();
    }

    private static (TcpListener Listener, string Token) Listen(AskSpot? spot)
    {
        if (spot is not null)
        {
            var again = new TcpListener(IPAddress.Loopback, spot.Port);
            try
            {
                again.Start();
                return (again, spot.Token);
            }
            catch (SocketException) { again.Dispose(); /* another program has the port now */ }
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (listener, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
    }

    public string Url => $"{_origin}/{_token}/";
    public AskSpot Spot { get; }

    /// <summary>The answers, once the page has sent them and was told so.</summary>
    public Task<AskAnswers> Answers => _answers.Task;

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                await _clients.WaitAsync(_stop.Token).ConfigureAwait(false);
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = ServeAsync(client);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { /* the command ends */ }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                using var time = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                time.CancelAfter(ClientTime);
                var stream = client.GetStream();
                if (await ReadAsync(stream, time.Token).ConfigureAwait(false) is not { } request) return;
                var (reply, answers) = await Task.Run(() => Answer(request), time.Token).ConfigureAwait(false); // a download may take a while
                await stream.WriteAsync(reply.ToBytes(withBody: request.Method != "HEAD"), time.Token).ConfigureAwait(false);
                await stream.FlushAsync(time.Token).ConfigureAwait(false);
                client.Client.Shutdown(SocketShutdown.Send);
                if (answers is not null) _answers.TrySetResult(answers);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { /* the browser went away */ }
        finally { _clients.Release(); }
    }

    internal sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body);

    internal sealed record Reply(int Status, string Reason, string Type, byte[] Body)
    {
        public static Reply NotFound => Plain(404, "Not Found");
        public static Reply Forbidden => Plain(403, "Forbidden");

        public static Reply Plain(int status, string reason) => new(status, reason, PlainText, Encoding.UTF8.GetBytes(reason));

        public byte[] ToBytes(bool withBody)
        {
            string head = $"HTTP/1.1 {Status} {Reason}\r\nContent-Type: {Type}\r\nContent-Length: {Body.Length}\r\nCache-Control: no-store\r\n"
                + "X-Content-Type-Options: nosniff\r\nReferrer-Policy: same-origin\r\nCross-Origin-Resource-Policy: same-origin\r\nX-Frame-Options: DENY\r\nConnection: close\r\n\r\n";
            return [.. Encoding.ASCII.GetBytes(head), .. withBody ? Body : []];
        }
    }

    /// <summary>One request; null when it isn't one, or is too large.</summary>
    private async Task<Request?> ReadAsync(Stream stream, CancellationToken cancel)
    {
        var buffer = new byte[MaxHead];
        int have = 0, end;
        while ((end = buffer.AsSpan(0, have).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (have == buffer.Length) return null;
            int read = await stream.ReadAsync(buffer.AsMemory(have), cancel).ConfigureAwait(false);
            if (read == 0) return null;
            have += read;
        }
        string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length != 3) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim())) return null; // twice: which one counts isn't clear
        }
        int length = 0;
        if (headers.TryGetValue("Content-Length", out string? text) && !(int.TryParse(text, out length) && length >= 0 && length <= Limit(first[0], first[1], headers))) return null;
        var body = new byte[length];
        int early = Math.Min(length, have - end - 4);
        buffer.AsSpan(end + 4, early).CopyTo(body);
        await stream.ReadExactlyAsync(body.AsMemory(early), cancel).ConfigureAwait(false);
        return new Request(first[0], first[1], headers, body);
    }

    /// <summary>The most a request may carry: an image of this page is far larger than anything else.</summary>
    private int Limit(string method, string path, Dictionary<string, string> headers) =>
        method == "POST" && path.StartsWith($"/{_token}/images?", StringComparison.Ordinal) && headers.GetValueOrDefault(OriginHeader) == _origin ? MaxImage : MaxBody;

    internal (Reply Reply, AskAnswers? Answers) Answer(Request request)
    {
        if (request.Headers.GetValueOrDefault("Host") != _host) return (Reply.Forbidden, null);
        string prefix = $"/{_token}/", path = request.Path.Split('?')[0];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(path.Length >= prefix.Length ? path[..prefix.Length] : path), Encoding.UTF8.GetBytes(prefix)))
            return (Reply.NotFound, null);
        string name = Uri.UnescapeDataString(path[prefix.Length..]);
        if (request.Method == "POST" && name == "answers") return Receive(request);
        if (request.Method == "POST" && name == "images") return (SaveImage(request), null);
        if (request.Method == "POST" && name == "mermaid") return (Permit(request), null);
        return (request.Method is "GET" or "HEAD" ? File(name) : Reply.Plain(405, "Method Not Allowed"), null);
    }

    private (Reply, AskAnswers?) Receive(Request request)
    {
        if (request.Headers.GetValueOrDefault(OriginHeader) != _origin) return (Reply.Forbidden, null);
        if (request.Headers.GetValueOrDefault("Content-Type")?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true) return (Reply.Plain(415, "Unsupported Media Type"), null);
        if (AskAnswers.Parse(request.Body) is not { } answers) return (Reply.Plain(400, "Bad Request"), null);
        lock (_images) return (Reply.Plain(200, "OK"), answers.WithImagesIn(_images));
    }

    /// <summary>
    /// "POST images?QUESTION": saves an image the user added to a question, under a name made here, and answers with that
    /// name. By its first bytes, not by what the page says it is.
    /// </summary>
    private Reply SaveImage(Request request)
    {
        if (request.Headers.GetValueOrDefault(OriginHeader) != _origin) return Reply.Forbidden;
        if (ImageExtension(request.Body) is not { } extension) return Reply.Plain(415, "Unsupported Media Type");
        string question = Uri.UnescapeDataString(request.Path[(request.Path.IndexOf('?') + 1)..]);
        string stem = string.Concat(question.Take(40).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-'));
        if (stem.Length == 0) stem = "image";
        lock (_images)
        {
            if (_images.Count >= MaxImages) return Reply.Plain(413, "Content Too Large");
            try
            {
                string folder = Path.Combine(_root, ImageFolder);
                if (!Within(folder)) return Reply.Forbidden; // a link out of the folder
                Directory.CreateDirectory(folder);
                int n = 1;
                while (Path.Exists(Path.Combine(folder, $"{stem}-{n}{extension}"))) n++;
                string name = $"{stem}-{n}{extension}";
                using (var file = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write)) file.Write(request.Body);
                name = $"{ImageFolder}/{name}";
                _images.Add(name);
                return new Reply(200, "OK", PlainText, Encoding.UTF8.GetBytes(name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Reply.Plain(500, "Internal Server Error"); }
        }
    }

    internal static string? ImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return ".png";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ".jpg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return ".gif";
        return bytes.Length > 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8) ? ".webp" : null;
    }

    /// <summary>A file of the folder: nothing hidden, and nothing a link in it leads to outside of it.</summary>
    private Reply File(string name)
    {
        if (name.Length == 0) name = _page;
        try
        {
            if (_own(name) is { } own) return new Reply(200, "OK", TypeOf(name), own);
        }
        catch (MermaidMissingException ex) { return Missing(ex); }
        string[] parts = name.Replace('\\', '/').Split('/');
        if (Array.Exists(parts, p => p.StartsWith('.') || p.Contains(':') || p.Contains('\0'))) return Reply.NotFound;
        try
        {
            string path = Path.GetFullPath(Path.Combine(_root, Path.Combine(parts)));
            if (Directory.Exists(path)) path = Path.Combine(path, "index.html");
            if (!Within(path) || !System.IO.File.Exists(path)) return Reply.NotFound;
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            string type = TypeOf(path);
            return new Reply(200, "OK", type, name == _page ? Marked(bytes) : bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return Reply.NotFound; }
    }

    /// <summary>403: the page may ask the user for it.</summary>
    private static Reply Missing(MermaidMissingException ex) => new(ex.Asks ? 403 : 503, ex.Asks ? "Forbidden" : "Service Unavailable", PlainText, Encoding.UTF8.GetBytes(ex.Message));

    /// <summary>"POST mermaid": whether the user allows its download ("yes" or "no"). Only the page itself can say so.</summary>
    private Reply Permit(Request request)
    {
        if (request.Headers.GetValueOrDefault(OriginHeader) != _origin || _permit is null) return Reply.Forbidden;
        try { _permit(request.Body.AsSpan().SequenceEqual("yes"u8)); }
        catch (MermaidMissingException ex) { return Missing(ex); }
        return Reply.Plain(200, "OK");
    }

    private bool Within(string path)
    {
        string root = _root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.Ordinal)) return false;
        for (string? at = path; at is not null && at.Length > _root.Length; at = Path.GetDirectoryName(at))
        {
            FileSystemInfo info = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
            if (info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true)?.FullName.StartsWith(root, StringComparison.Ordinal) != true) return false;
        }
        return true;
    }

    /// <summary>The page with the mark ask.js knows this server by, which the same page from another server lacks.</summary>
    private static byte[] Marked(byte[] page)
    {
        const string Mark = "<meta name=\"erikterm-ask\">";
        string html = Encoding.UTF8.GetString(page);
        int at = html.IndexOf("<meta", StringComparison.OrdinalIgnoreCase);
        if (at < 0) at = html.IndexOf("<title", StringComparison.OrdinalIgnoreCase);
        return Encoding.UTF8.GetBytes(at < 0 ? html + Mark : html.Insert(at, Mark));
    }

    private static string TypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".json" => "application/json",
        ".txt" or ".md" => PlainText,
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".pdf" => "application/pdf",
        ".woff2" => "font/woff2",
        _ => "application/octet-stream",
    };

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        _stop.Dispose();
    }
}
