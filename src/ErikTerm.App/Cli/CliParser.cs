using System.Globalization;
using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Cli;

public sealed class CliUsageException(string message) : Exception(message);

/// <summary>A parsed <c>erikterm cli ...</c> command line.</summary>
internal sealed class CliInvocation
{
    public required IpcRequest Request { get; init; }
    /// <summary>--socket; null = $ERIKTERM_SOCKET or discovery.</summary>
    public string? Socket { get; init; }
    /// <summary>list --format: "table" or "json".</summary>
    public string Format { get; init; } = CliParser.TableFormat;
    /// <summary>send-text without TEXT: the text comes from stdin.</summary>
    public bool ReadStdin { get; init; }
    public bool Help { get; init; }
    /// <summary>set-agent-status --hook-input: stdin is a Claude Code hook's JSON (message / prompt / tool).</summary>
    public bool HookInput { get; init; }
    /// <summary>statusline --passthrough CMD: run the user's own status line command and print its output.</summary>
    public string? Passthrough { get; init; }
    /// <summary>install-statusline --agent: claude, copilot or all (the default); install-skill: one of SkillAgent's, or all.</summary>
    public string? Agent { get; init; }
    /// <summary>install-statusline, install-skill --uninstall: take erikterm's status line or skill out again.</summary>
    public bool Uninstall { get; init; }
    /// <summary>install-statusline, install-skill --dry-run: only say what would change.</summary>
    public bool DryRun { get; init; }
    /// <summary>install-skill --yes: go ahead without the question.</summary>
    public bool Yes { get; init; }
    /// <summary>rebuild-usage --days: how many days back (today included).</summary>
    public int Days { get; init; } = CliParser.RebuildDays;
    /// <summary>rebuild-usage --apply: write the rebuilt days (without it, only show them).</summary>
    public bool Apply { get; init; }
    /// <summary>automation log --limit N: how many runs; --full: with each run's prompt and output.</summary>
    public int? Limit { get; init; }
    public bool Full { get; init; }
    /// <summary>run --wait: wait for the program and exit with its status.</summary>
    public bool Wait { get; init; }
}

/// <summary>
/// Parses <c>erikterm cli</c> arguments (everything after "cli"). Subcommand and flag names follow
/// <c>wezterm cli</c>; flags may come before or after positional arguments, as <c>--flag value</c> or
/// <c>--flag=value</c>, and everything after <c>--</c> is the program to run.
/// </summary>
internal static class CliParser
{
    private const string PaneIdOption = "pane-id";
    private const string TabIdOption = "tab-id";
    private const string WindowIdOption = "window-id";
    private const string FormatOption = "format";
    internal const string TableFormat = "table";
    private const string StateOption = "state";
    private const string PercentOption = "percent";
    private const string BottomOption = "bottom";
    private const string RightOption = "right";
    private const string HorizontalOption = "horizontal";
    private const string PreviousOption = "previous";
    private const string SplitOption = "split";
    private const string AgentOption = "agent";
    private const string TitleOption = "title";
    private const string LimitOption = "limit";
    private const string UninstallOption = "uninstall";
    private const string DryRunOption = "dry-run";
    private const string TimeoutOption = "timeout";
    private const string WaitOption = "wait";

