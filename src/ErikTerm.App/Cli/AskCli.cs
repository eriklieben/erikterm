using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ErikTerm.App.Ipc;
using ErikTerm.Core;

namespace ErikTerm.App.Cli;

/// <summary>One answer of a page of questions.</summary>
/// <param name="Images">What the user added to it, saved next to the page: "answers/corner-house-1.png".</param>
internal sealed record AskAnswer(string Key, string? Question, string? Answer, string? Note,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? Images = null);

/// <summary>What a page of questions sends (contrib/ask/ask.js), and what answers.json has.</summary>
internal sealed record AskAnswers(List<AskAnswer> Answers)
{
    private const int MaxAnswers = 500, MaxText = 4000;

    /// <summary>Null: not a page's answers. Control characters go: this ends up in a terminal.</summary>
    public static AskAnswers? Parse(ReadOnlySpan<byte> json)
    {
        AskAnswers? read;
        try { read = JsonSerializer.Deserialize(json, AskJson.Default.AskAnswers); }
        catch (JsonException) { return null; }
        if (read?.Answers is not { Count: > 0 and <= MaxAnswers } all || all.Exists(a => a is null || Clean(a.Key) is null)) return null;
        return new AskAnswers(all.ConvertAll(a => new AskAnswer(Clean(a.Key)!, Clean(a.Question), Clean(a.Answer), Clean(a.Note), a.Images)));
    }

    /// <summary>With only the images that are in <paramref name="saved"/>: a page can't name another file.</summary>
    public AskAnswers WithImagesIn(IReadOnlySet<string> saved) =>
        new(Answers.ConvertAll(a => a with { Images = a.Images?.FindAll(i => i is not null && saved.Contains(i)) is { Count: > 0 } own ? own : null }));

    private static string? Clean(string? text)
    {
        if (text?.Length > MaxText) text = text[..MaxText];
        return CommandLineText.Clean(text ?? "") is { Length: > 0 } clean ? clean : null;
    }

    /// <summary>"1. corner-house: Yes (a note)", a line each, and one below it for each image: "   image: /home/me/page/answers/corner-house-1.png".</summary>
    /// <param name="root">The page's folder.</param>
    public string ToText(string root)
    {
        var text = new StringBuilder();
        for (int i = 0; i < Answers.Count; i++)
        {
            var a = Answers[i];
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {a.Key}: {a.Answer ?? "no answer"}");
            if (a.Note is { } note) text.Append(CultureInfo.InvariantCulture, $" ({note})");
            text.Append('\n');
            foreach (string image in a.Images ?? []) text.Append(CultureInfo.InvariantCulture, $"   image: {Path.GetFullPath(Path.Combine(root, image))}\n");
        }
        return text.ToString();
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(AskAnswers))]
internal sealed partial class AskJson : JsonSerializerContext;

/// <summary>
/// `erikterm cli ask DIR`: serves a page with questions for the user (<see cref="AskServer"/>), puts it in the
/// caller's to-do list, and prints the answers when the user sends them. `--new DIR` writes a page to start from
/// (contrib/ask), which also works from any other web server, with "Copy answers".
/// </summary>
internal static partial class AskCli
{
    public const string Command = "ask";
    private const string Page = "index.html", Script = "ask.js", Style = "ask.css", Colours = "ask-theme.css", Mermaid = "ask-mermaid.js", Round = "ask-round", AnswersFile = "answers.json";

