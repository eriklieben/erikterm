namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Running Servers…: says so when nothing listens, lists two real servers in two tabs, opens one in the (stand-in)
/// browser and goes to the pane of each. On macOS and Windows this is what checks that a socket is matched to its pane.
/// </summary>
public class ServersTests
{
    /// <summary>Listens on a free port of the address it is given and writes the port to the file it is given.</summary>
    private const string NodeServer = """
        const fs = require('fs'), server = require('net').createServer(), file = process.argv[3];
        server.listen(0, process.argv[2], () => {
            fs.writeFileSync(file + '.new', String(server.address().port));
            fs.renameSync(file + '.new', file);
        });
        setTimeout(() => process.exit(), 600000);
        """;

    /// <summary>The same for a computer without node.</summary>
    private const string PythonServer = """
        import os, socket, sys, time
        s = socket.create_server((sys.argv[1], 0))
        with open(sys.argv[2] + '.new', 'w') as f: f.write(str(s.getsockname()[1]))
        os.rename(sys.argv[2] + '.new', sys.argv[2])
        time.sleep(600)
        """;

    /// <summary>The first of node, python3 and python on PATH, with its server; null when there is none.</summary>
    private static (string Program, string Source)? Interpreter()
    {
        string suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        foreach (var (name, source) in new[] { ("node", NodeServer), ("python3", PythonServer), ("python", PythonServer) })
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string program = Path.Combine(dir.Trim('"'), name + suffix);
                // Not Windows' own python.exe, which only opens the Store.
                if (File.Exists(program) && !dir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) return (program, source);
            }
        return null;
    }

    [Test]
    public async Task The_list_shows_the_servers_of_every_tab_opens_one_and_goes_to_its_pane()
    {
        // Arrange: the server is node_modules/vite's, so the list calls it vite.
        if (Interpreter() is not var (program, source))
        {
            Skip.Test("no node, python3 or python on PATH to run a server with");
            return;
        }
        string dir = AppRun.NewDirectory();
        string script = Path.Combine(dir, "node_modules", "vite", "bin", "vite.js");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        await File.WriteAllTextAsync(script, source);
        foreach (string project in new[] { "shop", "api" }) Directory.CreateDirectory(Path.Combine(dir, "home", project));
        string sh = Platform.ShPath(dir);
        string Serve(string project, string address, string portFile) =>
            $"cd '{sh}/home/{project}' && '{Platform.ShPath(program)}' '{Platform.ShPath(script)}' {address} '{sh}/{portFile}'";
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Script = """
                sleep:500
                action:RunningServers
                sleep:3000
                shot:none.bmp
                key:escape
                wait-file:first
                action:SpawnTab
                sleep:500
                wait-file:second
                action:RunningServers
                sleep:3000
                shot:list.bmp
                key:enter
                sleep:500
                action:RunningServers
                sleep:3000
                key:g
                wait-file:back
                action:RunningServers
                sleep:3000
                key:down
                key:g
                wait-file:done
                close-window
                """,
        });

        // Act: nothing yet, then a server in each of two tabs.
        var none = await Checks.RenderedAsync(run, "none.bmp");
        await run.TypeAsync(Serve("shop", "127.0.0.1", "port1"));
        string first = await File.ReadAllTextAsync(await run.WaitForFileAsync("port1"));
        run.Release("first");
        var panes = await run.WaitForPanesAsync(p => p.Length == 2);
        int secondPane = panes.ActiveTab().Single().Int("pane_id");
        await run.TypeAsync(Serve("api", "0.0.0.0", "port2"));
        await run.WaitForFileAsync("port2");
        run.Release("second");
        var list = await Checks.RenderedAsync(run, "list.bmp");

        // Assert: Enter on the first row; then g on it, from the second tab, and g on the second row, from the first.
        await Checks.DifferAsync(none, list, because: "the list with two servers");
        await Wait.UntilAsync(() => run.Calls.Contains($"{Platform.Opener} [http://localhost:{first}]"), "the browser was asked for the first server");
        await run.WaitForPanesAsync(p => p.ActiveTab().Single().Int("pane_id") != secondPane);
        run.Release("back");
        await run.WaitForPanesAsync(p => p.ActiveTab().Single().Int("pane_id") == secondPane);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