    public const string Usage = """
        usage: erikterm cli [--socket PATH] <subcommand> [options]
               erikterm cli --version                 print the version and commit

        Controls a running erikterm. Inside an erikterm pane it targets that pane and its window
        ($ERIKTERM_SOCKET, $ERIKTERM_PANE); elsewhere the most recently focused window of the most
        recently focused instance. --pane-id ID picks another pane, --window-id ID another window
        (ids from `list`; one instance can have several windows).

          list [--format table|json]                  panes of every tab of every window
          split-pane [--left|--right|--top|--bottom] [--percent N] [--cwd DIR] [--pane-id ID] [-- PROG ARGS...]
                                                      split a pane (default --bottom); prints the new pane id
          run [--wait [--timeout DURATION] [--format text|json]] [--left|--right|--top|--bottom] [--percent N]
              [--cwd DIR] [--new-pane] [--keep] [--pane-id ID] -- PROG ARGS...
                                                      run a program in a command pane next to this one, without taking
                                                      the focus; prints the pane id, or with --wait waits and exits
                                                      with the program's status. The pane closes 5 seconds after
                                                      success and stays after a failure (run_close_after and
                                                      run_close_failed_after in the config; --keep: always stays); your
                                                      next run uses it again (--new-pane: always a new one)
          wait --pane-id ID [--text TEXT] [--timeout DURATION] [--format text|json]
                                                      wait until the pane's program ends and exit with its status, also
                                                      when it ended already or the pane has closed since. --text: until
                                                      TEXT is in the pane, and exit 0; 1 when the program ends first
          todo [--left|--right|--top|--bottom] [--percent N] [--pane-id ID]
                                                      show the Markdown list on stdin (# title, "- [ ] step") in a todo
                                                      pane next to this one, or change the one shown. [x] done,
                                                      [~] in progress, [?] needs the user, [-] dropped; ## starts a section
          todo --remove ITEM                          take one item off it, by its text
          todo --close                                close it
          ask [--title TITLE] [--timeout DURATION] [--pane-id ID] DIR|FILE.html
                                                      serve a web page with questions, put it in the todo list, wait
                                                      for the user to send the answers and print them (also saved as
                                                      answers.json next to the page)
          ask --new DIR                               write such a page to start from
          spawn [--cwd DIR] [--pane-id ID] [--window-id ID | --new-window] [-- PROG ARGS...]
                                                      open a new tab (in that window), or a new window;
                                                      prints its pane id
          activate-window --window-id ID              raise / focus a window (Wayland: the compositor decides)
          send-text [--pane-id ID] [--no-paste] [TEXT]
                                                      type TEXT (or stdin), as a bracketed paste unless --no-paste
          get-text [--pane-id ID] [--start-line N] [--end-line N] [--escapes]
                                                      print the screen (negative lines reach into the scrollback)
          activate-pane [--pane-id ID]                focus a pane (switching tabs if needed)
          activate-pane-direction [--pane-id ID] Left|Right|Up|Down
          get-pane-direction [--pane-id ID] Left|Right|Up|Down
                                                      print the neighbouring pane's id (nothing at an edge)
          adjust-pane-size [--pane-id ID] [--amount N] Left|Right|Up|Down
                                                      move the pane's edge N cells (default 1)
          zoom-pane [--pane-id ID] [--zoom|--unzoom|--toggle]
          kill-pane [--pane-id ID]
          activate-tab (--tab-index N | --tab-relative N | --tab-id ID)
                                                      tab index is 0-based, negative counts from the end
          swap-pane [--pane-id ID] [--with ID | --previous]
                                                      trade places with another pane (default: the next one)
          rotate-panes [--pane-id ID | --tab-id ID] [--counter-clockwise]
                                                      move every pane of the tab one place on
          select-layout [--pane-id ID | --tab-id ID] even-horizontal|even-vertical|main-vertical|main-horizontal|tiled|even
                                                      arrange the tab's panes (even: equal sizes, same splits)
          move-pane-to-new-tab [--pane-id ID]         take a pane out of its split into a tab of its own
          set-tab-title [--pane-id ID | --tab-id ID] TITLE
          set-tab-color [--pane-id ID | --tab-id ID] COLOR
                                                      red, yellow, green, cyan, blue, magenta (the theme's),
                                                      #rrggbb, or none
          set-window-title TITLE
          reload-config
          agents [--format table|json]                coding agents in every tab, waiting first
          inbox [--format text|json]                  pull requests waiting for your review, your open pull requests
                                                      with their checks, issues and work items assigned to you; in the
                                                      open panes' repositories, inbox_repos and [[inbox_azure_devops]]
                                                      (GitHub through gh, Azure DevOps through az)
          set-agent-status [--pane-id ID] --state waiting|working|done|idle|clear [--message TEXT] [--kind KIND] [--hook-input]
                                                      report an agent's state (for Claude Code hooks; --hook-input
                                                      reads the hook's JSON from stdin for the message)
          new-worktree [--cwd DIR] [--branch NAME] [--base REF] [--agent KEY [--prompt TEXT] [--agent-args ARGS]
                       [--model MODEL] [--effort LEVEL]] [--issue N | --pr N] [--tab|--split] [--background]
                       [--pane-id ID] [--window-id ID]
                                                      create a git worktree and open it like New Agent Worktree (a shell
                                                      without --agent); looks in --cwd, else the pane given by --pane-id,
                                                      else this directory; prints the new pane id. --issue N: the prompt
                                                      and branch come from GitHub issue N; --pr N: check out PR N's
                                                      branch (looked up with gh)
          wait-for-state [--pane-id ID] --state STATE[,STATE...] [--timeout DURATION]
                                                      block until the pane's agent is idle, working, waiting, done or
                                                      none, or the pane's program is gone (exit); prints the state.
                                                      idle counts a finished turn you haven't seen; done also counts a
                                                      turn that ended while waiting, so use it right after a launch.
                                                      DURATION: 30, 30s, 500ms, 5m, 1h (default: no limit)
          automation list [--format table|json]       each [[automation]]: schedule, next and last run
          automation run|enable|disable NAME          run one now (also when disabled), or switch it on or
                                                      off until its enabled changes in the config
          automation log [NAME] [--limit N] [--full] [--format table|json]
                                                      past runs, newest first, from automation-runs.jsonl
                                                      (needs no running erikterm); --full adds each run's
                                                      prompt and the last lines its agent showed
          automation digest                           the runs of the last 24 hours in a few lines,
                                                      as automation_digest says them
          automation diagram NAME                     the automation as a Mermaid diagram (agentflow), from
                                                      the config file; needs no running erikterm
          statusline [--pane-id ID] [--passthrough CMD]
                                                      Claude Code status line: reads its JSON on stdin, tells erikterm
                                                      the model, cost and context use, prints a status line
          rebuild-usage [--days N] [--apply]
                                                      work out what agents spent each day from Claude Code's transcripts
                                                      and Copilot CLI's session logs (the last 30 days, or N), for a usage
                                                      history that counted a session twice; shows saved against rebuilt,
                                                      and with --apply keeps a copy of the file and replaces those days;
                                                      needs no running erikterm
          install-statusline [--agent claude|copilot|all] [--uninstall] [--dry-run]
                                                      set up erikterm's status line in Claude Code's and GitHub Copilot
                                                      CLI's settings.json (another one keeps working inside it), or take
                                                      it out again; needs no running erikterm
          install-skill [--agent claude|codex|copilot|gemini|droid|all] [--uninstall] [--dry-run] [--yes]
                                                      teach coding agents to use erikterm's panes: puts a small skill in
                                                      their personal skills folder, or takes it out again. Shows what it
                                                      would do and asks (--yes: doesn't); needs no running erikterm
          skill                                       print the guide that skill points the agents to

        Exit status: 0 on success, 1 on any error (with a message on stderr). wait-for-state also exits 2 on
        timeout and 3 when the pane is unknown or closed. run --wait and wait exit with the program's own status
        (128 + N when signal N ended it), 124 on timeout, 125 when erikterm fails (no such pane, refused, erikterm
        quit, a wrong option) and 130 when Ctrl+C stops the waiting; the program then goes on running.
        """;

