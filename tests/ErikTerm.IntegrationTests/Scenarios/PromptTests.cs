using TUnit.Core.Enums;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>erikterm prompt: drawn by the running instance over its socket, and a zsh pane with the prompt in each preset.</summary>
public class PromptTests
{
    /// <summary>
    /// The text as shown: without colour codes, bash's \001 \002 markers, and what erikterm's prompt adds for a shell
    /// inside erikterm (links on its parts, the empty-line mark), which the tests' own terminal may be.
    /// </summary>
    private static string Visible(string text) => System.Text.RegularExpressions.Regex.Replace(text, "\u0001|\u0002|\e\\[[0-9;:]*m|\e\\][^\e]*\e\\\\", "");

    /// <summary>Runs erikterm (the prompt command) with the run's private environment and ERIKTERM_SOCKET pointing at it.</summary>
    private static async Task<string> PromptAsync(AppRun run, params string[] args)
    {
        await run.WaitForSocketAsync();
        var start = new ProcessStartInfo(AppRun.Executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var (k, v) in AppRun.PrivateEnvironment(run.Directory)) start.Environment[k] = v;
        start.Environment["ERIKTERM_SOCKET"] = run.Socket;
        foreach (string a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string stdout = await p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(30_000);
        await p.WaitForExitAsync(cts.Token);
        return stdout;
    }

    /// <summary>What zsh's hook does: one JSON line on the socket, then the raw prompt back until the instance hangs up.</summary>
    private static async Task<string> RawPromptAsync(AppRun run, string cwd)
    {
        await run.WaitForSocketAsync();
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(run.Socket));
        string json = "{\"command\":\"prompt\",\"shell_prompt\":{\"shell\":\"zsh\",\"raw\":true,\"exit\":2,\"duration_ms\":-1,\"width\":80,\"cwd\":\""
            + cwd.Replace("\\", "\\\\") + "\",\"path\":\"/usr/bin\"}}\n";
        await socket.SendAsync(Encoding.UTF8.GetBytes(json));
        var received = new MemoryStream();
        var buffer = new byte[4096];
        using var cts = new CancellationTokenSource(10_000);
        int n;
        while ((n = await socket.ReceiveAsync(buffer, cts.Token)) > 0) received.Write(buffer, 0, n);
        return Encoding.UTF8.GetString(received.ToArray());
    }

