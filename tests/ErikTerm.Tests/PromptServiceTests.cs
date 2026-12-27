using System.Net.Sockets;
using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// The prompt's speed-ups: the redraw after git, the answer reused and checked after, the accepting thread's quick answer,
/// the prompt service outside erikterm and the cached init script.
/// </summary>
public class PromptServiceTests
{
    private const string Rs = "\u001e";

    /// <summary>A folder that is a git work tree as far as GitHead can tell (no git needed): branch main.</summary>
    private static string Repo(PromptTempDir tmp)
    {
        tmp.File(Path.Combine("repo", ".git", "HEAD"), "ref: refs/heads/main\n");
        return tmp.Sub("repo");
    }

    private static Settings Plain(params string[] segments) =>
        new() { Prompt = new PromptSettings { Preset = PromptPreset.Plain, Names = segments, NerdGlyphs = false, BlankLine = false } };

    private static GitPromptInfo Changed(GitHead head, int untracked) =>
        new(head.Branch, false, new GitStatusInfo { Working = new GitCounts { Untracked = untracked } }, 0, 0);

    private static IpcRequest Raw(string cwd, bool redraw = true, long? ms = null) => new()
    {
        Command = "prompt",
        ShellPrompt = new PromptQuery
        {
            Shell = "zsh", Cwd = cwd, Raw = true, Redraw = redraw, Width = 80, DurationMs = ms, Path = "/usr/bin", Facts = new PromptFacts { User = "u" },
        },
    };

    // ---- The git cache --------------------------------------------------------------------------------------------------

    [Test]
    public async Task The_cache_tells_the_run_going_and_peeks_without_starting_one()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        var gate = new ManualResetEventSlim();
        int runs = 0;
        var source = new CachedGitSource(waitMs: 0, run: (h, _) => { Interlocked.Increment(ref runs); gate.Wait(5000); return Changed(h, 3); });
        var head = GitHead.Find(repo)!;

        // Act
        var before = source.Peek.Get(head);
        var first = source.Get(head);
        var pending = source.Pending(head.Root);
        gate.Set();
        await pending!;
        var after = source.Peek.Get(head);

