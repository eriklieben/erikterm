using System.Net.Sockets;
using System.Text;
using ErikTerm.App;
using ErikTerm.App.Agents;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Prompt;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// Whom the prompt's links are for (the pane whose shell asked), what a click on the prompt may type and into what, the
/// sockets a prompt asks, and the files of <c>.git</c> that are read line by line.
/// </summary>
public class PromptLinkKeyTests
{
    private static Settings Plain() =>
        new() { Prompt = new PromptSettings { Preset = PromptPreset.Plain, Names = ["path"], NerdGlyphs = false, BlankLine = false } };

    private static IpcRequest Ask(string cwd, int fromPid, bool redraw = false) => new()
    {
        Command = "prompt",
        FromPid = fromPid,
        ShellPrompt = new PromptQuery
        {
            Shell = "zsh", Cwd = cwd, Raw = true, Redraw = redraw, Width = 80, Path = "/usr/bin", Facts = new PromptFacts { User = "u", Erikterm = true },
        },
    };

    /// <summary>Process 100 runs in pane 1, process 200 in pane 2, any other in none.</summary>
    private static PromptService.PaneKey? Panes(int pid) => pid switch
    {
        100 => new(1, PromptActions.KeyFor(1)),
        200 => new(2, PromptActions.KeyFor(2)),
        _ => null,
    };

    [Test]
    public async Task Each_pane_has_a_key_of_its_own_and_a_link_is_honoured_only_with_its_panes_key()
    {
        // Arrange
        var action = PromptAction.Type("git status", "tip");

        // Act
        string one = PromptActions.KeyFor(1), again = PromptActions.KeyFor(1), two = PromptActions.KeyFor(2);
        string link = PromptActions.Uri(one, action);

        // Assert
        await Assert.That(one).IsEqualTo(again);
        await Assert.That(one).IsNotEqualTo(two);
        await Assert.That(one.Length).IsEqualTo(24);
        await Assert.That(one.All(char.IsAsciiHexDigitLower)).IsTrue();
        await Assert.That(PromptActions.Parse(link, one)).IsEqualTo(action);
        await Assert.That(PromptActions.Parse(link, two)).IsNull();
    }

