using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App.Cli;
using ErikTerm.App.Integrations;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// Shell integration over <c>erikterm ssh</c>: when it is asked for, when ssh is left alone, and real bash, zsh and fish
/// logins. Nothing connects anywhere: "ssh" is a script that runs the remote command as sshd would (the user's shell
/// with -c, a clean environment) in a temporary HOME.
/// </summary>
[NotInParallel(nameof(SshShellIntegrationTests))]
public class SshShellIntegrationTests
{
    private const string PlainConfig = "user me\nhostname example.org\nport 22\nrequesttty auto\nsessiontype default\nstdinnull no\nforkafterauthentication no\n";

    private static Func<string, string?> InsideErikterm => name => name == "TERM_PROGRAM" ? "erikterm" : null;

    private static SshCommand.Plan Plan(string[] args, string? resolved = PlainConfig, bool on = true,
        SshCommand.InstallResult install = SshCommand.InstallResult.Installed, Func<string, string?>? env = null)
    {
        string dir = Directory.CreateTempSubdirectory("et-sshi-").FullName;
        try { return SshCommand.Prepare(args, "/bin/ssh", env ?? InsideErikterm, Path.Combine(dir, "cache"), (_, _) => install, _ => resolved, on); }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---- Asking for it --------------------------------------------------------------------------------

    [Test]
    public async Task TheSettingIsOffByDefault()
    {
        // Act
        var settings = SettingsLoader.Parse("").Settings;

        // Assert
        await Assert.That(settings.SshShellIntegration).IsFalse();
    }

    [Test]
    [Arguments("ssh_shell_integration = true", true)]
    [Arguments("ssh_shell_integration = false", false)]
    [Arguments("shell_integration = \"auto\"", false)]
    [Arguments("ssh_shell_integration = [", false)]
    public async Task TheSettingIsReadFromTheConfigFile(string toml, bool expected)
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("et-sshi-").FullName, file = Path.Combine(dir, "erikterm.toml");
        File.WriteAllText(file, toml);

        // Act
        bool on = SshShellIntegration.SettingOn(file);

        // Assert
        await Assert.That(on).IsEqualTo(expected);
        Directory.Delete(dir, recursive: true);
    }

    [Test]
    [Arguments("host", null, "host")]
    [Arguments("--shell-integration host", true, "host")]
    [Arguments("--no-shell-integration -p 22 host", false, "-p 22 host")]
    [Arguments("--shell-integration --no-shell-integration host", false, "host")]
    [Arguments("host --shell-integration", null, "host --shell-integration")] // the remote command's
    public async Task TheFlagsComeBeforeSshsOptions(string line, bool? wanted, string rest)
    {
        // Act
        var (flag, args) = SshShellIntegration.TakeFlags(line.Split(' '));

        // Assert
        await Assert.That(flag).IsEqualTo(wanted);
        await Assert.That(string.Join(' ', args)).IsEqualTo(rest);
    }

    // ---- When ssh is left alone -------------------------------------------------------------------------

    [Test]
    public async Task APlainLoginGetsATtyAndTheCommand()
    {
        // Act
        var plan = Plan(["-p", "2222", "host", "-v"]);

        // Assert
        await Assert.That(plan.Argv[..^1]).IsEquivalentTo(new[] { "/bin/ssh", "-t", "-p", "2222", "host", "-v" }, CollectionOrdering.Matching);
        await Assert.That(plan.Argv[^1]).IsEqualTo(SshShellIntegration.RemoteCommand());
        await Assert.That(plan.Term).IsEqualTo("xterm-erikterm");
    }

