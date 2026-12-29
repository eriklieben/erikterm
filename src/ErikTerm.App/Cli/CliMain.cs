using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Cli;

/// <summary>
/// <c>erikterm cli ...</c>: talks to a running instance over its control socket. Runs before SDL is
/// touched, so it opens no window and works over SSH or from scripts.
/// </summary>
internal static class CliMain
{
    private const string WaitForState = "wait-for-state";

    public static int Run(IReadOnlyList<string> args)
    {
        if (OperatingSystem.IsWindows() && IsForAgents(Subcommand(args))) return RunForAgent(args);
        if (!OperatingSystem.IsWindows() || !IsStatusline(args))
            return Run(args, Console.In, Console.Out, Console.Error, Environment.GetEnvironmentVariable);
        // An agent reads the status line as UTF-8; Windows' console streams use the code page, which garbles a prompt theme's glyphs.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8);
        return Run(args, stdin, stdout, Console.Error, Environment.GetEnvironmentVariable);
    }

    public static int Run(IReadOnlyList<string> args, TextReader stdin, TextWriter stdout, TextWriter stderr,
        Func<string, string?> env, TimeSpan? timeout = null)
    {
        CliInvocation inv;
        try
        {
            inv = CliParser.Parse(args);
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"erikterm cli: {ex.Message}");
            stderr.WriteLine("Run 'erikterm cli --help' for usage.");
            return RunCli.Handles(Subcommand(args)) ? RunExit.ErikTermFailed : CliExit.Failed;
        }
        if (inv.Help)
        {
            stdout.WriteLine(CliParser.Usage);
            return 0;
        }
        if (RunLocal(inv, stdin, stdout, stderr, env) is { } exit) return exit;

        string? socket = ResolveSocket(inv, env, out bool ownInstance);
        bool runs = RunCli.Handles(inv.Request.Command);
        if (socket is null)
        {
            int failed = ReportNoInstance(stderr, env);
            return runs ? RunExit.ErikTermFailed : failed;
        }

        var request = inv.Request;
        ApplyCallerContext(inv, stdin, env, ownInstance);
        if (request.Command == AskCli.Command) return AskCli.Run(request, socket, stdout, stderr);
        if (runs) return RunCli.Run(inv, socket, new RunCli.Streams(stdout, stderr), env);

        IpcResponse response;
        try
        {
            response = IpcClient.Send(socket, request, ReplyTimeout(request, timeout));
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            return ReportSendFailure(request, socket, ex, stdout, stderr);
        }
        if (!response.Ok)
        {
            stderr.WriteLine($"erikterm cli: {response.Error ?? "failed"}");
            return response.ExitCode ?? CliExit.Failed;
        }