    [Test]
    public async Task A_prompt_carries_links_only_for_a_caller_that_runs_in_a_pane_and_then_that_panes()
    {
        // Arrange: the request says "my terminal is erikterm" each time; who asks is what the connection says
        using var tmp = new PromptTempDir();
        var service = new PromptService(Plain, paneKey: Panes);

        // Act
        string inPane = service.Prompt(Ask(tmp.Path, fromPid: 100)).RawOutput!;
        string otherPane = service.Prompt(Ask(tmp.Path, fromPid: 200)).RawOutput!;
        string outside = service.Prompt(Ask(tmp.Path, fromPid: 300)).RawOutput!;
        string unknown = service.Prompt(Ask(tmp.Path, fromPid: 0)).RawOutput!;

        // Assert
        await Assert.That(inPane).Contains(PromptActions.Scheme + PromptActions.KeyFor(1) + "?");
        await Assert.That(inPane).DoesNotContain(PromptActions.KeyFor(2));
        await Assert.That(otherPane).Contains(PromptActions.Scheme + PromptActions.KeyFor(2) + "?");
        await Assert.That(otherPane).DoesNotContain(PromptActions.KeyFor(1));
        await Assert.That(outside).DoesNotContain(PromptActions.Scheme);
        await Assert.That(unknown).DoesNotContain(PromptActions.Scheme);
        await Assert.That(outside.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Without_a_way_to_tell_the_callers_pane_no_prompt_has_links()
    {
        // Arrange: the prompt service outside erikterm
        using var tmp = new PromptTempDir();
        var service = new PromptService(Plain);

        // Act
        string prompt = service.Prompt(Ask(tmp.Path, fromPid: 100)).RawOutput!;

        // Assert
        await Assert.That(prompt).DoesNotContain(PromptActions.Scheme);
    }

    [Test]
    public async Task An_answer_kept_for_one_pane_is_not_sent_to_another_caller()
    {
        // Arrange: the same request three times, so the answer for the first is there to be reused
        using var tmp = new PromptTempDir();
        var service = new PromptService(Plain, paneKey: Panes);

        // Act
        string first = service.Prompt(Ask(tmp.Path, fromPid: 100, redraw: true)).RawOutput!;
        string sameAgain = service.Prompt(Ask(tmp.Path, fromPid: 100, redraw: true)).RawOutput!;
        string otherPane = service.Prompt(Ask(tmp.Path, fromPid: 200, redraw: true)).RawOutput!;
        string outside = service.Prompt(Ask(tmp.Path, fromPid: 300, redraw: true)).RawOutput!;

        // Assert
        await Assert.That(sameAgain).IsEqualTo(first);
        await Assert.That(first).Contains(PromptActions.KeyFor(1));
        await Assert.That(otherPane).Contains(PromptActions.KeyFor(2)).And.DoesNotContain(PromptActions.KeyFor(1));
        await Assert.That(outside).DoesNotContain(PromptActions.Scheme);
    }

    [Test]
    public async Task The_caller_is_looked_up_only_for_a_prompt_that_would_carry_links()
    {
        // Arrange: a shell whose terminal isn't erikterm (inside tmux, say), and one with the prompt's actions turned off
        using var tmp = new PromptTempDir();
        int asked = 0;
        PromptService.PaneKey? Counting(int pid)
        {
            asked++;
            return Panes(pid);
        }
        var off = Plain();
        off = new Settings { Prompt = off.Prompt with { Actions = false } };
        var elsewhere = Ask(tmp.Path, fromPid: 100);
        elsewhere.ShellPrompt!.Facts = new PromptFacts { User = "u", Erikterm = false };

        // Act
        string notErikterm = new PromptService(Plain, paneKey: Counting).Prompt(elsewhere).RawOutput!;
        string actionsOff = new PromptService(() => off, paneKey: Counting).Prompt(Ask(tmp.Path, fromPid: 100)).RawOutput!;
        int before = asked;
        new PromptService(Plain, paneKey: Counting).Prompt(Ask(tmp.Path, fromPid: 100));

        // Assert
        await Assert.That(before).IsEqualTo(0);
        await Assert.That(asked).IsEqualTo(1);
        await Assert.That(notErikterm).DoesNotContain(PromptActions.Scheme);
        await Assert.That(actionsOff).DoesNotContain(PromptActions.Scheme);
    }

    [Test]
    public async Task A_process_without_a_number_runs_in_no_pane()
    {
        // Arrange
        int looked = 0;
        Pane? Find(Func<Pane, bool> match)
        {
            looked++;
            return null;
        }

        // Act
        var none = LivePanes.OfProcess(0, Find);
        var negative = LivePanes.OfProcess(-1, Find);

        // Assert
        await Assert.That(none).IsNull();
        await Assert.That(negative).IsNull();
        await Assert.That(looked).IsEqualTo(0);
    }
}

/// <summary>The panes as a prompt's caller is looked up in them, with real processes.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[NotInParallel(Isolation.Processes)]
public class PromptCallerPaneTests
{
    [Test]
    public async Task A_process_of_a_pane_is_found_in_it_until_the_pane_is_gone_and_this_process_is_in_none()
    {
        // Arrange
        var pane = TestPanes.Spawn();
        int inPane = pane.Pty.ProcessId;

        // Act
        var found = LivePanes.OfProcess(inPane);
        var self = LivePanes.OfProcess(Environment.ProcessId);
        pane.Dispose();
        var after = LivePanes.OfProcess(inPane);

        // Assert
        await Assert.That(ReferenceEquals(found, pane)).IsTrue();
        await Assert.That(self).IsNull();
        await Assert.That(after).IsNull();
    }

    [Test]
    public async Task A_pane_whose_program_ended_is_nobodys_pane()
    {
        // Arrange: the pane is held after its program ended; the system may give its number to another process
        using var pane = TestPanes.Spawn();
        int inPane = pane.Pty.ProcessId;
        var before = LivePanes.OfProcess(inPane);

        // Act
        pane.Exited = true;
        var after = LivePanes.OfProcess(inPane);

        // Assert
        await Assert.That(ReferenceEquals(before, pane)).IsTrue();
        await Assert.That(after).IsNull();
    }
}

/// <summary>What a click on the prompt may type, and into what.</summary>
public class PromptClickLimitTests
{
    private const string A = "\e]133;A\e\\", B = "\e]133;B\e\\";

    private static Terminal Feed(Terminal t, string text)
    {
        t.Feed(Encoding.UTF8.GetBytes(text));
        return t;
    }

    [Test]
    [Arguments("zsh", true)]
    [Arguments("-bash", true)]        // a login shell
    [Arguments("/usr/bin/fish", true)]
    [Arguments("pwsh.exe", true)]
    [Arguments("ssh", false)]         // the keys would go to the other computer
    [Arguments("python3", false)]
    [Arguments("less", false)]
    [Arguments("sudo", false)]        // asking for a password
    public async Task Only_a_shell_in_front_is_typed_into(string front, bool expected)
    {
        // Arrange
        // Act
        bool shell = ShellInFront.IsShell(front, () => 7, paneProcess: 7);

        // Assert
        await Assert.That(shell).IsEqualTo(expected);
    }

    [Test]
    [Arguments(7, 7, true)]     // the pane's own program is in front
    [Arguments(9, 7, false)]    // something it started is
    [Arguments(-1, 7, true)]    // the system doesn't say: the pane's own program is assumed, as before
    [Arguments(0, 7, true)]
    public async Task Where_the_front_program_has_no_name_the_panes_own_program_counts_as_the_shell(int frontGroup, int paneProcess, bool expected)
    {
        // Arrange
        // Act
        bool shell = ShellInFront.IsShell(null, () => frontGroup, paneProcess);

        // Assert
        await Assert.That(shell).IsEqualTo(expected);
    }

    [Test]
    public async Task One_click_types_no_more_keys_than_its_limit()
    {
        // Arrange: a command line that wraps over many rows of a wide pane, the cursor at its end
        const int Columns = 200;
        var atLimit = Feed(new Terminal(Columns, 30), A + B + new string('x', PromptClick.MaxKeys));
        var past = Feed(new Terminal(Columns, 30), A + B + new string('x', PromptClick.MaxKeys + 1));
        var farPast = Feed(new Terminal(Columns, 30), A + B + new string('x', Columns * 17 - 1));

        // Act: a click on the line's first character
        string? allowed = PromptClick.Keys(atLimit, 0, 0);
        string? refused = PromptClick.Keys(past, 0, 0);
        string? refusedFar = PromptClick.Keys(farPast, 0, 0);
        string? near = PromptClick.Keys(farPast, farPast.CursorX - 3, farPast.CursorY);

        // Assert: within the limit the keys, past it nothing at all (not a part of the way)
        await Assert.That(allowed).IsEqualTo(string.Concat(Enumerable.Repeat("\e[D", PromptClick.MaxKeys)));
        await Assert.That(refused).IsNull();
        await Assert.That(refusedFar).IsNull();
        await Assert.That(near).IsEqualTo("\e[D\e[D\e[D");
    }
}

/// <summary>A click on a part of the prompt, in a window: whose links count, and what a folder's click needs.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[NotInParallel(Isolation.Processes)]
public class PromptFolderClickTests
{
    private const string A = "\e]133;A\e\\", B = "\e]133;B\e\\";

    private static WindowLinks New(FakeFeatureWindow window)
    {
        var jobs = new BackgroundJobs(() => { });
        var tracks = new PaneTracks();
        var gate = new Lock();
        var launches = new WindowLaunches(window, window, null!);
        var editor = new WindowEditor(window, jobs, tracks, new WindowGit(window, jobs, tracks, launches), new WindowGitHub(window, jobs, tracks, launches, gate), launches, gate);
        return new WindowLinks(window, window, new QuickSelect(), editor, new WindowPrompts(window, window, window, gate), gate);
    }

    /// <summary>A part of an earlier prompt at the top left of the pane, then an empty prompt as its marks say.</summary>
    private static void Show(Pane pane, string uri) =>
        pane.Term.Feed(Encoding.UTF8.GetBytes($"\e]8;;{uri}\e\\part\e]8;;\e\\ rest\r\n" + A + "> " + B));

    [Test]
    public async Task A_folders_click_types_nothing_while_a_program_that_is_no_shell_is_in_front()
    {
        // Arrange: the pane's program is sleep (TestPanes: sh, which becomes sleep at once), and what it printed says
        // "an empty prompt"
        using var tmp = new PromptTempDir();
        using var window = new FakeFeatureWindow();
        var links = New(window);
        var pane = window.Focused;
        bool sleeping = await Eventually.True(() => pane.Pty.ForegroundProcessName == "sleep");
        Show(pane, PromptActions.Uri(PromptActions.KeyFor(pane.Id), PromptAction.Cd(tmp.Path, "the folder")));
        bool looksEmpty = PromptClick.NothingTyped(pane.Term);

        // Act
        bool handled = links.PromptActionAt(pane, 1, 1);

        // Assert: the click is taken, says why, and neither the line nor its Enter goes to the program
        await Assert.That(sleeping).IsTrue();
        await Assert.That(looksEmpty).IsTrue();
        await Assert.That(handled).IsTrue();
        await Assert.That(window.Pastes.Count).IsEqualTo(0);
        await Assert.That(window.Inputs.Count).IsEqualTo(0);
        await Assert.That(window.Toasts.Select(t => t.Title)).Contains("Not while a program is running");
    }

    [Test]
    public async Task A_link_drawn_for_another_pane_is_not_a_prompt_part_here()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var links = New(window);
        var pane = window.Focused;
        Show(pane, PromptActions.Uri(PromptActions.KeyFor(pane.Id + 1000), PromptAction.Type("git status", "tip")));

        // Act
        bool handled = links.PromptActionAt(pane, 1, 1);

        // Assert
        await Assert.That(handled).IsFalse();
        await Assert.That(window.Pastes.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_link_drawn_for_this_pane_types_its_command_without_running_it()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var links = New(window);
        var pane = window.Focused;
        Show(pane, PromptActions.Uri(PromptActions.KeyFor(pane.Id), PromptAction.Type("git status", "tip")));

        // Act
        bool handled = links.PromptActionAt(pane, 1, 1);

        // Assert
        await Assert.That(handled).IsTrue();
        await Assert.That(window.Pastes.Select(x => x.Text)).IsEquivalentTo((string[])["git status"]);
        await Assert.That(window.Inputs.Count).IsEqualTo(0);
    }
}

/// <summary>The sockets a prompt asks: this user's own, in a folder that is this user's alone.</summary>
[RunOn(OS.Linux | OS.MacOs)]
[NotInParallel(Isolation.Sockets)]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public class PromptSocketCheckTests
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = ShortTemp.Path("et-psock-");

        public Folder() => Directory.CreateDirectory(Path, Private);

        public string Sub(string name, UnixFileMode mode)
        {
            string dir = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(dir);
            File.SetUnixFileMode(dir, mode);
            return dir;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private static Socket Listen(string path)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        return listener;
    }

    private static readonly PromptQuery Query = new() { Shell = "zsh", Cwd = "/", Width = 80 };

    [Test]
    public async Task A_socket_of_ours_in_a_folder_of_ours_alone_is_asked()
    {
        // Arrange
        using var root = new Folder();
        string socket = Path.Combine(root.Sub("run", Private), "a.sock");
        using var listener = Listen(socket);

        // Act
        bool own = PromptCli.IsOwnSocket(socket);

        // Assert
        await Assert.That(own).IsTrue();
    }

    [Test]
    public async Task A_socket_in_a_folder_others_can_enter_is_not_asked()
    {
        // Arrange
        using var root = new Folder();
        string socket = Path.Combine(root.Sub("open", Private | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute), "a.sock");
        using var listener = Listen(socket);

        // Act
        bool own = PromptCli.IsOwnSocket(socket);
        string? answer = PromptCli.Ask(socket, Query, ownOnly: true);

        // Assert
        await Assert.That(own).IsFalse();
        await Assert.That(answer).IsNull();
    }

    [Test]
    public async Task A_link_to_a_socket_and_a_socket_behind_a_linked_folder_are_not_asked()
    {
        // Arrange
        using var root = new Folder();
        string run = root.Sub("run", Private);
        string socket = Path.Combine(run, "a.sock");
        using var listener = Listen(socket);
        string link = Path.Combine(run, "link.sock");
        File.CreateSymbolicLink(link, socket);
        string linkedFolder = Path.Combine(root.Path, "linked");
        Directory.CreateSymbolicLink(linkedFolder, run);

        // Act
        bool throughLink = PromptCli.IsOwnSocket(link);
        bool throughFolder = PromptCli.IsOwnSocket(Path.Combine(linkedFolder, "a.sock"));
        bool plainFile = PromptCli.IsOwnSocket(Path.Combine(run, "missing.sock"));

        // Assert
        await Assert.That(throughLink).IsFalse();
        await Assert.That(throughFolder).IsFalse();
        await Assert.That(plainFile).IsFalse();
    }
}

/// <summary>The hooks' own tests of a socket, as text: every shell asks the same question before it uses one.</summary>
public class PromptHookSocketTests
{
    [Test]
    public async Task The_zsh_hook_checks_each_socket_and_its_folder_before_asking_it()
    {
        // Arrange
        // Act
        string script = PromptInit.Script(PromptShell.Zsh, "/usr/bin/erikterm", "/run/user/1000/erikterm/prompt-1.sock");

        // Assert: both sockets through the one check, which looks at the socket itself and at its folder
        await Assert.That(script).Contains("if __erikterm_prompt_sock_ok \"$ERIKTERM_SOCKET\"; then");
        await Assert.That(script).Contains("elif __erikterm_prompt_sock_ok \"$__erikterm_prompt_service\"; then");
        await Assert.That(script).Contains("[[ -n $1 && ! -L $1 && -S $1 && -O $1 ]] || return 1");
        await Assert.That(script).Contains("[[ ! -L $dir && -d $dir && -O $dir ]] || return 1");
        await Assert.That(script).Contains("(N/f:go-rwx:)");
        await Assert.That(script).DoesNotContain("-S $ERIKTERM_SOCKET");
    }

