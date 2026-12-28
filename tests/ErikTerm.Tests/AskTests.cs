using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using ErikTerm.App.Cli;
using ErikTerm.App.Panes;

namespace ErikTerm.Tests;

/// <summary>`erikterm cli ask`: the page's server, the answers it gets, and the page in the todo list.</summary>
public sealed class AskTests : IDisposable
{
    private const string Sent = """{"answers":[{"key":"corner","question":"Lower?","answer":"Yes","note":null},{"key":"quay","question":null,"answer":"No","note":"too\u001b[2J wide\nreally"},{"key":"roof","answer":null}]}""";

    private readonly string _dir = Directory.CreateTempSubdirectory("et-ask-").FullName;
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private AskServer Serve()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "site", "img"));
        File.WriteAllText(Path.Combine(_dir, "site", "index.html"), "<!doctype html><meta charset=utf-8><title>Two houses</title>");
        File.WriteAllText(Path.Combine(_dir, "site", "img", "a b.png"), "picture");
        File.WriteAllText(Path.Combine(_dir, "site", ".env"), "secret");
        File.WriteAllText(Path.Combine(_dir, "outside.txt"), "secret");
        return new AskServer(Path.Combine(_dir, "site"), "index.html", name => name == "ask.js" ? "own"u8.ToArray() : null);
    }

    private static HttpRequestMessage Post(string url, string? origin, string body = Sent, string type = "application/json")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, MediaTypeHeaderValue.Parse(type)) };
        if (origin is not null) request.Headers.Add("Origin", origin);
        return request;
    }

    private static string OriginOf(AskServer server) => new Uri(server.Url).GetLeftPart(UriPartial.Authority);

    [Test]
    public async Task The_page_and_its_files_are_served_and_the_page_knows_erikterm_waits()
    {
        // Arrange
        using var server = Serve();

        // Act
        string page = await _http.GetStringAsync(server.Url);
        var picture = await _http.GetAsync(server.Url + "img/a%20b.png");
        string script = await _http.GetStringAsync(server.Url + "ask.js");

        // Assert
        await Assert.That(page).Contains("<meta name=\"erikterm-ask\"><meta charset=utf-8>");
        await Assert.That((picture.Content.Headers.ContentType!.MediaType, await picture.Content.ReadAsStringAsync())).IsEqualTo(("image/png", "picture"));
        await Assert.That(script).IsEqualTo("own"); // the one of this erikterm, whatever is in the folder
        await Assert.That(picture.Headers.CacheControl!.NoStore).IsTrue();
    }

    [Test]
    [Arguments(".env")]
    [Arguments("..%2Foutside.txt")]
    [Arguments("img/..%2F..%2Foutside.txt")]
    [Arguments("%2Fetc%2Fpasswd")]
    [Arguments("img")]
    [Arguments("nothing.png")]
    public async Task Hidden_files_and_everything_outside_the_folder_are_not_found(string path)
    {
        // Arrange
        using var server = Serve();

        // Act
        var reply = await _http.GetAsync(server.Url + path);

        // Assert
        await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)] // making a link needs a right there
    public async Task A_link_out_of_the_folder_is_not_followed()
    {
        // Arrange
        using var server = Serve();
        File.CreateSymbolicLink(Path.Combine(_dir, "site", "out.txt"), Path.Combine(_dir, "outside.txt"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "site", "up"), _dir);
        File.CreateSymbolicLink(Path.Combine(_dir, "site", "in.png"), Path.Combine(_dir, "site", "img", "a b.png"));

        // Act
        var file = await _http.GetAsync(server.Url + "out.txt");
        var folder = await _http.GetAsync(server.Url + "up/outside.txt");
        var inside = await _http.GetAsync(server.Url + "in.png");

        // Assert
        await Assert.That((file.StatusCode, folder.StatusCode, inside.StatusCode)).IsEqualTo((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.OK));
    }

    [Test]
    public async Task Without_the_secret_or_with_another_name_for_this_computer_there_is_nothing()
    {
        // Arrange
        using var server = Serve();
        var renamed = new HttpRequestMessage(HttpMethod.Get, server.Url) { Headers = { Host = "evil.example" } };

        // Act
        var guess = await _http.GetAsync(OriginOf(server) + "/");
        var other = await _http.SendAsync(renamed);

        // Assert
        await Assert.That((guess.StatusCode, other.StatusCode)).IsEqualTo((HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Only_its_own_page_can_answer_and_only_with_answers()
    {
        // Arrange
        using var server = Serve();
        string url = server.Url + "answers", own = OriginOf(server);

        // Act
        var elsewhere = await _http.SendAsync(Post(url, "https://evil.example"));
        var unnamed = await _http.SendAsync(Post(url, null));
        var form = await _http.SendAsync(Post(url, own, type: "text/plain"));
        var nonsense = await _http.SendAsync(Post(url, own, "{\"answers\":[null]}"));
        bool still = server.Answers.IsCompleted;
        var good = await _http.SendAsync(Post(url, own));
        var answers = await server.Answers.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        await Assert.That(new[] { elsewhere, unnamed, form, nonsense, good }.Select(r => (int)r.StatusCode)).IsEquivalentTo([403, 403, 415, 400, 200]);
        await Assert.That(still).IsFalse();
        await Assert.That(answers.ToText()).StartsWith("1. corner: Yes\n2. quay: No (too");
        await Assert.That(answers.ToText()).EndsWith("\n3. roof: no answer\n");
        await Assert.That(answers.ToText().Any(c => char.IsControl(c) && c != '\n')).IsFalse();
        await Assert.That(answers.ToText().Count(c => c == '\n')).IsEqualTo(3); // a note can't look like another answer
    }

    [Test]
    [Arguments("GET / HTTP/1.1\r\nHost: a\r\nHost: b\r\n\r\n")]
    [Arguments("nonsense\r\n\r\n")]
    [Arguments("POST / HTTP/1.1\r\nContent-Length: 99999999\r\n\r\n")]
    [Arguments("POST / HTTP/1.1\r\nContent-Length: -1\r\n\r\n")]
    public async Task What_is_not_a_request_ends_the_connection_and_the_server_goes_on(string bytes)
    {
        // Arrange
        using var server = Serve();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, new Uri(server.Url).Port);

        // Act
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(bytes));
        int read = await client.GetStream().ReadAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var after = await _http.GetAsync(server.Url);

        // Assert
        await Assert.That((read, after.StatusCode)).IsEqualTo((0, HttpStatusCode.OK));
    }

    [Test]
    public async Task A_new_page_has_its_script_and_style_and_nothing_is_overwritten()
    {
        // Arrange
        string dir = Path.Combine(_dir, "new");
        var error = new StringWriter();

        // Act
        int first = AskCli.New(dir, new StringWriter(), error);
        await File.WriteAllTextAsync(Path.Combine(dir, "index.html"), "mine");
        int second = AskCli.New(dir, new StringWriter(), error);

        // Assert
        await Assert.That((first, second)).IsEqualTo((0, 1));
        await Assert.That(Directory.GetFiles(dir).Select(Path.GetFileName)).IsEquivalentTo(["index.html", "ask.css", "ask.js"]);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(dir, "index.html"))).IsEqualTo("mine");
        await Assert.That(AskCli.TitleOf(Encoding.UTF8.GetString(AskCli.Resource("index.html")))).IsEqualTo("What this is about");
    }

    [Test]
    [Arguments("ask", true)]
    [Arguments("todo", true)]
    [Arguments("get-text", true)]
    [Arguments("run", true)]
    [Arguments("list", false)]
    [Arguments(null, false)]
    public async Task What_agents_read_and_write_is_utf8_on_windows(string? command, bool expected)
    {
        // Act
        bool utf8 = CliMain.IsForAgents(command);

        // Assert
        await Assert.That(utf8).IsEqualTo(expected);
    }

    // ---- In the todo list -----------------------------------------------------------------------

    private static readonly TodoPage Houses = new("Two houses", "http://127.0.0.1:4000/x/");

    private static TodoList List(string markdown) => TodoList.Parse(markdown, out _)!;

    [Test]
    public async Task A_page_joins_the_review_section_and_stays_when_the_list_changes()
    {
        // Arrange
        var view = new TodoView(List("- [ ] Push\n## Review\n- [ ] Notes\n## Later\n- [ ] More"), DateTime.UnixEpoch);

        // Act
        view.Add(Houses, 1000, 0, DateTime.UnixEpoch);
        string[] joined = [.. view.List.Lines.Select(l => l.Text)];
        view.Show(List("- [x] Push"), 1000, 0, DateTime.UnixEpoch);

        // Assert
        await Assert.That(joined).IsEquivalentTo(["Push", "Review", "Notes", "Two houses", "Later", "More"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(view.List.Lines.Select(l => l.Text)).IsEquivalentTo(["Push", "Review", "Two houses"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(view.List.ToReview).IsEqualTo(1);
    }

    [Test]
    public async Task An_answered_page_is_ticked_off_until_its_program_removes_it()
    {
        // Arrange
        var view = new TodoView(TodoList.Empty, DateTime.UnixEpoch, [Houses]);

        // Act
        view.Answered(Houses, 1000, 0, DateTime.UnixEpoch);
        var ticked = view.List.Lines[^1];
        bool unknown = view.Remove("Three houses", 1000, 0, DateTime.UnixEpoch);
        bool removed = view.Remove("Two houses", 1000, 0, DateTime.UnixEpoch);

        // Assert
        await Assert.That((ticked.State, ticked.Link)).IsEqualTo((TodoState.Done, Houses.Url));
        await Assert.That((unknown, removed, view.List.Lines.Count)).IsEqualTo((false, true, 0));
    }

    [Test]
    public async Task A_list_waits_until_every_page_has_its_answers()
    {
        // Arrange
        var bridge = new TodoPage("Bridge", "http://127.0.0.1:4001/y/");
        var view = new TodoView(List("- [x] Push"), DateTime.UnixEpoch, [Houses, bridge]);

        // Act
        var first = view.WaitsOn;
        view.Answered(Houses, 1000, 0, DateTime.UnixEpoch);
        var second = view.WaitsOn;
        view.Answered(bridge, 1000, 0, DateTime.UnixEpoch);

        // Assert
        await Assert.That((first, second, view.WaitsOn)).IsEqualTo((Houses, bridge, null));
    }

    [Test]
    public async Task An_item_of_the_list_itself_is_removed_by_the_text_it_shows()
    {
        // Arrange
        var view = new TodoView(List("# T\n- [ ] Push\n## Review\n- [ ] [Pull **request** 155](https://a.b/155)\n- [ ] Notes"), DateTime.UnixEpoch);

        // Act
        bool removed = view.Remove("Pull request 155", 1000, 0, DateTime.UnixEpoch);

        // Assert
        await Assert.That(removed).IsTrue();
        await Assert.That((view.List.Title, string.Join(',', view.List.Lines.Select(l => l.Text)))).IsEqualTo(("T", "Push,Review,Notes"));
    }
}