        WriteResult(inv, response, stdout);
        return CliExit.Ok;
    }

    /// <summary>The commands an agent works with, whose text is any text: what a pane shows, a list, the user's answers.</summary>
    internal static bool IsForAgents(string? command) => RunCli.Handles(command) || command is "get-text" or WindowFeatures.WindowTodos.Command or AskCli.Command;

    /// <summary>
    /// Those on Windows: what an agent or script reads from a pipe or file, or writes to one, is UTF-8, not the console's code page.
    /// Text for a console itself goes through the console, which knows its own encoding.
    /// </summary>
    private static int RunForAgent(IReadOnlyList<string> args)
    {
        using var stdin = Console.IsInputRedirected ? new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) : null;
        using var stdout = Console.IsOutputRedirected ? Utf8(Console.OpenStandardOutput()) : null;
        using var stderr = Console.IsErrorRedirected ? Utf8(Console.OpenStandardError()) : null;
        return Run(args, stdin ?? Console.In, stdout ?? Console.Out, stderr ?? Console.Error, Environment.GetEnvironmentVariable);

        static StreamWriter Utf8(Stream stream) => new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
    }

    /// <summary>The commands that need no running erikterm (statusline uses one when there is); null for the others.</summary>
    private static int? RunLocal(CliInvocation inv, TextReader stdin, TextWriter stdout, TextWriter stderr, Func<string, string?> env) => inv.Request.Command switch
    {
        "report-usage" => AgentCli.Statusline(inv, stdin, stdout, env), // never fails loudly
        CliParser.RebuildUsage => UsageRebuildCli.Run(inv, stdout),
        CliParser.InstallStatusline => StatusLineCli.Run(inv, stdout, env, Environment.ProcessPath),
        CliParser.InstallSkill => SkillCli.Run(inv, stdin, stdout, env, Environment.ProcessPath),
        CliParser.Skill => SkillCli.PrintGuide(stdout, env, Environment.ProcessPath),
        AutomationCli.Command when inv.Request.AutomationAction == "log" => AutomationCli.Log(inv, stdout, Automations.AutomationLog.DefaultPath()),
        AutomationCli.Command when inv.Request.AutomationAction == "digest" => AutomationCli.Digest(stdout, Automations.AutomationLog.DefaultPath()),
        AutomationCli.Command when inv.Request.AutomationAction == "diagram" => AutomationCli.Diagram(inv.Request.AutomationName!, stdout, stderr, Config.SettingsLoader.DefaultPath()),
        AskCli.Command when inv.Request.NewPage => AskCli.New(inv.Request.Text!, stdout, stderr),
        WindowFeatures.WindowTodos.PaneCommand or Panes.AutomationsView.PaneCommand => WaitForEnd(stdin),
        "with-env" => AutomationCli.WithEnv(inv, stderr),
        _ => null,
    };

    /// <summary>What runs in a to-do pane: nothing, until the pane's terminal goes away.</summary>
    private static int WaitForEnd(TextReader stdin)
    {
        while (stdin.ReadLine() is not null) { /* nothing is typed there */ }
        return CliExit.Ok;
    }

    /// <summary>Whether the subcommand is <c>statusline</c> (after an optional <c>--socket PATH</c>).</summary>
    public static bool IsStatusline(IReadOnlyList<string> args) => Subcommand(args) == "statusline";

    /// <summary>The subcommand (after an optional <c>--socket PATH</c>), also of a command line that doesn't parse; null: none there.</summary>
    private static string? Subcommand(IReadOnlyList<string> args)
    {
        int i = 0;
        if (args.Count > 0 && args[0] == "--socket") i = 2;
        else if (args.Count > 0 && args[0].StartsWith("--socket=", StringComparison.Ordinal)) i = 1;
        return i < args.Count ? args[i] : null;
    }

    /// <summary>How long to wait for the reply: the commands that are answered late wait for what they asked for.</summary>
    private static TimeSpan? ReplyTimeout(IpcRequest request, TimeSpan? general) => request.Command switch
    {
        WaitForState when request.TimeoutMs is { } ms => TimeSpan.FromMilliseconds(ms) + WaitGrace,
        WaitForState => Timeout.InfiniteTimeSpan,
        "new-worktree" => NewWorktreeTimeout,
        "inbox" => InboxTimeout,
        _ => general ?? AskTimeout(request),
    };

    /// <summary>
    /// Reading or typing into a pane may wait while remote_control = "ask" asks the user (WindowFeatures/WindowPaneAccess.cs):
    /// as long as the question stays up, and a little more; null for everything else (the client's default).
    /// </summary>
    internal static TimeSpan? AskTimeout(IpcRequest request) => request.Command is "send-text" or "get-text" or "send-to-agent"
        ? TimeSpan.FromMilliseconds(WindowFeatures.WindowPaneAccess.AskMs) + WaitGrace
        : null;

    /// <summary>The instance enforces --timeout; this is for one too busy to answer.</summary>
    private static readonly TimeSpan WaitGrace = TimeSpan.FromSeconds(2);

    /// <summary>Longer than git is given for a large checkout (WorktreeGit).</summary>
    private static readonly TimeSpan NewWorktreeTimeout = TimeSpan.FromMinutes(6);
    /// <summary>inbox: gh's own time limit, twice (another window's fetch may be running first), and a little more.</summary>
    private static readonly TimeSpan InboxTimeout = TimeSpan.FromSeconds(45);

    private static int ReportSendFailure(IpcRequest request, string socket, Exception ex, TextWriter stdout, TextWriter stderr)
    {
        if (request.Command == WaitForState && ex is TimeoutException)
        {
            stderr.WriteLine("erikterm cli: timed out waiting for erikterm");
            return CliExit.TimedOut;
        }
        if (request.Command == WaitForState && ex is IOException) // the instance quit mid-wait, and its panes with it
        {
            if (WaitStates.Parse(request.State)?.Contains(WaitStates.Exit) == true)
            {
                stdout.WriteLine(WaitStates.Exit);
                stdout.Flush();
                return CliExit.Ok;
            }
            stderr.WriteLine("erikterm cli: erikterm quit while waiting");
            return CliExit.PaneGone;
        }
        stderr.WriteLine($"erikterm cli: {socket}: {ex.Message}");
        return CliExit.Failed;
    }

    private static int ReportNoInstance(TextWriter stderr, Func<string, string?> env)
    {
        string dir = IpcPaths.Directory(env);
        if (Directory.Exists(dir) && IpcPaths.DirectoryProblem(dir) is { } problem)
            stderr.WriteLine($"erikterm cli: not using {dir}: {problem}; pass --socket PATH");
        else
            stderr.WriteLine($"erikterm cli: no running erikterm found (looked in {dir}); pass --socket PATH");
        return CliExit.Failed;
    }

    private static void ApplyCallerContext(CliInvocation inv, TextReader stdin, Func<string, string?> env, bool ownInstance)
    {
        var request = inv.Request;
        if (ownInstance && request.PaneId is null && int.TryParse(env(IpcPaths.PaneVariable), out int envPane))
            request.PaneId = envPane;
        if (inv.ReadStdin) request.Text = stdin.ReadToEnd();
        if (inv.HookInput)
        {
            string hook = stdin.ReadToEnd();
            request.Message ??= AgentCli.HookMessage(hook);
            request.Kind ??= AgentCli.HookKind(hook);
        }
    }

    private static void WriteResult(CliInvocation inv, IpcResponse response, TextWriter stdout)
    {
        switch (inv.Request.Command)
        {
            case "list":
                var panes = response.Panes ?? [];
                stdout.Write(inv.Format == "json"
                    ? JsonSerializer.Serialize(panes, IpcJson.Pretty.ListPaneInfo) + "\n"
                    : FormatTable(panes));
                break;
            case "split-pane" or "spawn" or "get-pane-direction" or "new-worktree":
                if (response.PaneId is { } id) stdout.WriteLine(id);
                break;
            case "get-text" or WaitForState or "todo":
                stdout.Write(response.Output ?? "");
                break;
            case "inbox":
                var report = response.Inbox ?? new Integrations.InboxReport();
                stdout.Write(inv.Format == "json"
                    ? JsonSerializer.Serialize(report, IpcJson.Pretty.InboxReport) + "\n"
                    : Integrations.InboxProviders.FormatText(report));
                break;
            case AutomationCli.Command:
                stdout.Write(AutomationResult(inv, response));
                break;
            case "agents":
                var agents = response.Agents ?? [];
                stdout.Write(inv.Format == "json"
                    ? JsonSerializer.Serialize(agents, IpcJson.Pretty.ListAgentInfo) + "\n"
                    : AgentCli.FormatAgents(agents));
                break;
        }
        stdout.Flush();
    }

    /// <summary>What <c>automation</c> prints: the list, as JSON or a table, or what the action answered.</summary>
    internal static string AutomationResult(CliInvocation inv, IpcResponse response)
    {
        if (inv.Request.AutomationAction != "list") return response.Output ?? "";
        var automations = response.Automations ?? [];
        return inv.Format == "json"
            ? JsonSerializer.Serialize(automations, IpcJson.Pretty.ListAutomationInfo) + "\n"
            : AutomationCli.FormatList(automations);
    }

    /// <summary>
    /// --socket, else $ERIKTERM_SOCKET (when it still exists), else the last-focused / only running
    /// instance. <paramref name="ownInstance"/>: the socket is the one this shell's pane belongs to,
    /// so $ERIKTERM_PANE is meaningful there.
    /// </summary>
    public static string? ResolveSocket(CliInvocation inv, Func<string, string?> env, out bool ownInstance)
    {
        string? fromEnv = env(IpcPaths.SocketVariable) is { Length: > 0 } e && File.Exists(e) ? e : null;
        if (inv.Socket is { } explicitSocket)
        {
            ownInstance = fromEnv is not null && SamePath(explicitSocket, fromEnv);
            return explicitSocket;
        }
        if (fromEnv is not null)
        {
            ownInstance = true;
            return fromEnv;
        }
        ownInstance = false;
        return IpcPaths.Discover(IpcPaths.Directory(env));
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The <c>wezterm cli list</c> table: TABID PANEID SIZE TITLE CWD (plus WINID / WORKSPACE).</summary>
    public static string FormatTable(IReadOnlyList<PaneInfo> panes)
    {
        string[] header = ["WINID", "TABID", "PANEID", "WORKSPACE", "SIZE", "TITLE", "CWD"];
        var rows = new List<string[]> { header };
        foreach (var p in panes)
            rows.Add([p.WindowId.ToString(), p.TabId.ToString(), p.PaneId.ToString(), p.Workspace,
                $"{p.Size.Cols}x{p.Size.Rows}", p.Title, p.Cwd]);
        var sb = new StringBuilder();
        CliTable.Append(sb, rows, rightAligned: 3);
        return sb.ToString();
    }
}