    /// <summary>--new: nothing that exists is overwritten.</summary>
    public static int New(string dir, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            string root = Path.GetFullPath(dir), page = Path.Combine(root, Page);
            if (File.Exists(page)) return Fail(stderr, $"{page} exists already");
            Directory.CreateDirectory(root);
            foreach (string name in new[] { Script, Style, Page }) File.WriteAllBytes(Path.Combine(root, name), Resource(name));
            stdout.WriteLine(page);
            return CliExit.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return Fail(stderr, ex.Message); }
    }

    public static int Run(IpcRequest request, string socket, TextWriter stdout, TextWriter stderr)
    {
        string path = Path.GetFullPath(request.Text!);
        bool isFile = File.Exists(path);
        string root = isFile ? Path.GetDirectoryName(path)! : path, page = isFile ? Path.GetFileName(path) : Page;
        if (!File.Exists(Path.Combine(root, page))) return Fail(stderr, $"no page at {Path.Combine(root, page)}; start one with: erikterm cli ask --new DIR");

        using var stop = new CancellationTokenSource();
        void OnSignal(PosixSignalContext c)
        {
            c.Cancel = true; // leave the to-do list as it should be first
            stop.Cancel();
        }
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);

        string title = CommandLineText.Clean(request.Title ?? TitleOf(File.ReadAllText(Path.Combine(root, page))) ?? Path.GetFileName(root));
        var look = new Look();
        var mermaid = AskMermaid.Default();
        var addresses = new AskAddress(IpcPaths.Directory(), socket, TimeProvider.System);
        byte[] round = System.Text.Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N")); // tells the page a next one from itself
        using var server = new AskServer(root, page, name => name switch
        {
            Script => Resource(Script),
            Style => look.StyleSheet(),
            Colours => look.Theme(),
            Mermaid => Diagrams(mermaid),
            Round => round,
            _ => null,
        }, mermaid.Allow, addresses.Take(request.PaneId));
        var shown = Tell(socket, request, title, server.Url, null, out string? problem);
        if (shown is null) return Fail(stderr, problem!);
        look.Start(shown.Css, shown.CssFollows == true ? () => Tell(socket, request, title, server.Url, ThemeState, out _)?.Css : null);
        stderr.WriteLine($"Waiting for the user's answers to \"{title}\": {server.Url}");
        if (shown.Output is { } note) stderr.Write(note);
        int exit = Wait(server, new Asked(request, socket, title, root), stop.Token, stdout, stderr);
        if (exit == CliExit.Ok) addresses.Keep(request.PaneId, server.Spot); // the user's tab is still there
        return exit;
    }

    /// <summary>The <see cref="IpcRequest.State"/> that only asks for the colours.</summary>
    public const string ThemeState = "theme";

    private static byte[] Diagrams(AskMermaid mermaid)
    {
        byte[] script = mermaid.Script();
        _ = Task.Run(mermaid.Update);
        return script;
    }

    /// <summary>The page's colours: those of the window's theme, asked for again when the page does and the last answer is over a second old.</summary>
    internal sealed class Look
    {
        private readonly Lock _gate = new();
        private Func<string?>? _ask;
        private string _css = "";
        private long _asked;

        /// <param name="ask">The theme's colours now, null when erikterm doesn't answer; null: this erikterm doesn't know the question.</param>
        public void Start(string? css, Func<string?>? ask)
        {
            lock (_gate) (_css, _ask, _asked) = (css ?? "", ask, Environment.TickCount64);
        }

        public byte[] StyleSheet()
        {
            lock (_gate) return [.. Resource(AskCli.Style), .. Encoding.UTF8.GetBytes(_css)];
        }

        /// <summary>Null: they don't follow, and the page stops asking.</summary>
        public byte[]? Theme()
        {
            lock (_gate)
            {
                if (_ask is null) return null;
                if (Environment.TickCount64 - _asked >= 1000)
                {
                    _css = _ask() ?? _css;
                    _asked = Environment.TickCount64;
                }
                return Encoding.UTF8.GetBytes(_css);
            }
        }
    }

    private sealed record Asked(IpcRequest Request, string Socket, string Title, string Root);

    private static int Wait(AskServer server, Asked asked, CancellationToken stop, TextWriter stdout, TextWriter stderr)
    {
        var (request, socket, title, root) = asked;
        AskAnswers answers;
        try
        {
            var limit = request.TimeoutMs is { } ms ? TimeSpan.FromMilliseconds(ms) : Timeout.InfiniteTimeSpan;
            answers = server.Answers.WaitAsync(limit, stop).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            Tell(socket, request, title, server.Url, "gone", out _); // the address no longer works
            stderr.WriteLine($"erikterm cli: {(ex is TimeoutException ? "timed out" : "stopped")} without answers");
            return ex is TimeoutException ? RunExit.TimedOut : RunExit.Interrupted;
        }
        stdout.WriteLine($"The user answered \"{title}\":");
        stdout.Write(answers.ToText(root));
        stdout.Flush();
        Save(Path.Combine(root, AnswersFile), answers, stderr);
        Tell(socket, request, title, server.Url, "answered", out _);
        return CliExit.Ok;
    }

    /// <summary>For a caller that no longer waits when the answers come.</summary>
    private static void Save(string path, AskAnswers answers, TextWriter stderr)
    {
        try { File.WriteAllText(path, JsonSerializer.Serialize(answers, AskJson.Default.AskAnswers) + "\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stderr.WriteLine($"erikterm cli: the answers aren't saved: {ex.Message}"); }
    }

    /// <summary>Has erikterm show the page in the caller's to-do list, or say what became of it.</summary>
    private static IpcResponse? Tell(string socket, IpcRequest from, string title, string url, string? state, out string? problem)
    {
        var tell = new IpcRequest
        {
            Command = Command, PaneId = from.PaneId, CallerPaneId = from.CallerPaneId, Text = title, Url = url, State = state,
        };
        problem = null;
        try
        {
            var response = IpcClient.Send(socket, tell);
            if (response.Ok) return response;
            problem = response.Error ?? "failed";
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException) { problem = $"{socket}: {ex.Message}"; }
        return null;
    }

    internal static string? TitleOf(string html) => TitleElement().Match(html) is { Success: true } m && System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() is { Length: > 0 } title ? title : null;

    [GeneratedRegex(@"<title[^>]*>([^<]*)</title>", RegexOptions.IgnoreCase)]
    private static partial Regex TitleElement();

    internal static byte[] Resource(string name)
    {
        using var stream = typeof(AskCli).Assembly.GetManifestResourceStream("ask/" + name) ?? throw new InvalidOperationException($"no resource ask/{name}");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static int Fail(TextWriter stderr, string message)
    {
        stderr.WriteLine($"erikterm cli: {message}");
        return CliExit.Failed;
    }
}