    [Test]
    [Arguments("bash", "__erikterm_prompt_inside", "-S $ERIKTERM_SOCKET")]
    [Arguments("fish", "__erikterm_prompt_inside", "test -S \"$ERIKTERM_SOCKET\"")]
    [Arguments("pwsh", "__ErikTermPromptSockOk $env:ERIKTERM_SOCKET", "[IO.File]::Exists($env:ERIKTERM_SOCKET)")]
    public async Task The_other_hooks_no_longer_take_any_file_at_the_sockets_path_for_erikterm(string shell, string check, string before)
    {
        // Arrange
        // Act
        string script = PromptInit.Script(PromptInput.ParseShell(shell), "/usr/bin/erikterm", "/run/user/1000/erikterm/prompt-1.sock");

        // Assert
        await Assert.That(script).Contains(check);
        await Assert.That(script).DoesNotContain(before);
    }

    [Test]
    public async Task The_PowerShell_hook_asks_who_owns_the_socket_and_its_folder_and_refuses_a_link()
    {
        // Arrange
        // Act
        string script = PromptInit.Script(PromptShell.Pwsh, "/usr/bin/erikterm", "/run/user/1000/erikterm/prompt-1.sock");

        // Assert
        await Assert.That(script).Contains("if ($null -ne [IO.FileInfo]::new($path).LinkTarget) { return $false }");
        await Assert.That(script).Contains("$s.User -cne $me");
        await Assert.That(script).Contains("$d.User -cne $me");
        await Assert.That(script).Contains(".EndsWith('------')");
        await Assert.That(script).Contains("elseif (__ErikTermPromptSockOk $global:__ErikTermPromptService)");
    }
}

/// <summary>Files of <c>.git</c> that are read line by line: within limits, whatever the repository holds.</summary>
public class GitLinesTests
{
    [Test]
    public async Task Lines_come_as_they_are_written_with_either_line_end_and_without_a_last_one()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string file = tmp.File("lines", "one\ntwo\r\n\nfour ü\nlast");