        // Assert
        await Assert.That(before!.Status).IsNull();
        await Assert.That(first!.Status).IsNull();
        await Assert.That(after!.Status!.Working.Untracked).IsEqualTo(3);
        await Assert.That(source.Pending(head.Root) is null).IsTrue();
        await Assert.That(runs).IsEqualTo(1);
    }

    // ---- Redraw and reuse -----------------------------------------------------------------------------------------------

    [Test]
    public async Task A_redraw_request_gets_the_prompt_again_once_git_changed_it()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        var gate = new ManualResetEventSlim();
        var git = new CachedGitSource(waitMs: 0, run: (h, _) => { gate.Wait(5000); return Changed(h, 2); });
        var settings = Plain("git");
        var service = new PromptService(() => settings, git);

        // Act
        var response = service.Prompt(Raw(repo));
        gate.Set();
        string? again = await response.RawFollowUp!;

        // Assert
        await Assert.That(response.RawOutput).EndsWith(Rs).And.Contains("main").And.DoesNotContain("?2");
        await Assert.That(again).EndsWith(Rs).And.Contains("?2");
    }

    [Test]
    public async Task A_shell_that_can_redraw_does_not_wait_for_a_slow_git_and_another_one_does()
    {
        // Arrange: git answers only once it is let go; the wait for a shell that can't redraw is far longer than that takes
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        using var gate = new ManualResetEventSlim();
        var git = new CachedGitSource(waitMs: 20_000, run: (h, _) => { gate.Wait(20_000); return Changed(h, 2); }, redrawnWaitMs: 1);
        var settings = Plain("git");
        var service = new PromptService(() => settings, git);

        // Act: the first answer comes while git is still held up
        var redrawn = service.Prompt(Raw(repo));
        var waiting = Task.Run(() => service.Prompt(Raw(repo, redraw: false)));
        gate.Set();
        string? again = await redrawn.RawFollowUp!;
        var waited = await waiting;

        // Assert
        await Assert.That(redrawn.RawOutput).Contains("main").And.DoesNotContain("?2");
        await Assert.That(again).Contains("?2");
        await Assert.That(waited.RawOutput).Contains("?2");
    }

    [Test]
    public async Task The_same_prompt_again_is_answered_at_once_and_checked_after()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        int untracked = 1;
        var git = new CachedGitSource(waitMs: 2000, run: (h, _) => Changed(h, untracked));
        var settings = Plain("git");
        var service = new PromptService(() => settings, git);
        var first = service.Prompt(Raw(repo));
        await first.RawFollowUp!;

        // Act: the same request; meanwhile git sees another file
        untracked = 4;
        var reused = service.Prompt(Raw(repo, ms: 100));
        string? check = await reused.RawFollowUp!;
        var after = service.Prompt(Raw(repo));

        // Assert: a short duration doesn't count; the answer comes from before, the check sends the new one
        await Assert.That(first.RawOutput).Contains("?1");
        await Assert.That(reused.RawOutput).IsEqualTo(first.RawOutput);
        await Assert.That(check).Contains("?4");
        await Assert.That(after.RawOutput).Contains("?4");
    }

    [Test]
    public async Task Nothing_is_reused_for_another_request_or_with_the_time_shown()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        var git = new CachedGitSource(waitMs: 2000, run: (h, _) => Changed(h, 1));
        var settings = Plain("git", "time");
        var service = new PromptService(() => settings, git);
        var first = service.Prompt(Raw(repo));
        await first.RawFollowUp!;

        // Act
        var timed = service.Prompt(Raw(repo));
        var plain = service.Prompt(Raw(repo, redraw: false));
        var text = service.Prompt(new IpcRequest { Command = "prompt", ShellPrompt = new PromptQuery { Shell = "bash", Cwd = repo } });

        // Assert: with the clock in it the prompt is drawn anew; old clients get the text alone
        await Assert.That(await timed.RawFollowUp!).IsNull();
        await Assert.That(plain.RawOutput).DoesNotContain(Rs);
        await Assert.That(plain.RawFollowUp is null).IsTrue();
        await Assert.That(text.Output).Contains("main");
    }

    [Test]
    public async Task A_reused_answer_that_is_still_right_is_not_sent_again_and_old_answers_are_let_go()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        var git = new CachedGitSource(waitMs: 2000, run: (h, _) => Changed(h, 1));
        var settings = Plain("git", "duration");
        var service = new PromptService(() => settings, git);
        await service.Prompt(Raw(repo, ms: 60_000)).RawFollowUp!;

        // Act
        var again = service.Prompt(Raw(repo, ms: 60_000));
        string? check = await again.RawFollowUp!;
        for (int width = 1; width <= PromptService.MaxShown + 1; width++)
            service.Prompt(new IpcRequest { Command = "prompt", ShellPrompt = new PromptQuery { Shell = "zsh", Cwd = tmp.Path, Raw = true, Redraw = true, Width = width } });
        var after = service.Prompt(Raw(repo, ms: 60_000));

        // Assert: the long command's duration is part of it; the same answer twice needs no redraw
        await Assert.That(again.RawOutput).Contains("1m");
        await Assert.That(check).IsNull();
        await Assert.That(await after.RawFollowUp!).IsNull(); // drawn anew after the clear-out: git is still the same
    }

    [Test]
    public async Task Outside_a_repository_there_is_nothing_to_redraw()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var settings = Plain("path");
        var service = new PromptService(() => settings);

        // Act
        var response = service.Prompt(Raw(tmp.Path));

        // Assert
        await Assert.That(await response.RawFollowUp!).IsNull();
    }

    // ---- The accepting thread's quick answer ----------------------------------------------------------------------------

    private static async Task<string> Exchange(string socket, string request, bool waitForEnd = true)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(new UnixDomainSocketEndPoint(socket));
        await client.SendAsync(Encoding.UTF8.GetBytes(request));
        var got = new MemoryStream();
        var buffer = new byte[4096];
        using var cts = new CancellationTokenSource(10_000);
        while (true)
        {
            int n = await client.ReceiveAsync(buffer, cts.Token);
            if (n == 0) break;
            got.Write(buffer, 0, n);
            if (!waitForEnd && got.ToArray().Contains((byte)'\n')) break;
        }
        return Encoding.UTF8.GetString(got.ToArray());
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)] // the test's client is a Unix socket client
    public async Task A_quick_request_is_answered_on_the_accepting_thread_and_the_rest_goes_on_as_usual()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "s", "q.sock");
        var later = new TaskCompletionSource<string?>();
        IpcResponse? Quick(IpcRequest r) => r.Command switch
        {
            "raw" => new IpcResponse { Ok = true, RawOutput = "first" + Rs, RawFollowUp = later.Task },
            "done" => new IpcResponse { Ok = true, RawOutput = "only" },
            "ready" => new IpcResponse { Ok = true, RawOutput = "now" + Rs, RawFollowUp = Task.FromResult<string?>("again" + Rs) },
            "json" => new IpcResponse { Ok = true, Output = "quick" },
            _ => null,
        };
        using var server = new IpcServer(socket, r => Task.FromResult(new IpcResponse { Ok = true, Output = "slow " + r.Command }), Quick, sameUserOnly: true);
        server.Start();

        // Act
        var raw = Exchange(socket, "{\"command\":\"raw\"}\n");
        later.SetResult("second" + Rs);
        string redrawn = await raw;
        string only = await Exchange(socket, "{\"command\":\"done\"}\n");
        string ready = await Exchange(socket, "{\"command\":\"ready\"}\n");
        string json = await Exchange(socket, "{\"command\":\"json\"}\n{\"command\":\"other\"}\n", waitForEnd: false);
        string slow = await Exchange(socket, "{\"command\":\"other\"}\n", waitForEnd: false);

        // Assert
        await Assert.That(redrawn).IsEqualTo("first" + Rs + "second" + Rs);
        await Assert.That(only).IsEqualTo("only");
        await Assert.That(ready).IsEqualTo("now" + Rs + "again" + Rs);
        await Assert.That(json).Contains("\"output\":\"quick\"");
        await Assert.That(slow).Contains("slow other");
    }

    [Test]
    public async Task A_prompt_on_screen_is_sent_again_when_its_repository_changes()
    {
        // Arrange: git's answer can change under the prompt
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        int untracked = 0;
        var git = new CachedGitSource(waitMs: 500, run: (h, _) => Changed(h, Volatile.Read(ref untracked)));
        var settings = Plain("git");
        var service = new PromptService(() => settings, git) { FollowTickMs = 20, FollowSlowestMs = 40 };
        using var stop = new CancellationTokenSource(10_000);

        // Act: the prompt as first shown, then a file appears while it is on screen
        var response = service.Prompt(Raw(repo));
        string? redrawn = await response.RawFollowUp!;
        await using var updates = response.RawUpdates!(redrawn, stop.Token).GetAsyncEnumerator();
        Volatile.Write(ref untracked, 5);
        bool came = await updates.MoveNextAsync();
        string update = updates.Current;
        await stop.CancelAsync(); // the shell moved on
        bool more = await updates.MoveNextAsync();

        // Assert
        await Assert.That(response.RawOutput).DoesNotContain("?5");
        await Assert.That(came).IsTrue();
        await Assert.That(update).EndsWith(Rs).And.Contains("?5");
        await Assert.That(more).IsFalse();
    }

    [Test]
    public async Task There_is_nothing_to_follow_outside_a_repository_or_with_live_off()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Repo(tmp);
        var git = new CachedGitSource(waitMs: 500, run: (h, _) => Changed(h, 0));
        var on = Plain("git");
        var off = new Settings { Prompt = on.Prompt with { Live = false } };

        // Act
        var outside = new PromptService(() => on, git).Prompt(Raw(tmp.Path));
        var turnedOff = new PromptService(() => off, git).Prompt(Raw(repo));
        var inside = new PromptService(() => on, git).Prompt(Raw(repo));

        // Assert
        await Assert.That(outside.RawUpdates is null).IsTrue();
        await Assert.That(turnedOff.RawUpdates is null).IsTrue();
        await Assert.That(inside.RawUpdates is null).IsFalse();
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task Updates_are_sent_as_they_come_until_the_shell_hangs_up()
    {
        // Arrange: a redraw, then two updates, then nothing more until the client leaves
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "s", "q.sock");
        var handedOver = new TaskCompletionSource<string?>();
        var stopped = new TaskCompletionSource();
        async IAsyncEnumerable<string> Updates(string? redrawn, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
        {
            handedOver.TrySetResult(redrawn);
            yield return "one" + Rs;
            yield return "two" + Rs;
            try { await Task.Delay(Timeout.Infinite, stop); }
            catch (OperationCanceledException) { stopped.TrySetResult(); }
        }
        using var server = new IpcServer(socket, _ => Task.FromResult(IpcResponse.Success()),
            _ => new IpcResponse { Ok = true, RawOutput = "first" + Rs, RawFollowUp = Task.FromResult<string?>("again" + Rs), RawUpdates = Updates });
        server.Start();
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(new UnixDomainSocketEndPoint(socket));
        await client.SendAsync(Encoding.UTF8.GetBytes("{\"command\":\"prompt\"}\n"));
        var buffer = new byte[64];
        var got = new StringBuilder();

        // Act: read the four texts, then move on
        using var timeout = new CancellationTokenSource(10_000);
        while (got.ToString().Split(Rs).Length < 5) got.Append(Encoding.UTF8.GetString(buffer, 0, await client.ReceiveAsync(buffer, timeout.Token)));
        client.Shutdown(SocketShutdown.Send);
        await stopped.Task.WaitAsync(timeout.Token);

        // Assert: in order, the updates were handed the redraw's text, and the stream was stopped when the client left
        await Assert.That(got.ToString()).IsEqualTo("first" + Rs + "again" + Rs + "one" + Rs + "two" + Rs);
        await Assert.That(await handedOver.Task).IsEqualTo("again" + Rs);
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task A_redraw_is_dropped_when_the_shell_hangs_up_first()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "s", "q.sock");
        var later = new TaskCompletionSource<string?>();
        using var server = new IpcServer(socket, _ => Task.FromResult(IpcResponse.Success()),
            _ => new IpcResponse { Ok = true, RawOutput = "first" + Rs, RawFollowUp = later.Task });
        server.Start();
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(new UnixDomainSocketEndPoint(socket));
        await client.SendAsync(Encoding.UTF8.GetBytes("{\"command\":\"prompt\"}\n"));
        var buffer = new byte[64];
        int n = await client.ReceiveAsync(buffer);

        // Act
        client.Shutdown(SocketShutdown.Send); // the next prompt
        await Task.Delay(100);
        later.SetResult("second" + Rs);
        int rest = await client.ReceiveAsync(buffer);

        // Assert
        await Assert.That(Encoding.UTF8.GetString(buffer, 0, n)).IsEqualTo("first" + Rs);
        await Assert.That(rest).IsEqualTo(0);
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task Without_a_quick_answer_the_server_sends_the_raw_answer_and_its_redraw_itself()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "s", "q.sock");
        var later = new TaskCompletionSource<string?>();
        using var server = new IpcServer(socket, _ => Task.FromResult(new IpcResponse { Ok = true, RawOutput = "first" + Rs, RawFollowUp = later.Task }));
        server.Start();

        // Act
        var raw = Exchange(socket, "{\"command\":\"prompt\"}\n");
        await Task.Delay(50);
        later.SetResult("second" + Rs);

        // Assert
        await Assert.That(await raw).IsEqualTo("first" + Rs + "second" + Rs);
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task A_slow_client_and_a_failing_quick_handler_still_get_their_answers()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "s", "q.sock");
        using var server = new IpcServer(socket, r => Task.FromResult(new IpcResponse { Ok = true, Output = "slow " + r.Command }),
            r => r.Command == "boom" ? throw new InvalidOperationException("broken") : null);
        server.Start();

        // Act: one client says nothing for longer than the accepting thread waits, one makes the quick handler throw
        using var quiet = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await quiet.ConnectAsync(new UnixDomainSocketEndPoint(socket));
        await Task.Delay(700);
        await quiet.SendAsync(Encoding.UTF8.GetBytes("{\"command\":\"late\"}\n"));
        var buffer = new byte[256];
        int n = await quiet.ReceiveAsync(buffer);
        string boom = await Exchange(socket, "{\"command\":\"boom\"}\n", waitForEnd: false);
        string garbled = await Exchange(socket, "not json\n\n{\"command\":\"next\"}\n", waitForEnd: false);

        // Assert
        await Assert.That(Encoding.UTF8.GetString(buffer, 0, n)).Contains("slow late");
        await Assert.That(boom).Contains("broken").And.Contains("\"ok\":false");
        await Assert.That(garbled).Contains("\"ok\":false");
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task The_instance_answers_prompts_at_once_and_says_so_when_it_has_none()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string dir = Path.Combine(tmp.Path, "run");
        IpcPaths.EnsureDirectory(dir);
        var with = new ControlSocket(() => { }, () => Plain("exit"));
        var without = new ControlSocket(() => { });
        string first = Path.Combine(dir, "a"), second = Path.Combine(dir, "b");
        IpcPaths.EnsureDirectory(first);
        IpcPaths.EnsureDirectory(second);
        with.Start(() => first);
        without.Start(() => second);
        var request = new IpcRequest { Command = "prompt", ShellPrompt = new PromptQuery { Shell = "bash", Cwd = tmp.Path, Exit = 2, Width = 80 } };

        // Act
        var answered = IpcClient.Send(with.SocketPath!, request);
        var refused = IpcClient.Send(without.SocketPath!, request);
        with.Stop();
        without.Stop();

        // Assert
        await Assert.That(answered.Output).Contains("exit 2");
        await Assert.That(refused.Ok).IsFalse();
    }

    // ---- The prompt service ---------------------------------------------------------------------------------------------

    [Test]
    public async Task The_service_has_one_socket_per_binary_in_the_runtime_folder()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        Func<string, string?> env = n => n == "XDG_RUNTIME_DIR" ? tmp.Path : null;

        // Act
        string? a = PromptServer.DefaultSocket(env, "/usr/bin/erikterm");
        string? b = PromptServer.DefaultSocket(env, "/opt/erikterm/erikterm");
        string? again = PromptServer.DefaultSocket(env, "/usr/bin/erikterm");
        // Linux only: macOS uses its per-user temp folder (or /tmp) whatever XDG_RUNTIME_DIR says, so it always has a place.
        string? tooLong = OperatingSystem.IsLinux() ? PromptServer.DefaultSocket(n => n == "XDG_RUNTIME_DIR" ? "/" + new string('x', 120) : null, "/e") : null;

        // Assert
        await Assert.That(a).IsNotEqualTo(b).And.IsEqualTo(again);
        await Assert.That(Path.GetFileName(a!)).StartsWith("prompt-").And.EndsWith(".sock");
        await Assert.That(tooLong).IsNull();
        await Assert.That(PromptServer.Fnv("a")).IsEqualTo(0xE40C292Cu);
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task The_service_answers_prompts_only_and_follows_the_config_file()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string config = tmp.File("erikterm.toml", "[prompt]\npreset = \"plain\"\nsegments = [\"exit\"]\nglyphs = \"plain\"\n");
        string socket = Path.Combine(tmp.Path, "run", "prompt.sock");
        using var server = new PromptServer(socket, config, _ => null, () => (1, 1));
        server.Start();
        var query = new PromptQuery { Shell = "bash", Cwd = tmp.Path, Exit = 3, Width = 80 };

        // Act
        var other = IpcClient.Send(socket, new IpcRequest { Command = "list-panes" });
        var first = IpcClient.Send(socket, new IpcRequest { Command = "prompt", ShellPrompt = query });
        File.WriteAllText(config, "[prompt]\npreset = \"plain\"\nsegments = [\"exit\"]\nglyphs = \"plain\"\nmarker = \"»\"\n");
        File.SetLastWriteTimeUtc(config, DateTime.UtcNow.AddMinutes(1));
        var second = IpcClient.Send(socket, new IpcRequest { Command = "prompt", ShellPrompt = query });

        // Assert
        await Assert.That(other.Ok).IsFalse();
        await Assert.That(first.Output).Contains("exit 3").And.DoesNotContain("»");
        await Assert.That(second.Output).Contains("»");
        await Assert.That(server.Stopping).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task The_service_leaves_after_answering_when_its_binary_was_replaced_or_removed(bool removed)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "run", "prompt.sock");
        (long, long)? stamp = (1, 1);
        using var server = new PromptServer(socket, null, _ => null, () => stamp);
        server.Start();
        var request = new IpcRequest { Command = "prompt", ShellPrompt = new PromptQuery { Shell = "zsh", Cwd = tmp.Path } };

        // Act: an update replaced the binary, or it was uninstalled: the next prompt starts whatever is there then
        stamp = removed ? null : (1, 2);
        var answer = IpcClient.Send(socket, request);
        server.Wait(TimeSpan.FromSeconds(5));

        // Assert
        await Assert.That(answer.Ok).IsTrue();
        await Assert.That(server.Stopping).IsTrue();
        await Assert.That(File.Exists(socket)).IsFalse();
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task The_service_leaves_when_idle_and_a_second_one_on_the_same_socket_fails()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "run", "prompt.sock");
        using var server = new PromptServer(socket, null, _ => null, () => (1, 1));
        server.Start();
        using var second = new PromptServer(socket, null, _ => null, () => (1, 1));

        // Act
        var taken = Assert.Throws<SocketException>(second.Start);
        bool started = PromptServer.StartInBackground(socket, null, "/nonexistent/erikterm"); // alive: nothing started
        bool missing = PromptServer.StartInBackground(Path.Combine(tmp.Path, "run", "none.sock"), "c.toml", "/nonexistent/erikterm");
        server.Wait(TimeSpan.FromMilliseconds(50));

        // Assert
        await Assert.That(taken).IsNotNull();
        await Assert.That((started, missing)).IsEqualTo((true, false));
        await Assert.That(server.Stopping).IsTrue();
    }

    [Test]
    [NotInParallel(nameof(PromptServiceTests))]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task Print_asks_the_service_and_draws_the_prompt_itself_when_told_not_to()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string config = tmp.File("erikterm.toml", "[prompt]\npreset = \"plain\"\nsegments = [\"exit\"]\nglyphs = \"plain\"\nmarker = \"»\"\n");
        string socket = Path.Combine(tmp.Path, "run", "prompt.sock");
        using var server = new PromptServer(socket, config, _ => null, () => (1, 1));
        server.Start();
        Func<string, string?> env = _ => null;
        var query = new PromptQuery { Shell = "bash", Cwd = tmp.Path, Exit = 5, Width = 80 };
        IpcClient.Send(socket, new IpcRequest { Command = "prompt", ShellPrompt = query }); // warm: print waits 100 ms at most

        // Act
        // print waits PromptCli.SocketTimeout (100 ms) and then draws the prompt itself: a busy CI machine can miss that
        // once, so ask until the service's answer is the one printed.
        string asked = "";
        for (int i = 0; i < 20 && !asked.Contains('»'); i++) asked = PromptCli.Print(query, local: false, null, env, socket);
        string here = PromptCli.Print(query, local: true, tmp.File("other.toml", "[prompt]\npreset = \"plain\"\n"), env, socket);

        // Assert: the service's config has the marker; drawn here, the other config
        await Assert.That(asked).Contains("»").And.Contains("exit 5");
        await Assert.That(here).DoesNotContain("»");
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task Run_serves_until_idle_takes_the_signals_and_reports_a_socket_it_cannot_have()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var stderr = new StringWriter();
        IDisposable[] signals = [];
        using var other = new PromptServer(Path.Combine(tmp.Path, "run", "taken.sock"), null, _ => null, () => (1, 1));
        other.Start();
        Func<string, string?> here = n => n == "XDG_RUNTIME_DIR" ? tmp.Path : null;
        Func<string, string?> nowhere = n => n == "XDG_RUNTIME_DIR" ? "/" + new string('x', 120) : null;

        // Act
        int served = PromptServer.Run(null, "", here, stderr, TimeSpan.FromMilliseconds(30));
        int signalled = PromptServer.Run(Path.Combine(tmp.Path, "s.sock"), null, here, stderr, TimeSpan.FromMilliseconds(30), s => signals = PromptServer.Signals(s));
        int taken = PromptServer.Run(Path.Combine(tmp.Path, "run", "taken.sock"), null, _ => null, stderr, TimeSpan.FromMilliseconds(30));
        int noPlace = OperatingSystem.IsLinux() ? PromptServer.Run(null, null, nowhere, stderr, TimeSpan.FromMilliseconds(30)) : 1; // see DefaultSocket's test
        string trueExe = File.Exists("/bin/true") ? "/bin/true" : "/usr/bin/true"; // macOS has only the latter
        bool started = PromptServer.StartInBackground(Path.Combine(tmp.Path, "run", "new.sock"), null, trueExe);

        // Assert
        await Assert.That((served, signalled, taken, noPlace)).IsEqualTo((0, 0, 1, 1));
        await Assert.That(signals.Length).IsEqualTo(2);
        await Assert.That(stderr.ToString()).Contains("no prompt service on");
        if (OperatingSystem.IsLinux()) await Assert.That(stderr.ToString()).Contains("no place for the prompt service's socket");
        await Assert.That(started).IsTrue();
        await Assert.That(PromptServer.IdleTimeout).IsEqualTo(TimeSpan.FromMinutes(30));
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task A_service_whose_socket_was_deleted_leaves()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string socket = Path.Combine(tmp.Path, "s.sock");
        using var server = new PromptServer(socket, null, _ => null, () => (1, 1));
        server.Start();

        // Act
        File.Delete(socket);
        server.Wait(TimeSpan.FromMinutes(5));

        // Assert
        await Assert.That(server.Stopping).IsTrue();
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task Print_draws_the_prompt_itself_when_the_socket_is_not_one_or_says_no_and_takes_the_service_option()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string notASocket = tmp.File("plain-file", "");
        string socket = Path.Combine(tmp.Path, "run", "no.sock");
        using var server = new IpcServer(socket, _ => Task.FromResult(IpcResponse.Failure("no prompt here")));
        server.Start();
        string config = tmp.File("erikterm.toml", "[prompt]\npreset = \"plain\"\nsegments = [\"exit\"]\nglyphs = \"plain\"\n");
        var query = new PromptQuery { Shell = "zsh", Cwd = tmp.Path, Exit = 7, Width = 80 };

        // Act
        string notOne = PromptCli.Print(query, local: false, config, n => n == IpcPaths.SocketVariable ? notASocket : null);
        string saysNo = PromptCli.Print(query, local: false, config, n => n == IpcPaths.SocketVariable ? socket : null);
        bool parsed = PromptCli.ParsePrint(["print", "--shell", "zsh", "--serve", socket], _ => null, out var print, out _);

        // Assert
        await Assert.That(notOne).Contains("exit 7");
        await Assert.That(saysNo).Contains("exit 7");
        await Assert.That(parsed).IsTrue();
        await Assert.That(print.Service).IsEqualTo(socket);
    }

    [Test]
    public async Task Serve_reports_bad_options()
    {
        // Arrange
        using var stdout = new MemoryStream();
        using var stderr = new StringWriter();

        // Act
        int missing = PromptCli.Run(["serve", "--socket"], stdout, stderr, _ => null);
        int unknown = PromptCli.Run(["serve", "--socket", "s", "--config-file", "c", "--port", "1"], stdout, stderr, _ => null);

        // Assert
        await Assert.That((missing, unknown)).IsEqualTo((2, 2));
        await Assert.That(stderr.ToString()).Contains("--socket needs a value").And.Contains("unknown option --port");
    }

    // ---- The cached init script -----------------------------------------------------------------------------------------

    [Test]
    [Arguments("Zsh", "prompt-init.zsh")]
    [Arguments("Bash", "prompt-init.bash")]
    [Arguments("Pwsh", "prompt-init.ps1")]
    public async Task The_init_writes_its_script_where_the_setup_line_looks(string shellName, string file)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var shell = Enum.Parse<PromptShell>(shellName);
        Func<string, string?> env = n => n switch { "HOME" => tmp.Path, "LOCALAPPDATA" => Path.Combine(tmp.Path, "local"), _ => null };
        string exe = tmp.File("erikterm", "binary");

        // Act
        string script = PromptCli.Init(shell, exe, env);
        string? path = PromptInitCache.PathFor(shell, env);
        DateTime written = File.GetLastWriteTimeUtc(path!);
        File.SetLastWriteTimeUtc(path!, written.AddDays(-1));
        PromptCli.Init(shell, exe, env); // the same script: left alone

        // Assert
        await Assert.That(Path.GetFileName(path!)).IsEqualTo(file);
        string cached = File.ReadAllText(path!);
        await Assert.That(cached).EndsWith(shell == PromptShell.Pwsh ? script : script + "true\n");
        await Assert.That(cached).Contains("prompt init " + (shell == PromptShell.Pwsh ? "pwsh" : shellName.ToLowerInvariant()));
        await Assert.That(File.GetLastWriteTimeUtc(path!)).IsEqualTo(written.AddDays(-1));
    }

    [Test]
    public async Task The_cached_script_checks_the_binary_it_was_written_for()
    {
        // Arrange
        var stamp = (new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc).Ticks + 1234, 16_000_000L);

        // Act
        string zsh = PromptInitCache.Contents(PromptShell.Zsh, "/usr/bin/erikterm", stamp, "S\n");
        string bash = PromptInitCache.Contents(PromptShell.Bash, "/usr/bin/erikterm", stamp, "S\n");
        string pwsh = PromptInitCache.Contents(PromptShell.Pwsh, "/usr/bin/erikterm", stamp, "S\n");

        // Assert: zsh compares whole seconds and the size (zstat), PowerShell the ticks
        await Assert.That(zsh).Contains("'1796724000 16000000'").And.Contains("zstat -H");
        await Assert.That(bash).Contains("'/usr/bin/erikterm' -nt ${BASH_SOURCE[0]}");
        await Assert.That(pwsh).Contains($"-ne {stamp.Item1}").And.Contains("-ne 16000000");
        await Assert.That(PromptInitCache.ExeStamp("/nonexistent/erikterm")).IsNull();
        await Assert.That(PromptInitCache.ExeStamp(null)).IsNull();
        await Assert.That(PromptInitCache.PathFor(PromptShell.Fish, _ => "/home/x")).IsNull();
        await Assert.That(PromptInitCache.PathFor(PromptShell.Zsh, _ => null)).IsNull();
    }

    [Test]
    public async Task A_cache_that_cannot_be_written_or_a_binary_that_cannot_be_read_is_left_alone()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        Func<string, string?> env = n => n == "HOME" ? tmp.Path : null;
        string path = PromptInitCache.PathFor(PromptShell.Zsh, env)!;
        Directory.CreateDirectory(path); // a folder where the file goes

        // Act
        PromptInitCache.Write(PromptShell.Zsh, tmp.File("erikterm", "b"), "S\n", env);
        var bad = PromptInitCache.ExeStamp("bad\0name");

        // Assert
        await Assert.That(Directory.Exists(path)).IsTrue();
        await Assert.That(bad).IsNull();
    }

    [Test]
    public async Task The_cache_folders_follow_the_environment()
    {
        // Arrange
        Func<string, string?> cache = n => n switch { "HOME" => "/home/u", "XDG_CACHE_HOME" => "/c", _ => null };
        Func<string, string?> data = n => n switch { "HOME" => "/home/u", "XDG_DATA_HOME" => "/d", _ => null };
        Func<string, string?> relative = n => n switch { "HOME" => "/home/u", "XDG_DATA_HOME" => "d", _ => null };

        // Act
        string? zsh = PromptInitCache.PathFor(PromptShell.Zsh, cache);
        string? pwsh = PromptInitCache.PathFor(PromptShell.Pwsh, data);
        string? fallback = PromptInitCache.LocalApplicationData(relative);
        string? none = PromptInitCache.LocalApplicationData(_ => null);
        PromptInitCache.Write(PromptShell.Zsh, "/nonexistent/erikterm", "S", cache); // no binary: nothing written

        // Assert
        await Assert.That(zsh).IsEqualTo(Path.Combine("/c", "erikterm", "prompt-init.zsh"));
        if (OperatingSystem.IsLinux())
        {
            await Assert.That(pwsh).IsEqualTo(Path.Combine("/d", "erikterm", "prompt-init.ps1"));
            await Assert.That(fallback).IsEqualTo(Path.Combine("/home/u", ".local", "share"));
        }
        await Assert.That(none).IsNull();
        await Assert.That(File.Exists(zsh!)).IsFalse();
    }

    [Test]
    public async Task The_setup_lines_load_the_cached_script_and_run_the_init_without_it()
    {
        // Arrange
        string usage = PromptCli.Usage;

        // Act
        string zsh = PromptCli.ZshSetup;
        string pwsh = PromptCli.PwshSetup;

        // Assert
        await Assert.That(zsh).Contains("prompt-init.zsh").And.Contains("eval \"$(erikterm prompt init zsh)\"");
        await Assert.That(pwsh).Contains("GetFolderPath('LocalApplicationData')").And.Contains(". $__ErikTermInit");
        await Assert.That(usage).Contains(zsh).And.Contains(PromptCli.BashSetup).And.Contains(PromptCli.FishSetup).And.Contains(pwsh);
    }
}