    private static readonly HashSet<string> ValueFlags =
        ["socket", PaneIdOption, PercentOption, "cwd", "start-line", "end-line", "amount", "tab-index", "tab-relative", TabIdOption, FormatOption, WindowIdOption,
         StateOption, "message", "kind", "passthrough", "with", "branch", "base", AgentOption, "prompt", "agent-args", "model", "effort", "issue", "pr", TimeoutOption, "days", LimitOption, "text", "remove", TitleOption];

    private static readonly HashSet<string> BoolFlags =
        ["left", RightOption, "top", BottomOption, HorizontalOption, "no-paste", "escapes", "zoom", "unzoom", "toggle", "help", "new-window", "hook-input",
         PreviousOption, "counter-clockwise", "tab", SplitOption, "background", UninstallOption, DryRunOption, "yes", "apply", "full", WaitOption, "new-pane", "keep", "close", "new"];

    /// <summary>What a subcommand adds to the request once its arguments have passed <see cref="CheckAgainstSpec"/>.</summary>
    private delegate void FillRequest(CommandLine line, IpcRequest request);

    private readonly record struct CommandSpec(string[] Flags, int MinArgs, int MaxArgs, bool Program, FillRequest? Fill);

    /// <summary>The arguments read so far, and what <see cref="FillRequest"/> rules decide beyond the request itself.</summary>
    private sealed class CommandLine
    {
        public string? Subcommand;
        public readonly Dictionary<string, string?> Flags = new(StringComparer.Ordinal);
        public readonly List<string> Positionals = [];
        public string[]? Program;
        public string Format = TableFormat;
        public bool ReadStdin;

        public bool Has(string name) => Flags.ContainsKey(name);

        public string? Value(string name) => Flags.GetValueOrDefault(name);