    [Test]
    [Arguments("host ls")]
    [Arguments("host -- ls")]
    [Arguments("-N host")]
    [Arguments("-vN host")]
    [Arguments("host -N")]
    [Arguments("-T host")]
    [Arguments("-W target:22 host")]
    [Arguments("-s host sftp")]
    [Arguments("-fNL 80:a:80 host")]
    [Arguments("-n host")]
    [Arguments("-O exit host")]
    [Arguments("-G host")]
    public async Task AnyOtherUseStaysUntouched(string line)
    {
        // Arrange
        string[] args = line.Split(' ');

        // Act
        var plan = Plan(args);

        // Assert
        await Assert.That(plan.Argv).IsEquivalentTo((string[])["/bin/ssh", .. args], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnOptionsValueIsNotAnOption()
    {
        // Act
        var plan = Plan(["-l", "-N", "-oUser=TWN", "host"]);

        // Assert
        await Assert.That(plan.Argv[1]).IsEqualTo("-t");
    }

    [Test]
    [Arguments("remotecommand tmux attach")]
    [Arguments("requesttty false")]
    [Arguments("sessiontype none")]
    [Arguments("sessiontype subsystem")]
    [Arguments("stdinnull yes")]
    [Arguments("forkafterauthentication yes")]
    public async Task AnSshConfigThatWantsSomethingElseWins(string line)
    {
        // Act
        var plan = Plan(["host"], "user me\r\nhostname h\r\n" + line + "\r\n");

        // Assert
        await Assert.That(plan.Argv).IsEquivalentTo(new[] { "/bin/ssh", "host" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task WithoutSshsConfigurationItIsPlainSsh()
    {
        // Act
        var plan = Plan(["host"], resolved: null);

        // Assert
        await Assert.That(plan.Argv).IsEquivalentTo(new[] { "/bin/ssh", "host" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARemoteThatDidntRunTheInstallGetsPlainSsh()
    {
        // Act
        var plan = Plan(["host"], install: SshCommand.InstallResult.Failed);

        // Assert
        await Assert.That(plan.Argv).IsEquivalentTo(new[] { "/bin/ssh", "host" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task OffOrOutsideEriktermItIsPlainSsh()
    {
        // Act
        var off = Plan(["host"], on: false);
        var outside = Plan(["host"], env: _ => null);

        // Assert
        await Assert.That(off.Argv).IsEquivalentTo(new[] { "/bin/ssh", "host" }, CollectionOrdering.Matching);
        await Assert.That(outside.Argv).IsEquivalentTo(new[] { "/bin/ssh", "host" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task AKnownHostTakesNoSecondConnection()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("et-sshi-").FullName, cache = Path.Combine(dir, "cache");
        int installs = 0;
        SshCommand.InstallResult Install(IReadOnlyList<string> _, string __) { installs++; return SshCommand.InstallResult.Installed; }
        SshCommand.Prepare(["host"], "/bin/ssh", InsideErikterm, cache, Install, _ => PlainConfig);

        // Act
        var plan = SshCommand.Prepare(["host"], "/bin/ssh", InsideErikterm, cache, Install, _ => PlainConfig, shellIntegration: true);

        // Assert
        await Assert.That(installs).IsEqualTo(1);
        await Assert.That(plan.Argv[1]).IsEqualTo("-t");
        Directory.Delete(dir, recursive: true);
    }

    // ---- The remote command ------------------------------------------------------------------------------

    [Test]
    public async Task EveryLoginShellReadsTheCommandTheSame()
    {
        // Arrange: ' ends the quoting, fish reads \\ inside it, csh reads ! and a line's end
        string script = SshShellIntegration.LaunchScript;

        // Act
        string command = SshShellIntegration.RemoteCommand()!;

        // Assert
        foreach (string special in new[] { "'", "\\\\", "!", "\n", "\r" }) await Assert.That(script).DoesNotContain(special);
        await Assert.That(command).StartsWith("sh -c '" + script + "' erikterm-ssh ");
        await Assert.That(Regex.IsMatch(command[(command.LastIndexOf('\'') + 1)..], "^ erikterm-ssh( [A-Za-z0-9+/=]+){6}$")).IsTrue();
        await Assert.That(command.Length).IsLessThan(30_000); // well under any system's limit for one argument
    }

    [Test]
    public async Task ThePanesKeyIsNotInIt()
    {
        // Act
        string command = SshShellIntegration.RemoteCommand()!;

        // Assert
        await Assert.That(command).DoesNotContain(ShellIntegration.MarkKeyVariable);
        await Assert.That(SshCommand.SshEnvironment(new Dictionary<string, string> { [ShellIntegration.MarkKeyVariable] = "k" }, null).Count).IsEqualTo(0);
    }

    // ---- Real shells ----------------------------------------------------------------------------------------

    /// <summary>A pretend remote: a HOME and a TMPDIR of its own, and an "ssh" that runs the last argument there.</summary>
    private sealed class Remote : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("et-sshi-").FullName;
        private readonly StringBuilder _output = new();
        private Pty.Pty? _pty;

        public string Home => Path.Combine(_dir, "home");
        public string Tmp => Path.Combine(_dir, "tmp");
        public string Shell { get; }
        public string PathVariable { get; init; } = "/usr/local/bin:/usr/bin:/bin";

        public Remote(string shell)
        {
            string? found = shell[0] == '/' ? shell : new[] { "/usr/bin/", "/bin/", "/usr/local/bin/" }.Select(d => d + shell).FirstOrDefault(File.Exists);
            if (found is null) Skip.Test($"{shell} is not installed");
            Shell = found!;
            Directory.CreateDirectory(Home);
            Directory.CreateDirectory(Tmp);
        }

        public void Write(string file, string text) => File.WriteAllText(Path.Combine(Home, file), text);

        public string Program(string name, string body)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }

        public void Login(Func<string, string>? change = null)
        {
            // WEZTERM_SHELL_SKIP_ALL: another terminal's script in this machine's /etc/profile.d marks prompts in every bash.
            string ssh = Program("ssh", $"for last; do :; done\numask 027\nexec env -i HOME='{Home}' TMPDIR='{Tmp}' SHELL='{Shell}' PATH='{PathVariable}' "
                + $"USER=test LANG=C.UTF-8 WEZTERM_SHELL_SKIP_ALL=1 TERM=\"$TERM\" '{Shell}' -c \"$last\"");
            var argv = SshShellIntegration.Argv(ssh, ["host"])!;
            if (change is not null) argv[^1] = change(argv[^1]);
            _pty = PtyLeaks.Track(() => ErikTerm.Pty.Pty.Spawn(new ErikTerm.Pty.PtyOptions
            {
                Program = ssh, Arguments = [.. argv], WorkingDirectory = Home, Columns = 200, Rows = 40,
                Environment = new Dictionary<string, string> { ["PATH"] = "/usr/bin:/bin", ["TERM"] = "xterm-256color" },
            }));
            new Thread(ReadLoop) { IsBackground = true }.Start();
        }

        private void ReadLoop()
        {
            var buffer = new byte[8192];
            try
            {
                for (int n; (n = _pty!.Read(buffer)) > 0;)
                    lock (_output) _output.Append(Encoding.UTF8.GetString(buffer, 0, n));
            }
            catch (IOException) { /* the shell is gone */ }
        }

        public string Output { get { lock (_output) return _output.ToString(); } }

        /// <summary>Waits for a text; when it never comes, the test fails with what the login printed and which programs hang.</summary>
        public async Task<bool> See(string text)
        {
            if (await Until(() => Output.Contains(text, StringComparison.Ordinal))) return true;
            throw new TimeoutException($"never saw {Shown(text)}\nprinted: {Shown(Output)}\nrunning:\n{Programs()}");
        }

        private static string Shown(string text) => text.Replace("\e", "\\e", StringComparison.Ordinal);

        /// <summary>The login's programs, by the terminal's session: their state, how long they run and the start of their command line.</summary>
        private string Programs()
        {
            using var ps = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ps", ["-A", "-o", "pid=,ppid=,pgid=,stat=,etime=,command="]) { RedirectStandardOutput = true })!;
            var lines = ps.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
            ps.WaitForExit();
            var ours = new HashSet<string> { _pty!.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            string[] Fields(string line) => line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            for (int before = 0; before != ours.Count;)
            {
                before = ours.Count;
                foreach (var f in lines.Select(Fields).Where(f => ours.Contains(f[1]) || ours.Contains(f[2]))) ours.Add(f[0]);
            }
            return string.Join('\n', lines.Where(l => ours.Contains(Fields(l)[0])).Select(l => l.Length > 160 ? l[..160] + "…" : l));
        }

        public static async Task<bool> Until(Func<bool> condition)
        {
            for (int waited = 0; waited < 20_000; waited += 25)
            {
                if (condition()) return true;
                await Task.Delay(25);
            }
            return false;
        }

        public void Type(string line) => _pty!.Write(Encoding.UTF8.GetBytes(line + "\r"));

        public async Task<int> Exit()
        {
            Type("exit 0");
            return await Task.Run(() => _pty!.WaitForExit());
        }

        public string[] Leftovers => Directory.GetFileSystemEntries(Tmp);

        public void Dispose()
        {
            _pty?.Dispose();
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* a shell still writing its history */ }
        }
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    [Arguments("bash")]
    [Arguments("zsh")]
    [Arguments("fish")]
    public async Task ALoginMarksCommandsAndLeavesNothingBehind(string shell)
    {
        // Arrange
        using var remote = new Remote(shell);

        // Act
        remote.Login();
        await Assert.That(await remote.See("\e]133;A")).IsTrue();
        bool cleaned = await Remote.Until(() => remote.Leftovers.Length == 0);
        remote.Type("sh -c \"exit 3\"");
        bool status = await remote.See("\e]133;D;3");
        int code = await remote.Exit();

        // Assert
        await Assert.That(cleaned).IsTrue();
        await Assert.That(status).IsTrue();
        await Assert.That(remote.Output).Contains("\e]133;C");
        await Assert.That(code).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    [Arguments("bash")]
    [Arguments("zsh")]
    public async Task ATerminalTakesNoCommandLineOrDirectoryFromIt(string shell)
    {
        // Arrange: a pane whose own shell has a key, and is in a folder of this machine
        const string key = "0123456789abcdef0123456789abcdef";
        using var remote = new Remote(shell);
        var terminal = new ErikTerm.Core.Terminal(200, 40);
        terminal.TrustShellKey(key);
        terminal.Feed(Encoding.UTF8.GetBytes($"\e]7;file:///local/folder;key={key}\e\\"));

        // Act
        remote.Login();
        await Assert.That(await remote.See("\e]133;A")).IsTrue();
        remote.Type("cd / && echo one");
        await Assert.That(await remote.See("\e]133;D;0")).IsTrue();
        await remote.Exit();
        terminal.Feed(Encoding.UTF8.GetBytes(remote.Output));

        // Assert
        await Assert.That(remote.Output).DoesNotContain("key=");
        await Assert.That(remote.Output).DoesNotContain("\e]7;");
        await Assert.That(terminal.CommandsFinished).IsGreaterThan(0);
        await Assert.That(terminal.LastFinishedCommand.CommandLine).IsNull();
        await Assert.That(terminal.CommandText(terminal.LastFinishedCommand)).IsEqualTo("cd / && echo one");
        await Assert.That(terminal.WorkingDirectoryUri).IsEqualTo("file:///local/folder");
        await Assert.That(terminal.WorkingDirectoryFromShell).IsTrue();
    }

    private const string Report = "echo \"N=[$0] L=[$SHLVL] E=[${ENV-}${ZDOTDIR-}${ERIKTERM_INJECT_ONCE-}${ERIKTERM_ORIG_ENV-}${ERIKTERM_ORIG_ZDOTDIR-}] U=[$(umask)] END\"";

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    [Arguments("bash", ".bash_profile", false)]
    [Arguments("bash", ".bash_profile", true)]
    [Arguments("zsh", ".zlogin", false)]
    [Arguments("zsh", ".zlogin", true)]
    public async Task ItIsTheLoginShellSshdWouldStart(string shell, string loginFile, bool shWithoutExecA)
    {
        // Arrange: the login file runs, before it the folder with the scripts is gone, and the environment is the user's
        using var remote = new Remote(shell);
        remote.Write(loginFile, $"echo \"LOGIN tmp=[$(ls '{remote.Tmp}')]\"\n");

        // Act
        remote.Login(shWithoutExecA ? c => c.Replace("(exec -a x true)", "(exit 1)", StringComparison.Ordinal) : null);
        await Assert.That(await remote.See("\e]133;A")).IsTrue();
        remote.Type(Report);
        bool reported = await remote.See("] END\r");
        await remote.Exit();

        // Assert
        await Assert.That(reported).IsTrue();
        await Assert.That(remote.Output).Contains("LOGIN tmp=[]");
        string umask = shell == "zsh" ? "027" : "0027"; // the "remote"'s own (Remote.Login), not the one the scripts were written with
        await Assert.That(remote.Output).Contains($"N=[-{shell}] L=[1] E=[] U=[{umask}] END");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task AZdotdirFromTheUsersZshenvWorksAsUsual()
    {
        // Arrange
        using var remote = new Remote("zsh");
        Directory.CreateDirectory(Path.Combine(remote.Home, "dot"));
        remote.Write(".zshenv", "export ZDOTDIR=$HOME/dot\nnot_exported=yes\n");
        remote.Write("dot/.zshrc", "echo \"RC env=[$not_exported]\"\n");

        // Act
        remote.Login();
        bool marked = await remote.See("\e]133;A");
        await remote.Exit();

        // Assert
        await Assert.That(marked).IsTrue();
        await Assert.That(remote.Output).Contains("RC env=[yes]");
    }

    // ---- Falling back ------------------------------------------------------------------------------------------

    /// <summary>A PATH with the usual tools except <paramref name="missing"/>.</summary>
    private static string PathWithout(string dir, params string[] missing)
    {
        string bin = Path.Combine(dir, "bin");
        Directory.CreateDirectory(bin);
        foreach (string tool in new[] { "sh", "bash", "env", "true", "cat", "grep", "mktemp", "mkdir", "rm", "sleep", "base64", "gzip", "ls" })
            if (!missing.Contains(tool)) File.CreateSymbolicLink(Path.Combine(bin, tool), File.Exists("/usr/bin/" + tool) ? "/usr/bin/" + tool : "/bin/" + tool);
        return bin;
    }

    [Test]
    [RunOn(OS.Linux)]
    [Arguments("mktemp")]
    [Arguments("gzip")]
    [Arguments("base64")]
    public async Task WithoutAToolItIsAPlainLoginShell(string missing)
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("et-sshi-").FullName;
        using var remote = new Remote("bash") { PathVariable = PathWithout(dir, missing) };
        remote.Write(".bash_profile", "echo LOGIN; PS1='READY> '\n");

        // Act
        remote.Login();
        bool ready = await remote.See("READY> ");
        remote.Type(Report);
        bool reported = await remote.See("] END\r");
        int code = await remote.Exit();

        // Assert
        await Assert.That(ready && reported).IsTrue();
        await Assert.That(remote.Output).Contains("N=[-bash] L=[1] E=[]");
        await Assert.That(remote.Output).DoesNotContain("\e]133;");
        await Assert.That(remote.Leftovers.Length).IsEqualTo(0);
        await Assert.That(code).IsEqualTo(0);
        Directory.Delete(dir, recursive: true);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task ATemporaryFolderThatCantBeWrittenIsNoProblem()
    {
        // Arrange
        using var remote = new Remote("bash");
        remote.Write(".bash_profile", "PS1='READY> '\n");
        Directory.Delete(remote.Tmp);

        // Act
        remote.Login();
        bool ready = await remote.See("READY> ");
        int code = await remote.Exit();

        // Assert
        await Assert.That(ready).IsTrue();
        await Assert.That(code).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task ADamagedScriptIsNotUsed()
    {
        // Arrange
        using var remote = new Remote("bash");
        remote.Write(".bash_profile", "PS1='READY> '\n");

        // Act: the first blob cut short
        remote.Login(c => Regex.Replace(c, "( erikterm-ssh [A-Za-z0-9+/]{400})[A-Za-z0-9+/=]+", "$1"));
        bool ready = await remote.See("READY> ");
        await remote.Exit();

        // Assert
        await Assert.That(ready).IsTrue();
        await Assert.That(remote.Output).DoesNotContain("\e]133;");
        await Assert.That(remote.Leftovers.Length).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task AnotherShellStartsAsALoginShell()
    {
        // Arrange: a shell erikterm has no script for
        using var remote = new Remote("/bin/sh");
        remote.Write(".profile", "echo LOGIN; PS1='READY> '\n");

        // Act
        remote.Login();
        bool ready = await remote.See("READY> ");
        remote.Type("echo \"N=[$0] END\"");
        bool named = await remote.See("N=[-sh] END");
        await remote.Exit();

        // Assert
        await Assert.That(ready && named).IsTrue();
        await Assert.That(remote.Output).DoesNotContain("\e]133;");
        await Assert.That(remote.Leftovers.Length).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task TheScriptsArePrivateAndRemovedEvenWhenNeverRead()
    {
        // Arrange: "bash" that ignores ENV, as a zsh does whose /etc/zshenv sets ZDOTDIR
        using var remote = new Remote("bash");
        string fake = Path.Combine(remote.Home, "bash");
        File.WriteAllText(fake, "#!/bin/sh\ncase $1 in -c) exec /bin/sh \"$@\";; esac\nls -lR \"$TMPDIR\"; echo LISTED; read -r line\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // Act
        remote.Login(c => "SHELL='" + fake + "'; export SHELL; " + c.Replace("-lt 30", "-lt 1", StringComparison.Ordinal));
        bool started = await remote.See("LISTED");
        bool cleaned = await Remote.Until(() => remote.Leftovers.Length == 0);

        // Assert
        await Assert.That(started && cleaned).IsTrue();
        await Assert.That(Regex.IsMatch(remote.Output, @"drwx------\S* .* erikterm-ssh\.")).IsTrue();
        await Assert.That(Regex.Matches(remote.Output, @"-rw-------\S* .* (erikterm|erikterm-inject)\.bash").Count).IsEqualTo(2);
    }
}