        // Act
        string[] lines = GitLines.Read(file).ToArray();

        // Assert
        await Assert.That(lines).IsEquivalentTo((string[])["one", "two", "", "four ü", "last"]);
    }

    [Test]
    public async Task A_file_longer_than_the_buffer_reads_the_same_as_the_systems_own_reader()
    {
        // Arrange: lines of every length up to 300, some 200 KB in all
        using var tmp = new PromptTempDir();
        var text = new StringBuilder();
        for (int i = 0; i < 1400; i++) text.Append((char)('a' + i % 26), i % 300).Append(i).Append('\n');
        string file = tmp.File("packed", text.ToString());

        // Act
        string[] lines = GitLines.Read(file).ToArray();

        // Assert
        await Assert.That(lines.SequenceEqual(File.ReadAllLines(file))).IsTrue();
        await Assert.That(lines.Length).IsEqualTo(1400);
    }

    [Test]
    public async Task Reading_stops_at_a_line_longer_than_the_limit()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string file = tmp.File("long", "ok\n" + new string('x', 101) + "\nafter\n");
        string exact = tmp.File("exact", "ok\n" + new string('x', 100) + "\nafter\n");
        string noEnd = tmp.File("no-end", "ok\n" + new string('x', 200_000));

        // Act
        string[] lines = GitLines.Read(file, maxLineBytes: 100).ToArray();
        string[] atLimit = GitLines.Read(exact, maxLineBytes: 100).ToArray();
        string[] endless = GitLines.Read(noEnd).ToArray();