    [Test]
    [ExcludeOn(OS.Windows)] // the raw request is a Unix socket client of its own
    public async Task The_running_instance_draws_the_prompt_with_its_own_settings()
    {
        // Arrange
        string dir = AppRun.NewDirectory();
        string project = Path.Combine(dir, "home", "project");
        GitRepo.Init(project).Write("README.md", "hello\n").Commit("first").Write("README.md", "hello\nworld\n");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = """
                [prompt]
                preset = "plain"
                segments = ["path", "git", "diff", "exit"]
                glyphs = "plain"
                """,
            Script = """
                wait-file:go
                close-window
                """,
        });

        // Act
        string cli = "";
        var sw = Stopwatch.StartNew();
        // The first answer may miss the 100 ms the CLI waits (a debug build compiling as it goes: then it is drawn by the
        // CLI itself, in the default preset) or come before git (60 ms); the run it started fills the cache for the next.
        do
        {
            cli = await PromptAsync(run, "prompt", "print", "--shell", "bash", "--cwd", project, "--exit", "0", "--width", "80");
        }
        while (!(Visible(cli).Contains("+1 -0") && !cli.Contains("\uE0B0")) && sw.ElapsedMilliseconds < 10_000);
        string raw = await RawPromptAsync(run, project);
        string local = await PromptAsync(run, "prompt", "print", "--shell", "bash", "--cwd", project, "--width", "80", "--local");
        run.Release("go");

        // Assert: the instance's preset (plain, no powerline glyphs), and its git cache filled in the branch and changes
        await Assert.That(Visible(cli)).Contains("~/project · main ●1 · +1 -0").And.DoesNotContain("\uE0B0");
        await Assert.That(cli).Contains("\u0001\e["); // bash's escape markers
        await Assert.That(raw).Contains("%{\e[").And.Contains("exit 2").And.Contains("\u001f");
        // Drawn here instead (--local), the prompt reads the default settings of the run's own config folder: powerline.
        await Assert.That(local).Contains("\uE0B0").And.Contains("main");
        await Checks.CleanExitAsync(run);
    }

    /// <summary>The text as shown in zsh: <see cref="Visible"/> without zsh's %{ %} markers.</summary>
    private static string ZshVisible(string text) => Visible(text).Replace("%{", "", StringComparison.Ordinal).Replace("%}", "", StringComparison.Ordinal);

    /// <summary>Runs erikterm with <paramref name="env"/> only (no instance), returning its output.</summary>
    private static async Task<string> RunAsync(Dictionary<string, string> env, params string[] args)
    {
        var start = new ProcessStartInfo(AppRun.Executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.Environment.Clear();
        foreach (var (k, v) in env) start.Environment[k] = v;
        foreach (string a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string stdout = await p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(30_000);
        await p.WaitForExitAsync(cts.Token);
        return stdout;
    }

    /// <summary>A raw request with redraw, as zsh sends it: the answer up to its end marker, then what follows until the end.</summary>
    private static async Task<(string Answer, string Then, int Pid)> AskServiceAsync(string socketPath, string cwd)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath));
        Span<byte> cred = stackalloc byte[12];
        int pid = socket.GetRawSocketOption(1 /* SOL_SOCKET */, 17 /* SO_PEERCRED */, cred) >= 4 ? BitConverter.ToInt32(cred) : 0;
        string json = "{\"command\":\"prompt\",\"shell_prompt\":{\"shell\":\"zsh\",\"raw\":true,\"redraw\":true,\"exit\":0,\"duration_ms\":-1,\"width\":80,\"cwd\":\""
            + cwd + "\",\"path\":\"/usr/bin\"}}\n";
        await socket.SendAsync(Encoding.UTF8.GetBytes(json));
        var received = new MemoryStream();
        var buffer = new byte[4096];
        using var cts = new CancellationTokenSource(15_000);
        int n;
        while ((n = await socket.ReceiveAsync(buffer, cts.Token)) > 0) received.Write(buffer, 0, n);
        string all = Encoding.UTF8.GetString(received.ToArray());
        int end = all.IndexOf('\u001e');
        return end < 0 ? (all, "", pid) : (all[..end], all[(end + 1)..], pid);
    }

    [Test]
    [RunOn(OS.Linux)] // the service's socket in the private runtime folder; SIGTERM to stop it
    public async Task Outside_erikterm_the_prompt_service_starts_once_answers_again_and_sends_the_redraw()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Arrange: no instance; a private home, cache and runtime folder
        string dir = AppRun.NewDirectory();
        string project = Path.Combine(dir, "home", "project");
        GitRepo.Init(project).Write("README.md", "hello\n").Commit("first").Write("new.txt", "x\n");
        await Task.Delay(1500); // past git's racy window: its status runs leave .git/index alone from then on
        var env = AppRun.PrivateEnvironment(dir);
        string runtime = Path.Combine(dir, "run");
        Directory.CreateDirectory(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        env["HOME"] = Path.Combine(dir, "home");
        env["XDG_RUNTIME_DIR"] = runtime;
        env["XDG_CACHE_HOME"] = Path.Combine(dir, "cache");
        env["XDG_CONFIG_HOME"] = Path.Combine(dir, "config");
        File.WriteAllText(Path.Combine(dir, "erikterm.toml"), "[prompt]\npreset = \"plain\"\nsegments = [\"path\", \"git\"]\nglyphs = \"plain\"\nlive = false\n"); // live: the connection would stay open for more
        int pid = 0;
        try
        {
            // Act: the init writes the cached script naming the service's socket; print starts the service
            await RunAsync(env, "prompt", "init", "zsh");
            string cached = File.ReadAllText(Path.Combine(dir, "cache", "erikterm", "prompt-init.zsh"));
            string socket = System.Text.RegularExpressions.Regex.Match(cached, "/[^'\"]*/prompt-[0-9a-f]{8}\\.sock").Value;
            string printed = await RunAsync(env, "prompt", "print", "--shell", "bash", "--cwd", project, "--width", "80",
                "--config-file", Path.Combine(dir, "erikterm.toml"), "--serve", socket);
            var sw = Stopwatch.StartNew();
            while (!File.Exists(socket) && sw.ElapsedMilliseconds < 10_000) await Task.Delay(50);
            var first = await AskServiceAsync(socket, project);
            // until git's runs settle (the first may rewrite .git/index, which counts as a change): the answer sent again as is
            var previous = first;
            while (sw.ElapsedMilliseconds < 15_000)
            {
                await Task.Delay(300);
                first = await AskServiceAsync(socket, project);
                if (ZshVisible(first.Answer).Contains("?1") && first.Answer == previous.Answer && first.Then.Length == 0) break;
                previous = first;
            }
            pid = first.Pid;
            File.WriteAllText(Path.Combine(project, "more.txt"), "y\n"); // git's next run sees one more
            var again = await AskServiceAsync(socket, project);
            var mode = File.GetUnixFileMode(socket);

            // Assert: the service answers in the config's preset; the same prompt is sent again at once, then redrawn
            await Assert.That(cached).Contains(socket).And.Contains("prompt init zsh");
            await Assert.That(Visible(printed)).Contains("main");
            await Assert.That(ZshVisible(first.Answer)).Contains("~/project · main ?1");
            await Assert.That(again.Answer).IsEqualTo(first.Answer);
            await Assert.That(ZshVisible(again.Then)).Contains("main ?2");
            await Assert.That(mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)).IsEqualTo(UnixFileMode.None);
            await Assert.That(pid).IsGreaterThan(0);

            // Act: SIGTERM, as on logout: it leaves and takes its socket with it
            Terminate(pid);
            pid = 0;
            sw.Restart();
            while (File.Exists(socket) && sw.ElapsedMilliseconds < 10_000) await Task.Delay(50);

            // Assert
            await Assert.That(File.Exists(socket)).IsFalse();
        }
        finally
        {
            if (pid > 0) Terminate(pid); // the service this test started, nothing else
        }
    }

    private static void Terminate(int pid)
    {
        using var kill = Process.Start("kill", ["-TERM", pid.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        kill.WaitForExit();
    }

    [Test]
    [RunOn(OS.Linux)] // zsh with zsh/net/socket; the shots go to ERIKTERM_PROMPT_SHOTS when set
    public async Task A_zsh_pane_shows_the_prompt_in_each_preset()
    {
        if (!File.Exists("/usr/bin/zsh") && !File.Exists("/bin/zsh")) return; // no zsh on this machine
        // Arrange
        string dir = AppRun.NewDirectory();
        string project = Path.Combine(dir, "home", "Repository", "erikterm");
        GitRepo.Init(project)
            .Write("Erik.slnx", "<Solution />\n").Write("package.json", "{ \"engines\": { \"node\": \"26.10.0\" } }\n").Commit("first")
            .Write("src/a.cs", "class A {}\n").Write("Erik.slnx", "<Solution>\n</Solution>\n");
        string zsh = File.Exists("/usr/bin/zsh") ? "/usr/bin/zsh" : "/bin/zsh";
        string presets = "powerline chevrons pills plain";
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = project,
            Config = $"default_prog = [\"{zsh}\", \"-f\"]\ninitial_cols = 110\ninitial_rows = 8\n",
            Script = """
                wait-file:go1
                shot:prompt-powerline.bmp
                wait-file:go2
                shot:prompt-chevrons.bmp
                wait-file:go3
                shot:prompt-pills.bmp
                wait-file:go4
                shot:prompt-plain.bmp
                wait-file:done
                close-window
                """,
        });
        string config = run.PathOf("erikterm.toml");
        string baseConfig = File.ReadAllText(config);

        // Act
        await run.TypeAsync($"eval \"$('{AppRun.Executable}' prompt init zsh)\"; clear");
        int step = 0;
        foreach (string preset in presets.Split(' '))
        {
            step++;
            string took = $"2.{step}s"; // each step its own, so the last step's text on the screen doesn't count
            File.WriteAllText(config, baseConfig + $"\n[prompt]\npreset = \"{preset}\"\nsegments = [\"path\", \"git\", \"diff\", \"duration\", \"exit\", \"dotnet\", \"node\"]\n");
            await run.CliAsync("reload-config");
            await Task.Delay(400); // the reload waits out its quiet period
            await run.TypeAsync($"clear; sleep 2.{step}; false");
            await run.WaitForTextAsync(took, timeoutMs: 20_000);
            run.Release($"go{step}");
            await run.WaitForFileAsync($"prompt-{preset}.bmp");
        }
        string text = await run.WaitForTextAsync("2.4s");
        // The transient prompt: after Enter the prompt the command was typed at shrinks to its marker line.
        await run.TypeAsync("echo trans''ient");
        string after = await run.WaitForTextAsync("\ntransient\n");
        run.Release("done");

        // Assert
        await Assert.That(text).Contains("~/Repository/erikterm").And.Contains("main").And.Contains("✘ 1");
        await Assert.That(after).Contains("❯ echo trans''ient\ntransient\n");
        await Assert.That(after.Split("~/Repository/erikterm").Length - 1).IsEqualTo(1); // only the new prompt's: the one before shrank
        foreach (string preset in presets.Split(' ')) await Checks.RenderedAsync(run, $"prompt-{preset}.bmp");
        if (Environment.GetEnvironmentVariable("ERIKTERM_PROMPT_SHOTS") is { Length: > 0 } shots)
        {
            Directory.CreateDirectory(shots);
            foreach (string preset in presets.Split(' '))
                File.Copy(run.PathOf($"prompt-{preset}.bmp"), Path.Combine(shots, $"prompt-{preset}.bmp"), overwrite: true);
        }
        await Checks.CleanExitAsync(run);
    }

    /// <summary>The repositories for the git state scenes, each with its folder and a text its prompt shows.</summary>
    private static List<(string Name, string Preset, string Extra, string Cwd, string Shows)> GitScenes(string home)
    {
        // feat: pushed, one commit ahead of its upstream, origin's main two commits on, a change in the work tree
        var drift = GitRepo.Init(Path.Combine(home, "drift")).Write("a.txt", "one\n").Commit("first");
        drift.Run("switch", "-q", "-c", "feat");
        drift.Write("b.txt", "b\n").Commit("pushed");
        drift.Run("remote", "add", "origin", "https://example.invalid/drift.git"); // never fetched: its refs are made here
        drift.Run("update-ref", "refs/remotes/origin/feat", "HEAD");
        drift.Run("config", "branch.feat.remote", "origin");
        drift.Run("config", "branch.feat.merge", "refs/heads/feat");
        drift.Write("c.txt", "c\n").Commit("not pushed");
        drift.Write("a.txt", "one\ntwo\n");
        drift.Run("switch", "-q", "main");
        drift.Write("m1.txt", "1\n").Commit("main 1").Write("m2.txt", "2\n").Commit("main 2");
        drift.Run("update-ref", "refs/remotes/origin/main", "HEAD");
        drift.Run("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        drift.Run("switch", "-q", "feat");
        drift.Write("a.txt", "one\ntwo\n");

        // a linked worktree whose branch's upstream is gone (merged and deleted on the server)
        var (main, worktree) = GitRepo.WithReviewWorktree(Path.Combine(home, "shop"));
        main.Run("remote", "add", "origin", "https://example.invalid/shop.git");
        main.Run("config", "branch.fix-cart-total.remote", "origin");
        main.Run("config", "branch.fix-cart-total.merge", "refs/heads/fix-cart-total");

        var rebase = GitRepo.RebaseConflict(Path.Combine(home, "rebase"));
        var merge = GitRepo.MergeConflict(Path.Combine(home, "merge"));
        const string Lead = "lead = \"\U000F17AB\"\nmarker = \"…\"\nmarker_color = \"blue\"\n";
        const string Git = "segments = [\"path\", \"git\", \"duration\", \"exit\"]\n";
        return
        [
            ("chevrons-lead", "chevrons", Lead + Git, drift.Path, "main −2"),
            ("compact", "compact", Git, drift.Path, "main −2"),
            ("git-drift", "powerline", Git, drift.Path, "main −2"),
            ("git-merged", "powerline", Git, worktree, "merged"),
            ("git-rebase", "powerline", Git, rebase.Path, "onto"),
            ("git-merge", "powerline", Git, merge.Path, "← feature/signin"),
        ];
    }

    [Test]
    [RunOn(OS.Linux)] // zsh with zsh/net/socket; the shots go to ERIKTERM_PROMPT_SHOTS when set
    public async Task A_zsh_pane_shows_the_git_states_drift_and_merged_hint()
    {
        if (!File.Exists("/usr/bin/zsh") && !File.Exists("/bin/zsh")) return; // no zsh on this machine
        // Arrange
        string dir = AppRun.NewDirectory();
        var scenes = GitScenes(Path.Combine(dir, "home"));
        string zsh = File.Exists("/usr/bin/zsh") ? "/usr/bin/zsh" : "/bin/zsh";
        var script = new StringBuilder();
        for (int i = 0; i < scenes.Count; i++) script.Append($"wait-file:go{i}\nshot:prompt-{scenes[i].Name}.bmp\n");
        script.Append("wait-file:done\nclose-window\n");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = scenes[0].Cwd,
            Config = $"default_prog = [\"{zsh}\", \"-f\"]\ninitial_cols = 110\ninitial_rows = 8\n",
            Script = script.ToString(),
        });
        string config = run.PathOf("erikterm.toml");
        string baseConfig = File.ReadAllText(config);

        // Act
        await run.TypeAsync($"eval \"$('{AppRun.Executable}' prompt init zsh)\"; clear");
        var seen = new List<string>();
        for (int i = 0; i < scenes.Count; i++)
        {
            var scene = scenes[i];
            File.WriteAllText(config, baseConfig + $"\n[prompt]\npreset = \"{scene.Preset}\"\n" + scene.Extra);
            await run.CliAsync("reload-config");
            await Task.Delay(400); // the reload waits out its quiet period
            await run.TypeAsync($"cd '{scene.Cwd}'; clear; sleep 1.{i + 1}");
            await run.WaitForTextAsync($"1.{i + 1}s", timeoutMs: 20_000);
            await run.TypeAsync("true"); // a second prompt: the background git run has filled the cache by now
            seen.Add(await run.WaitForTextAsync(scene.Shows, timeoutMs: 20_000));
            run.Release($"go{i}");
            await run.WaitForFileAsync($"prompt-{scene.Name}.bmp");
        }
        run.Release("done");

        // Assert
        await Assert.That(seen[0]).Contains("\U000F17AB").And.Contains("…");
        await Assert.That(seen[2]).Contains("feat ↑1").And.Contains("· main −2");
        await Assert.That(seen[3]).Contains("fix-cart-total ≢").And.Contains("\U000F00E2 merged");
        foreach (var scene in scenes) await Checks.RenderedAsync(run, $"prompt-{scene.Name}.bmp");
        if (Environment.GetEnvironmentVariable("ERIKTERM_PROMPT_SHOTS") is { Length: > 0 } shots)
        {
            Directory.CreateDirectory(shots);
            foreach (var scene in scenes)
                File.Copy(run.PathOf($"prompt-{scene.Name}.bmp"), Path.Combine(shots, $"prompt-{scene.Name}.bmp"), overwrite: true);
        }
        await Checks.CleanExitAsync(run);
    }
}
