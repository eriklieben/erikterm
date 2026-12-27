using System.Diagnostics;
using ErikTerm.App.Cli;
using ErikTerm.App.Ipc;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Bench;

/// <summary>
/// The shell prompt and the agent status line: drawing a fixed set of segments in each preset (no file or git access),
/// reading the git facts and the .NET and Node.js state of a folder (warm caches), a prompt request answered by the
/// running instance (git from its cache), the same prompt again (the answer reused), a round trip to the prompt service over
/// its socket the way zsh asks, the status line from an agent's JSON, and a whole prompt drawn outside erikterm (git run each
/// time). Figures are per call: the median time of several rounds and the bytes allocated.
/// </summary>
internal static class PromptWorkloads
{
    public sealed record Workload(string Name, string Description, Func<Action> Setup);

    public sealed record Result(string Name, double MedianUs, double BestUs, double AllocBytes);

    /// <summary>The fixture: a repository with a .NET project and a Node.js one, made once in a temp folder.</summary>
    private sealed class Fixture
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "erikterm-bench-prompt-" + Environment.ProcessId);
        public string Project => Path.Combine(Root, "src", "App");
        public string Web => Path.Combine(Root, "web");

        public Fixture()
        {
            Write(".git/HEAD", "ref: refs/heads/feat/prompt\n");
            Directory.CreateDirectory(Path.Combine(Root, ".git", "objects")); // without it GitHead takes the folder for no repository
            Write(".git/refs/remotes/origin/HEAD", "ref: refs/remotes/origin/main\n");
            Write(".git/packed-refs", "# pack-refs with: peeled fully-peeled sorted\n" + new string('1', 40) + " refs/tags/v1.0.0\n");
            Write(".git/config", "[remote \"origin\"]\n\turl = git@github.com:o/r.git\n[branch \"feat/prompt\"]\n\tremote = origin\n");
            Write("global.json", """{ "sdk": { "version": "10.0.100", "rollForward": "latestMajor" } }""");
            Write("src/App/App.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            Write("src/App/obj/project.assets.json", "{}");
            Write("web/package.json", """{ "dependencies": { "a": "1" }, "engines": { "node": ">=22" } }""");
            Write("web/node_modules/.package-lock.json", "{}");
            Write("src/Shop.AppHost/Shop.AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.5.0\" />");
        }

        private void Write(string relative, string text)
        {
            string path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        public void Delete()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* left for the temp cleaner */ }
        }
    }

    private static readonly Lazy<Fixture> s_fixture = new(() => new Fixture());

    public static readonly Workload[] All =
    [
        .. new[] { PromptPreset.Powerline, PromptPreset.Chevrons, PromptPreset.Pills, PromptPreset.Plain, PromptPreset.Compact }
            .Select(p => new Workload("render-" + p.ToString().ToLowerInvariant(), $"draw path, git, diff, duration, .NET, node in {p.ToString().ToLowerInvariant()}", () => Render(p))),
        new("git-facts", "rebase/merge state, worktrees, tag, upstream host from the git directory", GitFactsRead),
        new("git-status", "parse git status --porcelain=v2 output", GitStatusParse),
        new("detect", ".NET SDK, target, restore; node version, install (warm caches)", Detect),
        new("where", "where the shell runs (facts from env and files), then the context path, aspire, elevated, session, shell", Where),
        new("prompt-warm", "a prompt request answered by the instance, git from its cache", PromptWarm),
        new("prompt-again", "the same prompt again with redraw: the answer sent before, checked after", PromptAgain),
        new("service-trip", "the prompt service over its socket as zsh asks: connect, request, answer, hang up", ServiceTrip),
        new("statusline", "the status line's JSON parsed and drawn in the full preset", Statusline),
        new("print-local", "a whole prompt drawn outside erikterm (git status run each time)", PrintLocal),
    ];

    private static List<Segment> SampleSegments()
    {
        string bar = " ";
        return
        [
            new Segment("path", PromptRender.BrightWhite, true, [new SegmentRun("~/Repository/erikterm/src/ErikTerm.App")]),
            new Segment("git", PromptRender.Yellow, false, [new SegmentRun(bar + "feat/prompt ↑2 ✓ · main −12  ~3 |  +1")]),
            new Segment("diff", PromptRender.BrightWhite, true, [new SegmentRun("+12", PromptRender.Green), new SegmentRun(" "), new SegmentRun("-3", PromptRender.Red)]),
            new Segment("duration", PromptRender.White, true, [new SegmentRun(" 2m 3s")]),
            new Segment("dotnet", PromptRender.Magenta, false, [new SegmentRun("\U000F0AAE 11.0.100 → net10 ")]),
            new Segment("node", PromptRender.Green, false, [new SegmentRun("\U000F0399 24.11.0")]),
        ];
    }

    private static Action Render(PromptPreset preset)
    {
        var segments = SampleSegments();
        return () =>
        {
            var line = new AnsiLine(PromptShell.Zsh);
            PromptRender.Segments(line, segments, preset, PromptCaps.Round, nerd: true);
            _ = line.ToString();
        };
    }

    private static Action GitFactsRead()
    {
        var head = GitHead.Find(s_fixture.Value.Root)!;
        return () => GitFacts.Read(head, wantHost: true);
    }

    private static Action GitStatusParse()
    {
        const string Status = "# branch.oid 9a3f2c1d4e5f60718293a4b5c6d7e8f901234567\n# branch.head feat/prompt\n# branch.upstream origin/feat/prompt\n"
            + "# branch.ab +2 -0\n# stash 1\n1 .M N... 100644 100644 100644 a b src/a.cs\n1 M. N... 100644 100644 100644 a b src/b.cs\n"
            + "1 .M N... 100644 100644 100644 a b src/c.cs\n? notes.txt\n";
        return () => GitStatusInfo.Parse(Status);
    }

    private static Action Detect()
    {
        var f = s_fixture.Value;
        string? path = Environment.GetEnvironmentVariable("PATH");
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        return () =>
        {
            ProjectMarkers.Find(f.Project, f.Root);
            DotnetSdk.Resolve(f.Project, path, env);
            if (DotnetProject.Folder(f.Project, f.Root) is { } project)
            {
                DotnetProject.Target(project, f.Root, 11);
                DotnetProject.NeedsRestore(project, f.Root);
            }
            NodeVersion.Resolve(f.Web, path, env);
            NodeInstall.Needed(f.Web, f.Root);
        };
    }

    /// <summary>The facts the shell's side reads each prompt, then a prompt with the four segments and the path's context.</summary>
    private static Action Where()
    {
        var f = s_fixture.Value;
        Func<string, string?> env = Environment.GetEnvironmentVariable;
        var builder = new PromptBuilder(new NoGit(), env);
        var settings = new PromptSettings { Names = ["path", "aspire", "elevated", "session", "shell"] };
        var facts = new PromptFacts { Ssh = true, User = "erik", Host = "build-01", Os = "arch" };
        var input = new PromptInput(PromptShell.Zsh, f.Root, 0, null, 120, null, DateTime.Now) { Facts = facts };
        builder.Prompt(input, settings);
        return () =>
        {
            PromptFacts.Here(env);
            builder.Prompt(input, settings);
        };
    }

    /// <summary>The instance's answer for this checkout, once its background git run has filled the cache.</summary>
    private static Action PromptWarm()
    {
        var settings = new Settings();
        var service = new PromptService(() => settings);
        var request = new IpcRequest { Command = "prompt", ShellPrompt = new PromptQuery { Shell = "zsh", Cwd = Environment.CurrentDirectory, Width = 120 } };
        var until = Stopwatch.StartNew();
        while (until.ElapsedMilliseconds < 3000 && !(service.Prompt(request).Output ?? "").Contains('')) Thread.Sleep(20);
        Thread.Sleep(300); // the status run after the branch
        return () => service.Prompt(request);
    }

    /// <summary>A shell's raw request with redraw, as the zsh and PowerShell hooks send it, for this checkout.</summary>
    private static IpcRequest RawRequest() => new()
    {
        Command = "prompt",
        ShellPrompt = new PromptQuery { Shell = "zsh", Cwd = Environment.CurrentDirectory, Width = 120, Raw = true, Redraw = true, Path = Environment.GetEnvironmentVariable("PATH") },
    };

    /// <summary>The same request again and again: the answer from before, the check after it left to the thread pool.</summary>
    private static Action PromptAgain()
    {
        var settings = new Settings();
        var service = new PromptService(() => settings);
        var request = RawRequest();
        service.Prompt(request).RawFollowUp?.Wait(3000);
        return () => service.Prompt(request);
    }

    /// <summary>
    /// The prompt service on a socket of its own in a private folder, asked the way zsh asks (one connection a prompt, the
    /// answer read up to its end marker, then closed: the redraw is not waited for).
    /// </summary>
    private static Action ServiceTrip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "erikterm-bench-service-" + Environment.ProcessId);
        string socket = Path.Combine(dir, "prompt.sock");
        var server = new PromptServer(socket, null, Environment.GetEnvironmentVariable);
        server.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { server.Dispose(); try { Directory.Delete(dir, true); } catch (IOException) { /* left */ } };
        byte[] request = System.Text.Encoding.UTF8.GetBytes(IpcJson.Encode(RawRequest()) + "\n");
        var endpoint = new System.Net.Sockets.UnixDomainSocketEndPoint(socket);
        var buffer = new byte[8192];
        void Trip()
        {
            using var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            client.Connect(endpoint);
            client.Send(request);
            int n;
            while ((n = client.Receive(buffer)) > 0 && buffer[n - 1] != 0x1e) { /* the answer ends with U+001E */ }
        }
        var until = Stopwatch.StartNew();
        while (until.ElapsedMilliseconds < 1000) Trip(); // git's background run fills the cache
        return Trip;
    }

    private static Action Statusline()
    {
        string json = """
            {"session_id":"s1","cwd":"CWD","model":{"id":"claude-opus","display_name":"Opus 5.5"},"effort":"medium",
             "cost":{"total_cost_usd":0.42,"total_duration_ms":120000},
             "context_window":{"context_window_size":1000000,"current_usage":{"input_tokens":380000}},
             "rate_limits":{"seven_day":{"used_percentage":55,"resets_at":1765000000}}}
            """.Replace("CWD", s_fixture.Value.Project.Replace("\\", "\\\\"), StringComparison.Ordinal);
        var settings = new StatuslineSettings { Configured = true, Preset = PromptPreset.Full, Names = StatuslineSettings.FullSegments };
        var builder = new PromptBuilder(new NoGit(), Environment.GetEnvironmentVariable);
        string? path = Environment.GetEnvironmentVariable("PATH");
        return () =>
        {
            if (AgentCli.ParseStatusline(json) is { } usage) builder.Statusline(usage, settings, path);
        };
    }

    private static Action PrintLocal()
    {
        var builder = new PromptBuilder(new LocalGitSource(2000), Environment.GetEnvironmentVariable);
        var settings = new PromptSettings();
        var input = new PromptInput(PromptShell.Zsh, Environment.CurrentDirectory, 0, 1200, 120, Environment.GetEnvironmentVariable("PATH"), DateTime.Now);
        return () => builder.Prompt(input, settings);
    }

    private sealed class NoGit : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => null;
    }

    /// <summary>Runs a workload: calls for about 100 ms per round, <paramref name="rounds"/> rounds after a warm-up.</summary>
    public static Result Run(Workload w, int rounds)
    {
        var op = w.Setup();
        for (int i = 0; i < 20; i++) op();
        int calls = Calibrate(op);
        var perCall = new double[rounds];
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        for (int r = 0; r < rounds; r++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < calls; i++) op();
            perCall[r] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / calls;
        }
        alloc = GC.GetAllocatedBytesForCurrentThread() - alloc;
        Array.Sort(perCall);
        return new Result(w.Name, perCall[rounds / 2], perCall[0], (double)alloc / ((long)calls * rounds));
    }

    private static int Calibrate(Action op)
    {
        long start = Stopwatch.GetTimestamp();
        int n = 0;
        while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 100) { op(); n++; }
        return Math.Max(1, n);
    }

    public static void Cleanup()
    {
        if (s_fixture.IsValueCreated) s_fixture.Value.Delete();
    }
}