        public int? Int(string name)
        {
            if (!Flags.TryGetValue(name, out var v)) return null;
            return int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n)
                ? n
                : throw new CliUsageException($"--{name}: expected a whole number, got '{v}'");
        }
    }

    /// <summary>Flags each subcommand accepts (besides --socket and --help), its positional count, whether it takes "-- PROG" and what it adds to the request.</summary>
    private static readonly Dictionary<string, CommandSpec> Commands = new()
    {
        ["list"] = new([FormatOption], 0, 0, false, FillFormat),
        ["split-pane"] = new([PaneIdOption, "left", RightOption, "top", BottomOption, HorizontalOption, PercentOption, "cwd"], 0, 0, true, FillSplit),
        ["run"] = new([PaneIdOption, "left", RightOption, "top", BottomOption, HorizontalOption, PercentOption, "cwd", WaitOption, TimeoutOption, FormatOption, "new-pane", "keep"], 0, 0, true, FillRun),
        ["wait"] = new([PaneIdOption, "text", TimeoutOption, FormatOption], 0, 0, false, FillWait),
        ["todo"] = new([PaneIdOption, "left", RightOption, "top", BottomOption, HorizontalOption, PercentOption, "close", "remove"], 0, 0, false, FillTodo),
        [AskCli.Command] = new([PaneIdOption, TitleOption, TimeoutOption, "new"], 1, 1, false, FillAsk),
        [Panes.AutomationsView.PaneCommand] = new([], 0, 0, false, null), // the same, in the Automations tab
        [WindowFeatures.WindowTodos.PaneCommand] = new([], 0, 0, false, null), // not in --help: what runs in a to-do pane
        ["spawn"] = new([PaneIdOption, "cwd", WindowIdOption, "new-window"], 0, 0, true, FillSpawn),
        ["activate-window"] = new([WindowIdOption], 0, 0, false, FillActivateWindow),
        ["send-text"] = new([PaneIdOption, "no-paste"], 0, 1, false, FillSendText),
        ["get-text"] = new([PaneIdOption, "start-line", "end-line", "escapes"], 0, 0, false, FillGetText),
        ["activate-pane"] = new([PaneIdOption], 0, 0, false, null),
        ["activate-pane-direction"] = new([PaneIdOption], 1, 1, false, FillDirection),
        ["get-pane-direction"] = new([PaneIdOption], 1, 1, false, FillDirection),
        ["adjust-pane-size"] = new([PaneIdOption, "amount"], 1, 1, false, FillAdjustSize),
        ["zoom-pane"] = new([PaneIdOption, "zoom", "unzoom", "toggle"], 0, 0, false, FillZoom),
        ["kill-pane"] = new([PaneIdOption], 0, 0, false, null),
        ["activate-tab"] = new([PaneIdOption, "tab-index", "tab-relative", TabIdOption], 0, 0, false, FillActivateTab),
        ["set-tab-title"] = new([PaneIdOption, TabIdOption], 1, 1, false, FillTitle),
        ["set-tab-color"] = new([PaneIdOption, TabIdOption], 1, 1, false, FillTabColor),
        ["set-window-title"] = new([PaneIdOption], 1, 1, false, FillTitle),
        ["reload-config"] = new([], 0, 0, false, null),
        ["agents"] = new([FormatOption], 0, 0, false, FillFormat),
        ["inbox"] = new([FormatOption], 0, 0, false, FillTextFormat),
        ["set-agent-status"] = new([PaneIdOption, StateOption, "message", "kind", "hook-input"], 0, 1, false, FillAgentStatus),
        ["statusline"] = new([PaneIdOption, "passthrough"], 0, 0, false, FillStatusline),
        ["rebuild-usage"] = new(["days", "apply"], 0, 0, false, FillRebuildUsage),
        ["install-statusline"] = new([AgentOption, UninstallOption, DryRunOption], 0, 0, false, FillInstallStatusline),
        [InstallSkill] = new([AgentOption, UninstallOption, DryRunOption, "yes"], 0, 0, false, FillInstallSkill),
        [Skill] = new([], 0, 0, false, null),
        ["with-env"] = new([], 1, 32, true, FillWithEnv), // not in --help: how a worktree launch gives the agent an automation's profile on Windows
        ["swap-pane"] = new([PaneIdOption, "with", PreviousOption], 0, 0, false, FillSwap),
        ["rotate-panes"] = new([PaneIdOption, TabIdOption, "counter-clockwise"], 0, 0, false, FillRotate),
        ["select-layout"] = new([PaneIdOption, TabIdOption], 1, 1, false, FillLayout),
        ["move-pane-to-new-tab"] = new([PaneIdOption], 0, 0, false, null),
        ["new-worktree"] = new([PaneIdOption, WindowIdOption, "cwd", "branch", "base", AgentOption, "prompt", "agent-args", "model", "effort", "issue", "pr", "tab", SplitOption, "background"], 0, 0, false, FillNewWorktree),
        ["wait-for-state"] = new([PaneIdOption, StateOption, TimeoutOption], 0, 1, false, FillWaitForState),
        ["automation"] = new([FormatOption, LimitOption, "full"], 1, 2, false, FillAutomation),
    };

    /// <summary>select-layout's names (tmux's, plus even: the current splits with equal shares).</summary>
    public static readonly string[] Layouts = ["even-horizontal", "even-vertical", "main-vertical", "main-horizontal", "tiled", "even"];

    public static IEnumerable<string> CommandNames => Commands.Keys;

    /// <summary>The options <paramref name="command"/> accepts, without the dashes (besides --socket and --help).</summary>
    public static IReadOnlyList<string> OptionsOf(string command) => Commands[command].Flags;

    /// <exception cref="CliUsageException">The arguments don't make sense; the message says why.</exception>
    public static CliInvocation Parse(IReadOnlyList<string> args)
    {
        var line = ReadArguments(args);
        string? socket = line.Value("socket");
        if (line.Has("help") || line.Subcommand is not { } sub)
            return new CliInvocation { Request = new IpcRequest { Command = line.Subcommand ?? "" }, Socket = socket, Help = true };
        if (!Commands.TryGetValue(sub, out var spec))
            throw new CliUsageException($"unknown subcommand '{sub}' (one of: {string.Join(", ", Commands.Keys)})");
        CheckAgainstSpec(sub, spec, line);

        var r = new IpcRequest { Command = sub, PaneId = line.Int(PaneIdOption), TabId = line.Int(TabIdOption), WindowId = line.Int(WindowIdOption) };
        spec.Fill?.Invoke(line, r);
        return new CliInvocation
        {
            Request = r, Socket = socket, Format = line.Format, ReadStdin = line.ReadStdin,
            HookInput = line.Has("hook-input"), Passthrough = line.Value("passthrough"),
            Agent = sub is InstallStatusline or InstallSkill ? line.Value(AgentOption) : null, Uninstall = line.Has(UninstallOption), DryRun = line.Has(DryRunOption),
            Yes = line.Has("yes"),
            Days = line.Int("days") ?? RebuildDays, Apply = line.Has("apply"),
            Limit = line.Int(LimitOption), Full = line.Has("full"), Wait = line.Has(WaitOption),
        };
    }

    private static CommandLine ReadArguments(IReadOnlyList<string> args)
    {
        var line = new CommandLine();
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a == "--")
            {
                line.Program = args.Skip(i + 1).ToArray();
                break;
            }
            if (a is "-h") line.Flags["help"] = null;
            else if (a.StartsWith("--", StringComparison.Ordinal)) ReadOption(args, ref i, line.Flags);
            else if (line.Subcommand is null) line.Subcommand = a;
            else line.Positionals.Add(a);
        }
        return line;
    }

    /// <summary>Records the option at <paramref name="i"/>; a value given as the next argument moves <paramref name="i"/> on to it.</summary>
    private static void ReadOption(IReadOnlyList<string> args, ref int i, Dictionary<string, string?> flags)
    {
        string a = args[i];
        int eq = a.IndexOf('=');
        string name = eq > 0 ? a[2..eq] : a[2..];
        string? inline = eq > 0 ? a[(eq + 1)..] : null;
        if (ValueFlags.Contains(name))
        {
            if (inline is null)
            {
                if (i + 1 >= args.Count) throw new CliUsageException($"--{name} needs a value");
                inline = args[++i];
            }
            flags[name] = inline;
        }
        else if (BoolFlags.Contains(name))
        {
            if (inline is not null) throw new CliUsageException($"--{name} takes no value");
            flags[name] = null;
        }
        else throw new CliUsageException($"unknown option '{a}'");
    }

    private static void CheckAgainstSpec(string sub, CommandSpec spec, CommandLine line)
    {
        if (line.Flags.Keys.FirstOrDefault(f => f != "socket" && !spec.Flags.Contains(f)) is { } unknown)
            throw new CliUsageException($"'{sub}' doesn't take --{unknown}");
        if (line.Positionals.Count < spec.MinArgs) throw new CliUsageException(MissingArgumentMessage(sub));
        if (line.Positionals.Count > spec.MaxArgs) throw new CliUsageException($"unexpected argument '{line.Positionals[spec.MaxArgs]}' for '{sub}'");
        if (line.Program is not null && !spec.Program) throw new CliUsageException($"'{sub}' doesn't run a program (unexpected '--')");
    }

    private static string MissingArgumentMessage(string sub)
    {
        if (sub.EndsWith(TitleOption, StringComparison.Ordinal)) return $"'{sub}' needs a TITLE";
        return sub switch
        {
            "set-tab-color" => $"'{sub}' needs a COLOR ({string.Join(", ", Config.TabColors.Offered)}, #rrggbb or none)",
            "select-layout" => $"'{sub}' needs a layout ({string.Join(", ", Layouts)})",
            "automation" => AutomationUsage,
            AskCli.Command => $"'{sub}' needs a directory with an index.html, or an HTML file (--new DIR writes one)",
            _ => $"'{sub}' needs a direction (Left, Right, Up or Down)",
        };
    }

    // ---- What each subcommand adds to the request (the Fill column of Commands) --------------------------------

    /// <summary>with-env NAME=value… -- PROGRAM ARGS…: the variables, checked; the program is the invocation's.</summary>
    private static void FillWithEnv(CommandLine line, IpcRequest r)
    {
        if (line.Program is not { Length: > 0 }) throw new CliUsageException("'with-env' needs -- and the program to run");
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in line.Positionals)
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0 || !pair[..eq].All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) throw new CliUsageException($"'with-env' expects NAME=value, got '{pair}'");
            env[pair[..eq]] = pair[(eq + 1)..];
        }
        r.AgentEnvironment = env;
        r.Argv = line.Program;
    }

    private const string AutomationUsage = "'automation' needs list, run NAME, enable NAME, disable NAME, log [NAME], digest or diagram NAME";

    /// <summary>automation list | run NAME | enable NAME | disable NAME | log [NAME] [--limit N] [--full] | digest | diagram NAME.</summary>
    private static void FillAutomation(CommandLine line, IpcRequest r)
    {
        string action = line.Positionals[0].Trim().ToLowerInvariant();
        string? name = line.Positionals.Count > 1 ? line.Positionals[1] : null;
        switch (action)
        {
            case "list" when name is null: break;
            case "run" or "enable" or "disable" or "diagram" when name is not null: break;
            case "log": break;
            case "digest" when name is null: break;
            default: throw new CliUsageException(AutomationUsage);
        }
        if (action != "log" && (line.Has(LimitOption) || line.Has("full"))) throw new CliUsageException("--limit and --full are for 'automation log'");
        if (line.Int(LimitOption) is <= 0) throw new CliUsageException("--limit: expected a number above 0");
        FillFormat(line, r);
        r.AutomationAction = action;
        r.AutomationName = name;
    }

    private static void FillFormat(CommandLine line, IpcRequest _)
    {
        line.Format = line.Value(FormatOption) ?? TableFormat;
        if (line.Format is not (TableFormat or "json")) throw new CliUsageException($"--format: expected table or json, got '{line.Format}'");
    }

    /// <summary>inbox, run and wait --format text|json (table is taken for text, like list and agents).</summary>
    private static void FillTextFormat(CommandLine line, IpcRequest _)
    {
        string format = line.Value(FormatOption) ?? "text";
        line.Format = format switch
        {
            "text" or TableFormat => TableFormat,
            "json" => "json",
            _ => throw new CliUsageException($"--format: expected text or json, got '{format}'"),
        };
    }

    private static void FillAgentStatus(CommandLine line, IpcRequest r)
    {
        string? state = line.Value(StateOption) ?? (line.Positionals.Count == 1 ? line.Positionals[0] : null);
        if (state is null) throw new CliUsageException("'set-agent-status' needs --state waiting|working|done|idle|clear");
        if (ErikTerm.Ui.AgentStatus.AgentStateText.Parse(state) is null)
            throw new CliUsageException($"--state: expected waiting, working, done, idle or clear, got '{state}'");
        r.State = state.Trim().ToLowerInvariant();
        r.Message = line.Value("message");
        r.Kind = line.Value("kind");
    }

    private static void FillStatusline(CommandLine _, IpcRequest r) => r.Command = "report-usage";

    /// <summary>The subcommand that sets up the agents' status lines (local: no request goes to erikterm).</summary>
    public const string InstallStatusline = "install-statusline";

    /// <summary>The agents install-statusline --agent names: claude, copilot or all.</summary>
    public static readonly string[] StatuslineAgents = ["claude", "copilot", "all"];

    /// <summary>The subcommand that works the daily usage out again (local: no request goes to erikterm).</summary>
    public const string RebuildUsage = "rebuild-usage";

    /// <summary>rebuild-usage's default number of days: Claude Code keeps a transcript for 30 days unless told otherwise.</summary>
    public const int RebuildDays = 30;

    private static void FillRebuildUsage(CommandLine line, IpcRequest _)
    {
        if (line.Int("days") is { } days && days is < 1 or > AgentCostLedger.KeepDays)
            throw new CliUsageException($"--days: expected 1 to {AgentCostLedger.KeepDays}, got {days}");
    }

    private static void FillInstallStatusline(CommandLine line, IpcRequest _)
    {
        if (line.Value(AgentOption) is { } agent && !StatuslineAgents.Contains(agent))
            throw new CliUsageException($"--agent: expected claude, copilot or all, got '{agent}'");
    }

    /// <summary>The subcommand that installs the agents' skill, and the one that prints its guide (both local).</summary>
    public const string InstallSkill = "install-skill", Skill = "skill";

    private static void FillInstallSkill(CommandLine line, IpcRequest _)
    {
        if (line.Value(AgentOption) is { } agent and not "all" && !Array.Exists(SkillAgent.All, a => a.Flag == agent))
            throw new CliUsageException($"--agent: expected {string.Join(", ", SkillAgent.All.Select(a => a.Flag))} or all, got '{agent}'");
    }

    private static void FillSplit(CommandLine line, IpcRequest r)
    {
        string[] sides = ["left", RightOption, "top", BottomOption, HorizontalOption];
        var given = sides.Where(line.Has).ToList();
        if (given.Count > 1) throw new CliUsageException("give only one of --left, --right, --top, --bottom");
        r.Direction = given.FirstOrDefault() switch
        {
            "left" => "Left",
            RightOption or HorizontalOption => "Right",
            "top" => "Up",
            _ => "Down",
        };
        r.Percent = line.Int(PercentOption);
        if (r.Percent is < 1 or > 99) throw new CliUsageException("--percent must be between 1 and 99");
        r.Cwd = CwdFlag(line.Flags);
        r.Argv = line.Program is { Length: > 0 } ? line.Program : null;
    }

    /// <summary>Like split-pane, but in the directory it is called from, with the side left to erikterm when none is given, and never without a program.</summary>
    private static void FillRun(CommandLine line, IpcRequest r)
    {
        if (line.Program is not { Length: > 0 }) throw new CliUsageException("'run' needs -- and the program to run");
        if (!line.Has(WaitOption) && (line.Has(TimeoutOption) || line.Has(FormatOption))) throw new CliUsageException("--timeout and --format need --wait");
        FillSplit(line, r);
        if (!line.Flags.Keys.Any(f => f is "left" or RightOption or "top" or BottomOption or HorizontalOption)) r.Direction = null;
        r.Cwd ??= CallerDirectory();
        r.NewPane = line.Has("new-pane");
        r.Keep = line.Has("keep");
        FillTextFormat(line, r);
        FillTimeout(line, r);
    }

    private static void FillTodo(CommandLine line, IpcRequest r)
    {
        FillSplit(line, r);
        if (!line.Flags.Keys.Any(f => f is "left" or RightOption or "top" or BottomOption or HorizontalOption)) r.Direction = null;
        r.Close = line.Has("close");
        r.Remove = line.Value("remove");
        if (r.Close && r.Remove is not null) throw new CliUsageException("--close and --remove don't go together");
        line.ReadStdin = !r.Close && r.Remove is null;
    }

    private static void FillAsk(CommandLine line, IpcRequest r)
    {
        r.Text = line.Positionals[0];
        r.Title = line.Value(TitleOption);
        r.NewPage = line.Has("new");
        if (r.NewPage && (r.Title is not null || line.Has(TimeoutOption))) throw new CliUsageException("--new takes only a directory");
        FillTimeout(line, r);
    }

    private static void FillWait(CommandLine line, IpcRequest r)
    {
        if (r.PaneId is null) throw new CliUsageException("'wait' needs --pane-id ID (what 'run' printed)");
        r.Text = line.Value("text");
        if (r.Text is not null && r.Text.Trim().Length == 0) throw new CliUsageException("--text: expected some text");
        if (r.Text?.AsSpan().IndexOfAny('\n', '\r') >= 0) throw new CliUsageException("--text: expected text on one line");
        FillTextFormat(line, r);
        FillTimeout(line, r);
    }

    private static void FillTimeout(CommandLine line, IpcRequest r)
    {
        if (line.Value(TimeoutOption) is { } timeout) r.TimeoutMs = TimeoutMs(timeout);
    }

    private static void FillSpawn(CommandLine line, IpcRequest r)
    {
        r.Cwd = CwdFlag(line.Flags);
        r.Argv = line.Program is { Length: > 0 } ? line.Program : null;
        r.NewWindow = line.Has("new-window");
        if (r.NewWindow && r.WindowId is not null) throw new CliUsageException("give only one of --window-id, --new-window");
    }

    private static void FillActivateWindow(CommandLine _, IpcRequest r)
    {
        if (r.WindowId is null) throw new CliUsageException("'activate-window' needs --window-id ID");
    }

    private static void FillSendText(CommandLine line, IpcRequest r)
    {
        r.NoPaste = line.Has("no-paste");
        if (line.Positionals.Count == 1) r.Text = line.Positionals[0];
        else line.ReadStdin = true;
    }

    private static void FillGetText(CommandLine line, IpcRequest r)
    {
        r.StartLine = line.Int("start-line");
        r.EndLine = line.Int("end-line");
        r.Escapes = line.Has("escapes");
    }

    private static void FillDirection(CommandLine line, IpcRequest r) => r.Direction = Direction(line.Positionals[0]);

    private static void FillAdjustSize(CommandLine line, IpcRequest r)
    {
        r.Direction = Direction(line.Positionals[0]);
        r.Amount = line.Int("amount") ?? 1;
        if (r.Amount < 1) throw new CliUsageException("--amount must be at least 1");
    }

    private static void FillZoom(CommandLine line, IpcRequest r)
    {
        string[] modes = ["zoom", "unzoom", "toggle"];
        var given = modes.Where(line.Has).ToList();
        if (given.Count > 1) throw new CliUsageException("give only one of --zoom, --unzoom, --toggle");
        r.Zoom = given.FirstOrDefault() ?? "zoom";
    }

    private static void FillActivateTab(CommandLine line, IpcRequest r)
    {
        r.TabIndex = line.Int("tab-index");
        r.TabRelative = line.Int("tab-relative");
        int ways = (r.TabIndex is null ? 0 : 1) + (r.TabRelative is null ? 0 : 1) + (r.TabId is null ? 0 : 1);
        if (ways != 1) throw new CliUsageException("give exactly one of --tab-index, --tab-relative, --tab-id");
    }

    private static void FillTitle(CommandLine line, IpcRequest r) => r.Title = line.Positionals[0];

    private static void FillTabColor(CommandLine line, IpcRequest r)
    {
        string color = line.Positionals[0];
        if (!Config.TabColors.TryNormalize(color, out _))
            throw new CliUsageException($"'{color}' isn't a tab color (use {string.Join(", ", Config.TabColors.Offered)}, #rrggbb or none)");
        r.Color = color;
    }

    private static void FillSwap(CommandLine line, IpcRequest r)
    {
        r.OtherPaneId = line.Int("with");
        if (r.OtherPaneId is not null && line.Has(PreviousOption)) throw new CliUsageException("give only one of --with, --previous");
        r.Direction = line.Has(PreviousOption) ? "Previous" : "Next";
    }

    private static void FillRotate(CommandLine line, IpcRequest r) =>
        r.Direction = line.Has("counter-clockwise") ? "CounterClockwise" : "Clockwise";

    private static void FillLayout(CommandLine line, IpcRequest r)
    {
        r.Layout = line.Positionals[0].Trim().ToLowerInvariant();
        if (!Layouts.Contains(r.Layout)) throw new CliUsageException($"unknown layout '{line.Positionals[0]}' (one of: {string.Join(", ", Layouts)})");
    }

    private static void FillNewWorktree(CommandLine line, IpcRequest r)
    {
        if (line.Has("tab") && line.Has(SplitOption)) throw new CliUsageException("give only one of --tab, --split");
        if (line.Has("tab")) r.Placement = "tab";
        if (line.Has(SplitOption)) r.Placement = "split";
        r.Agent = line.Value(AgentOption);
        r.Prompt = line.Value("prompt");
        r.AgentArguments = line.Value("agent-args");
        r.Model = line.Value("model");
        r.Effort = line.Value("effort");
        if (r.Agent is null && (r.Prompt ?? r.AgentArguments ?? r.Model ?? r.Effort) is not null)
            throw new CliUsageException("--prompt, --agent-args, --model and --effort need --agent");
        r.Branch = line.Value("branch");
        r.Base = line.Value("base");
        FillReference(line, r);
        r.NoFocus = line.Has("background");
        r.Cwd = CwdFlag(line.Flags) ?? (line.Has(PaneIdOption) ? null : CallerDirectory());
    }

    /// <summary>--issue N or --pr N: one of them, a positive number; a PR brings its own branch and base.</summary>
    private static void FillReference(CommandLine line, IpcRequest r)
    {
        r.Issue = line.Int("issue");
        r.PullRequest = line.Int("pr");
        if (r.Issue is not null && r.PullRequest is not null) throw new CliUsageException("give only one of --issue, --pr");
        if (r.Issue is <= 0 || r.PullRequest is <= 0) throw new CliUsageException("--issue and --pr take an issue or pull request number");
        if (r.PullRequest is not null && (r.Branch ?? r.Base) is not null) throw new CliUsageException("--pr checks out the pull request's branch: leave out --branch and --base");
    }

    /// <summary>Where the command was run; null when that directory is gone (the target pane's is used instead).</summary>
    private static string? CallerDirectory()
    {
        try { return Directory.GetCurrentDirectory(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void FillWaitForState(CommandLine line, IpcRequest r)
    {
        string? text = line.Value(StateOption) ?? (line.Positionals.Count == 1 ? line.Positionals[0] : null);
        if (text is null) throw new CliUsageException($"'wait-for-state' needs --state ({WaitStates.Expected})");
        var states = WaitStates.Parse(text) ?? throw new CliUsageException($"--state: expected {WaitStates.Expected}, got '{text}'");
        r.State = string.Join(',', states);
        FillTimeout(line, r);
    }

    /// <summary>"30" and "30s" are seconds; also "500ms", "5m", "1h".</summary>
    private static long TimeoutMs(string text)
    {
        string t = text.Trim();
        (double unit, string number) = t switch
        {
            _ when t.EndsWith("ms", StringComparison.Ordinal) => (1d, t[..^2]),
            _ when t.EndsWith('s') => (1000d, t[..^1]),
            _ when t.EndsWith('m') => (60_000d, t[..^1]),
            _ when t.EndsWith('h') => (3_600_000d, t[..^1]),
            _ => (1000d, t),
        };
        if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) || value * unit > int.MaxValue)
            throw new CliUsageException($"--timeout: expected a duration such as 30, 30s, 500ms, 5m or 1h, got '{text}'");
        return (long)Math.Ceiling(value * unit);
    }

    /// <summary>Normalises a direction to "Left" / "Right" / "Up" / "Down" (case-insensitive).</summary>
    public static string Direction(string s) => s.ToLowerInvariant() switch
    {
        "left" => "Left",
        "right" => "Right",
        "up" => "Up",
        "down" => "Down",
        _ => throw new CliUsageException($"invalid direction '{s}' (expected Left, Right, Up or Down)"),
    };

    private static string? CwdFlag(Dictionary<string, string?> flags) =>
        flags.GetValueOrDefault("cwd") is { } cwd ? Path.GetFullPath(Config.SettingsLoader.ExpandHome(cwd)) : null;
}