        // Assert
        await Assert.That(lines).IsEquivalentTo((string[])["ok"]);
        await Assert.That(atLimit.Length).IsEqualTo(3);
        await Assert.That(endless).IsEquivalentTo((string[])["ok"]);
    }

    [Test]
    public async Task A_file_over_the_size_limit_a_folder_and_a_missing_file_give_no_lines()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string big = tmp.File("big", "one\ntwo\nthree\n");
        string folder = tmp.Sub("folder");

        // Act
        string[] overLimit = GitLines.Read(big, maxBytes: 8).ToArray();
        string[] within = GitLines.Read(big, maxBytes: 14).ToArray();
        string[] ofFolder = GitLines.Read(folder).ToArray();
        string[] missing = GitLines.Read(Path.Combine(tmp.Path, "none")).ToArray();

        // Assert
        await Assert.That(overLimit.Length).IsEqualTo(0);
        await Assert.That(within.Length).IsEqualTo(3);
        await Assert.That(ofFolder.Length).IsEqualTo(0);
        await Assert.That(missing.Length).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task A_link_to_something_that_never_ends_gives_no_lines()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string link = Path.Combine(tmp.Path, "packed-refs");
        File.CreateSymbolicLink(link, "/dev/zero");

        // Act
        string[] lines = GitLines.Read(link).ToArray();

        // Assert
        await Assert.That(lines.Length).IsEqualTo(0);
    }

    [Test]
    public async Task The_default_branch_is_not_looked_for_past_an_endless_line_of_packed_refs()
    {
        // Arrange: no ref file for origin's main; packed-refs names it, in one repository after a line no git writes
        using var tmp = new PromptTempDir();
        const string Sha = "0123456789abcdef0123456789abcdef01234567";
        string plain = tmp.Sub("plain"), odd = tmp.Sub("odd");
        File.WriteAllText(Path.Combine(plain, "packed-refs"), $"# pack-refs with: peeled fully-peeled sorted\n{Sha} refs/remotes/origin/main\n");
        File.WriteAllText(Path.Combine(odd, "packed-refs"), new string('0', GitLines.MaxLineBytes + 1) + $"\n{Sha} refs/remotes/origin/main\n");

        // Act
        string? found = GitFacts.DefaultBranch(plain);
        string? notRead = GitFacts.DefaultBranch(odd);

        // Assert
        await Assert.That(found).IsEqualTo("main");
        await Assert.That(notRead).IsNull();
    }

    [Test]
    public async Task The_stash_is_counted_from_its_log_within_the_same_limits()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string plain = tmp.Sub("plain"), odd = tmp.Sub("odd");
        tmp.File(Path.Combine("plain", "logs", "refs", "stash"), "a b WIP on main\nb c WIP on main\n");
        tmp.File(Path.Combine("odd", "logs", "refs", "stash"), "a b WIP on main\n" + new string('x', GitLines.MaxLineBytes + 1) + "\nb c WIP\n");

        // Act
        int two = PromptGit.StashFromReflog(plain);
        int upToTheOddLine = PromptGit.StashFromReflog(odd);
        int none = PromptGit.StashFromReflog(tmp.Sub("empty"));

        // Assert
        await Assert.That(two).IsEqualTo(2);
        await Assert.That(upToTheOddLine).IsEqualTo(1);
        await Assert.That(none).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task A_worktrees_git_file_that_is_a_link_to_something_endless_is_no_repository()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string work = tmp.Sub("work");
        File.CreateSymbolicLink(Path.Combine(work, ".git"), "/dev/zero");
        string linked = tmp.Sub("linked");
        string main = tmp.Sub("main", ".git", "worktrees", "linked");
        File.WriteAllText(Path.Combine(linked, ".git"), "gitdir: " + main + "\n");

        // Act
        string? endless = PastSessionFiles.RepoKey(work);
        string? real = PastSessionFiles.RepoKey(linked);

        // Assert: the real worktree still leads to its main repository's .git
        await Assert.That(endless).IsNull();
        await Assert.That(real).IsEqualTo(Path.Combine(tmp.Path, "main", ".git"));
    }
}
