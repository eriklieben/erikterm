using System.Net.Sockets;
using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>What <c>erikterm prompt print</c> asks a socket and takes as an answer (<see cref="PromptSocket"/>).</summary>
public class PromptSocketTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>Every field filled in, so a field added later without being sent fails here.</summary>
    private static PromptQuery Full() => new()
    {
        Shell = "fish", Cwd = "/home/me/a \"quoted\"\\ näme\n💡", Exit = -3, DurationMs = 5_000_000_000, Width = 120, Path = "/usr/bin:/bin",
        Raw = true, First = true,
        Facts = new PromptFacts { Elevated = true, Ssh = true, Container = true, Codespaces = true, User = "me", Host = "here", Erikterm = true, Os = "arch" },
    };

    private static object?[] Values(object of) => [.. of.GetType().GetProperties().Where(p => p.PropertyType != typeof(PromptFacts)).Select(p => p.GetValue(of))];

    [Test]
    public async Task The_request_says_every_field_the_way_the_other_side_reads_it()
    {
        // Arrange
        var query = Full();

        // Act
        string line = Encoding.UTF8.GetString(PromptSocket.Request(query));
        var read = IpcJson.DecodeRequest(line)!;

        // Assert
        await Assert.That(line.IndexOf('\n')).IsEqualTo(line.Length - 1);
        await Assert.That(read.Command).IsEqualTo("prompt");
        await Assert.That(Values(read.ShellPrompt!)).IsEquivalentTo(Values(query));
        await Assert.That(Values(read.ShellPrompt!.Facts!)).IsEquivalentTo(Values(query.Facts!));
        await Assert.That(Values(query.Facts!)).DoesNotContain((object?)null).And.DoesNotContain(false);
        await Assert.That(Values(query).Count(v => v is null or false)).IsEqualTo(1); // Redraw: never asked for
    }

    [Test]
    public async Task What_a_shell_does_not_know_is_left_out()
    {
        // Arrange
        var query = new PromptQuery { Shell = "bash", Cwd = "/" };

        // Act
        var read = IpcJson.DecodeRequest(Encoding.UTF8.GetString(PromptSocket.Request(query)))!.ShellPrompt!;

        // Assert
        await Assert.That(read.Exit is null && read.DurationMs is null && read.Width is null && read.Path is null && read.Facts is null).IsTrue();
    }

    [Test]
    [Arguments("left\u001fright\u001f> ", "left\u001fright\u001f> ")]
    [Arguments("left\u001fright", null)]
    [Arguments("", null)]
    [Arguments("{\"ok\":false,\"error\":\"no prompt here\"}\n", null)]
    public async Task Only_a_whole_prompt_is_an_answer(string sent, string? expected)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        using var peer = new Peer(tmp, sent, hangUp: true);

        // Act
        string? answer = PromptSocket.Ask(peer.Path, Full(), Patience);

        // Assert
        await Assert.That(answer).IsEqualTo(expected);
    }

    [Test]
    public async Task An_error_is_known_at_once_though_the_connection_stays_open()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        using var peer = new Peer(tmp, "{\"ok\":false,\"error\":\"no prompt here\"}\n", hangUp: false);

        // Act
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? answer = PromptSocket.Ask(peer.Path, Full(), Patience);

        // Assert
        await Assert.That(answer).IsNull();
        await Assert.That(clock.Elapsed).IsLessThan(Patience);
    }

    [Test]
    public async Task A_socket_that_says_nothing_is_given_up_in_time()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        using var peer = new Peer(tmp, "", hangUp: false);

        // Act
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? answer = PromptCli.Ask(peer.Path, Full());

        // Assert
        await Assert.That(answer).IsNull();
        await Assert.That(clock.Elapsed).IsLessThan(Patience);
    }

    [Test]
    public async Task A_long_prompt_arrives_whole()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string prompt = new string('é', 50_000) + "\u001f\u001f";
        using var peer = new Peer(tmp, prompt, hangUp: true);

        // Act
        string? answer = PromptSocket.Ask(peer.Path, Full(), Patience);

        // Assert
        await Assert.That(answer).IsEqualTo(prompt);
    }

    /// <summary>Something on a socket that reads one request, sends <c>answer</c> and hangs up or stays.</summary>
    private sealed class Peer : IDisposable
    {
        private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly ManualResetEventSlim _over = new();
        private readonly Task _task;

        public Peer(PromptTempDir tmp, string answer, bool hangUp)
        {
            Path = System.IO.Path.Combine(tmp.Path, "p.sock");
            _listener.Bind(new UnixDomainSocketEndPoint(Path));
            _listener.Listen(1);
            _task = Task.Run(() => Serve(answer, hangUp));
        }

        public string Path { get; }

        private void Serve(string answer, bool hangUp)
        {
            using var client = _listener.Accept();
            client.Receive(new byte[8192]);
            client.Send(Encoding.UTF8.GetBytes(answer));
            if (!hangUp) _over.Wait(Patience);
        }

        public void Dispose()
        {
            _over.Set();
            _task.Wait(Patience);
            _listener.Dispose();
            _over.Dispose();
        }
    }
}
