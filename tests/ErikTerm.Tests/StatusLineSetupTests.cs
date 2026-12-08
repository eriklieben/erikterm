using System.Diagnostics;
using System.Text.Json.Nodes;
using ErikTerm.App.Agents;
using ErikTerm.App.Cli;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// Setting up erikterm's status line in the agents' settings (StatusLineSetup, ShellQuote, StatusLineCli) and when it is
/// offered (StatusLineOffers). Every settings file is a made-up fixture in a temporary folder.
/// </summary>
public class StatusLineSetupTests : IDisposable
{
    private const string Erikterm = "erikterm";
    private const string OhMyPosh = "oh-my-posh print primary --config \"/home/me/my theme.omp.json\" --shell uni";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("erikterm-statusline-");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Settings(string? json)
    {
        string path = Path.Combine(_root.FullName, "claude", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (json is not null) File.WriteAllText(path, json);
        return path;
    }

    private static string StatusLine(string command) =>
        "{\n  \"model\": \"opus\",\n  \"statusLine\": {\n    \"type\": \"command\",\n    \"command\": \"" + command.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\",\n    \"padding\": 2\n  },\n  \"theme\": \"dark\"\n}\n";

    private static string? CommandIn(string path) => JsonNode.Parse(File.ReadAllText(path))?["statusLine"]?["command"]?.GetValue<string>();

    // ---- What the settings say --------------------------------------------------------------------

    [Test]
    [Arguments("erikterm cli statusline")]
    [Arguments("/usr/local/bin/erikterm cli statusline")]
    [Arguments("'/home/me/my apps/erikterm' cli statusline --passthrough 'starship prompt'")]
    [Arguments("\"C:\\Program Files\\erikterm\\erikterm.exe\" cli statusline --passthrough \"oh-my-posh print primary\"")]
    [Arguments("erikterm cli --socket /run/user/1000/erikterm/x.sock statusline")]
    [Arguments("/home/me/Apps/erikterm-x86_64.AppImage cli statusline")]
    public async Task A_command_running_eriktermss_status_line_is_ours_in_any_form(string command)
    {
        // Act
        bool ours = StatusLineSetup.IsOurs(command);

        // Assert
        await Assert.That(ours).IsTrue();
    }

    [Test]
    [Arguments("oh-my-posh print primary")]
    [Arguments("~/.claude/statusline.sh")]
    [Arguments("erikterm-statusline.sh")]
    [Arguments("echo erikterm cli")]
    public async Task Other_status_lines_are_not_ours(string command)
    {
        // Act
        bool ours = StatusLineSetup.IsOurs(command);

        // Assert
        await Assert.That(ours).IsFalse();
    }

    [Test]
    [Arguments(null, "NotSetUp")]
    [Arguments("", "NotSetUp")]
    [Arguments("{ \"model\": \"opus\" }", "NotSetUp")]
    [Arguments("{ \"statusLine\": { \"type\": \"command\", \"command\": \"erikterm cli statusline\" } }", "SetUp")]
    [Arguments("{ \"statusLine\": { \"type\": \"command\", \"command\": \"oh-my-posh print primary\" } }", "Other")]
    [Arguments("{ \"statusLine\": \"oh-my-posh\" }", "Unusable")]
    [Arguments("{ \"model\": ", "Unusable")]
    [Arguments("[1, 2]", "Unusable")]
    [Arguments("{ // mine\n \"model\": \"opus\" }", "Unusable")]
    [Arguments("{ \"model\": \"opus\", }", "Unusable")]
    public async Task The_settings_file_says_whether_the_status_line_is_set_up(string? json, string state)
    {
        // Arrange
        string path = Settings(json);

        // Act
        var check = StatusLineSetup.Inspect(StatusLineAgent.Claude, path);

        // Assert
        await Assert.That(check.State).IsEqualTo(Enum.Parse<StatusLineState>(state));
    }

    [Test]
    public async Task Comments_are_named_as_the_reason_a_file_is_left_alone()
    {
        // Arrange
        string path = Settings("{\n  // my settings\n  \"model\": \"opus\"\n}");

        // Act
        var check = StatusLineSetup.Inspect(StatusLineAgent.Copilot, path);

        // Assert
        await Assert.That(check.Problem).Contains("comments");
    }

    [Test]
    public async Task The_settings_files_follow_the_agents_home_variables()
    {
        // Arrange
        string home = Path.Combine(_root.FullName, "home");
        Func<string, string?> env = name => name == "COPILOT_HOME" ? "/elsewhere/copilot" : null;

        // Act
        string claude = StatusLineAgent.Claude.SettingsPath(env, home);
        string copilot = StatusLineAgent.Copilot.SettingsPath(env, home);

        // Assert
        await Assert.That(claude).IsEqualTo(Path.Combine(home, ".claude", "settings.json"));
        await Assert.That(copilot).IsEqualTo(Path.Combine("/elsewhere/copilot", "settings.json"));
    }

    // ---- Setting up and taking out ----------------------------------------------------------------

    [Test]
    public async Task Without_a_status_line_erikterms_is_added_and_other_keys_stay_in_their_place()
    {
        // Arrange
        string path = Settings("{\n  \"model\": \"opus\",\n  \"permissions\": { \"allow\": [\"Bash(ls:*)\"] },\n  \"theme\": \"dark\"\n}\n");

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

        // Assert
        await Assert.That(result.Changed).IsTrue();
        await Assert.That(root.Select(p => p.Key)).IsEquivalentTo(["model", "permissions", "theme", "statusLine"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(root["statusLine"]!["type"]!.GetValue<string>()).IsEqualTo("command");
        await Assert.That(root["statusLine"]!["command"]!.GetValue<string>()).IsEqualTo("erikterm cli statusline");
        await Assert.That(root["permissions"]!["allow"]![0]!.GetValue<string>()).IsEqualTo("Bash(ls:*)");
    }

    [Test]
    public async Task A_missing_file_and_folder_are_made()
    {
        // Arrange
        string path = Path.Combine(_root.FullName, "new", ".copilot", "settings.json");

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Copilot, path, Erikterm, windows: false, uninstall: false, dryRun: false);

        // Assert
        await Assert.That(result.Changed).IsTrue();
        await Assert.That(CommandIn(path)).IsEqualTo("erikterm cli statusline");
        await Assert.That(File.Exists(path + StatusLineSetup.BackupSuffix)).IsFalse(); // nothing to back up
    }

    [Test]
    public async Task Another_status_line_keeps_working_inside_erikterms_and_comes_back_on_uninstall()
    {
        // Arrange
        string original = StatusLine(OhMyPosh);
        string path = Settings(original);

        // Act
        var install = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);
        string? wrapped = CommandIn(path);
        int padding = JsonNode.Parse(File.ReadAllText(path))!["statusLine"]!["padding"]!.GetValue<int>();
        var uninstall = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: true, dryRun: false);

        // Assert
        await Assert.That(install.Message).StartsWith("wrapped your status line");
        await Assert.That(wrapped).IsEqualTo("erikterm cli statusline --passthrough 'oh-my-posh print primary --config \"/home/me/my theme.omp.json\" --shell uni'");
        await Assert.That(padding).IsEqualTo(2); // the statusLine's other keys stay
        await Assert.That(uninstall.Changed).IsTrue();
        await Assert.That(File.ReadAllText(path)).IsEqualTo(original);
        await Assert.That(File.ReadAllText(path + StatusLineSetup.BackupSuffix)).IsEqualTo(original);
    }

    [Test]
    public async Task Uninstall_takes_a_status_line_of_erikterms_own_out_altogether()
    {
        // Arrange
        string path = Settings("{\n  \"model\": \"opus\"\n}\n");
        StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: true, dryRun: false);

        // Assert
        await Assert.That(result.Message).IsEqualTo("removed erikterm's status line");
        await Assert.That(File.ReadAllText(path)).IsEqualTo("{\n  \"model\": \"opus\"\n}\n");
    }

    [Test]
    public async Task Set_up_twice_changes_nothing_the_second_time_and_the_first_backup_stays()
    {
        // Arrange
        string original = StatusLine("oh-my-posh print primary");
        string path = Settings(original);
        StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);
        string once = File.ReadAllText(path);

        // Act
        var again = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);

        // Assert
        await Assert.That(again.Changed).IsFalse();
        await Assert.That(again.Message).IsEqualTo("already runs erikterm's status line");
        await Assert.That(File.ReadAllText(path)).IsEqualTo(once);
        await Assert.That(File.ReadAllText(path + StatusLineSetup.BackupSuffix)).IsEqualTo(original);
    }

    [Test]
    public async Task A_dry_run_says_what_it_would_do_and_writes_nothing()
    {
        // Arrange
        string original = StatusLine("~/.claude/statusline.sh");
        string path = Settings(original);

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: true);

        // Assert
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(result.Message).IsEqualTo("would wrap your status line: erikterm cli statusline --passthrough '~/.claude/statusline.sh'");
        await Assert.That(File.ReadAllText(path)).IsEqualTo(original);
        await Assert.That(File.Exists(path + StatusLineSetup.BackupSuffix)).IsFalse();
    }

    [Test]
    [Arguments("{ \"model\": ")]
    [Arguments("{\n  // mine\n  \"model\": \"opus\"\n}")]
    public async Task A_file_that_isnt_plain_json_is_never_written(string json)
    {
        // Arrange
        string path = Settings(json);

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Copilot, path, Erikterm, windows: false, uninstall: false, dryRun: false);

        // Assert
        await Assert.That(result.Failed).IsTrue();
        await Assert.That(result.Message).StartsWith("left alone: ");
        await Assert.That(File.ReadAllText(path)).IsEqualTo(json);
    }

    [Test]
    public async Task The_files_permissions_and_line_endings_are_kept()
    {
        if (OperatingSystem.IsWindows()) return;

        // Arrange
        string path = Settings("{\r\n  \"model\": \"opus\"\r\n}\r\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        // Act
        StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);

        // Assert
        await Assert.That(File.GetUnixFileMode(path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        await Assert.That(File.ReadAllText(path).Replace("\r\n", "", StringComparison.Ordinal).Contains('\n')).IsFalse();
    }

    [Test]
    public async Task On_windows_the_wrapped_command_is_quoted_for_cmd()
    {
        // Arrange
        string path = Settings(StatusLine("oh-my-posh print primary --config \"C:\\Users\\me\\my theme.json\""));

        // Act
        StatusLineSetup.Apply(StatusLineAgent.Copilot, path, "\"C:\\Program Files\\erikterm\\erikterm.exe\"", windows: true, uninstall: false, dryRun: false);
        string? wrapped = CommandIn(path);

        // Assert
        await Assert.That(wrapped).IsEqualTo("\"C:\\Program Files\\erikterm\\erikterm.exe\" cli statusline --passthrough \"oh-my-posh print primary --config \\\"C:\\Users\\me\\my theme.json\\\"\"");
        await Assert.That(StatusLineSetup.Unwrap(wrapped!, windows: true)).IsEqualTo("oh-my-posh print primary --config \"C:\\Users\\me\\my theme.json\"");
    }

    // ---- Quoting ----------------------------------------------------------------------------------

    public static IEnumerable<string> Commands() =>
    [
        "oh-my-posh print primary",
        OhMyPosh,
        "it's \"quoted\" & piped | more > out.txt",
        "C:\\tools\\status.cmd \"C:\\dir with space\\\\\"",
        "printf '%s' \"$HOME\" `date` \\back\\slash",
        "trailing backslash\\",
        "a^b <c>",
    ];

    [Test]
    [MethodDataSource(nameof(Commands))]
    public async Task A_quoted_command_reads_back_the_same_on_both_shells(string command)
    {
        // Act
        string? sh = ShellQuote.FirstWord(ShellQuote.Quote(command, windows: false) + " more", windows: false);
        string? cmd = ShellQuote.FirstWord(ShellQuote.Quote(command, windows: true) + " more", windows: true);

        // Assert
        await Assert.That(sh).IsEqualTo(command);
        await Assert.That(cmd).IsEqualTo(command);
    }

    [Test]
    [MethodDataSource(nameof(Commands))]
    public async Task Sh_passes_the_quoted_command_on_as_one_word(string command)
    {
        if (OperatingSystem.IsWindows()) return;

        // Arrange: the way the agents run the status line, and the way erikterm runs --passthrough
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("printf '%s' " + ShellQuote.Quote(command, windows: false));

        // Act
        using var p = Process.Start(psi)!;
        string output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();

        // Assert
        await Assert.That(output).IsEqualTo(command);
    }

    [Test]
    public async Task Cmds_special_characters_outside_its_quotes_get_a_caret()
    {
        // Act
        string quoted = ShellQuote.Quote("a & b \"x|y\"", windows: true);

        // Assert: cmd sees a & b inside quotes, and x|y outside them (the \" ends its quoting)
        await Assert.That(quoted).IsEqualTo("\"a & b \\\"x^|y\\\"\"");
    }

    // ---- erikterm's own command -------------------------------------------------------------------

    [Test]
    public async Task Erikterm_is_named_by_its_name_when_path_finds_this_program()
    {
        if (OperatingSystem.IsWindows()) return;

        // Arrange
        string bin = Directory.CreateDirectory(Path.Combine(_root.FullName, "bin")).FullName;
        string self = Path.Combine(_root.FullName, "app", "erikterm");
        Directory.CreateDirectory(Path.GetDirectoryName(self)!);
        File.WriteAllText(self, "");
        File.CreateSymbolicLink(Path.Combine(bin, "erikterm"), self);
        Func<string, string?> env = name => name == "PATH" ? "/nowhere:" + bin : null;

        // Act
        string onPath = StatusLineSetup.ErikTermCommand(env, self, windows: false);
        string elsewhere = StatusLineSetup.ErikTermCommand(_ => null, self, windows: false);

        // Assert
        await Assert.That(onPath).IsEqualTo("erikterm");
        await Assert.That(elsewhere).IsEqualTo(self);
    }

    [Test]
    public async Task A_path_with_spaces_is_quoted_and_an_appimage_names_its_own_file()
    {
        // Act
        string spaces = StatusLineSetup.ErikTermCommand(_ => null, "/opt/my apps/erikterm", windows: false);
        string windows = StatusLineSetup.ErikTermCommand(_ => null, "C:\\Program Files\\erikterm\\erikterm.exe", windows: true);
        string image = StatusLineSetup.ErikTermCommand(n => n == "APPIMAGE" ? "/home/me/Apps/erikterm.AppImage" : null, "/tmp/.mount_erikXYZ/usr/bin/erikterm", windows: false);

        // Assert
        await Assert.That(spaces).IsEqualTo("'/opt/my apps/erikterm'");
        await Assert.That(windows).IsEqualTo("\"C:\\Program Files\\erikterm\\erikterm.exe\"");
        await Assert.That(image).IsEqualTo("/home/me/Apps/erikterm.AppImage");
    }

    // ---- erikterm cli install-statusline ------------------------------------------------------------

    [Test]
    public async Task The_cli_sets_up_both_agents_without_a_running_erikterm()
    {
        // Arrange
        string home = _root.FullName;
        Directory.CreateDirectory(Path.Combine(home, ".copilot"));
        File.WriteAllText(Path.Combine(home, ".copilot", "settings.json"), StatusLine("oh-my-posh print primary"));
        Func<string, string?> env = name => name is "HOME" or "USERPROFILE" ? home : null;
        var stdout = new StringWriter();
        char sep = Path.DirectorySeparatorChar;

        // Act
        int exit = CliMain.Run(["install-statusline"], TextReader.Null, stdout, new StringWriter(), env);

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(stdout.ToString()).Contains($"Claude Code (~{sep}.claude{sep}settings.json): added erikterm's status line: ");
        await Assert.That(stdout.ToString()).Contains($"Copilot CLI (~{sep}.copilot{sep}settings.json): wrapped your status line: ");
        await Assert.That(CommandIn(Path.Combine(home, ".claude", "settings.json"))).EndsWith(" cli statusline");
    }

    [Test]
    public async Task The_cli_finds_home_in_HOME_and_on_windows_in_USERPROFILE()
    {
        // Arrange
        Func<string, string?> env = name => name switch { "HOME" => "/home/me", "USERPROFILE" => @"C:\Users\me", _ => null };

        // Act
        string unix = StatusLineCli.Home(env, windows: false);
        string windows = StatusLineCli.Home(env, windows: true);

        // Assert
        await Assert.That(unix).IsEqualTo("/home/me");
        await Assert.That(windows).IsEqualTo(@"C:\Users\me");
    }

    [Test]
    public async Task The_cli_fails_when_a_file_cant_be_changed_and_checks_its_agent_flag()
    {
        // Arrange
        string home = _root.FullName;
        Directory.CreateDirectory(Path.Combine(home, ".claude"));
        File.WriteAllText(Path.Combine(home, ".claude", "settings.json"), "{ not json");
        Func<string, string?> env = name => name is "HOME" or "USERPROFILE" ? home : null;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        // Act
        int broken = CliMain.Run(["install-statusline", "--agent", "claude", "--dry-run"], TextReader.Null, stdout, new StringWriter(), env);
        int unknown = CliMain.Run(["install-statusline", "--agent", "codex"], TextReader.Null, new StringWriter(), stderr, env);

        // Assert
        await Assert.That(broken).IsEqualTo(1);
        await Assert.That(stdout.ToString()).Contains("left alone: it isn't valid JSON");
        await Assert.That(stdout.ToString()).DoesNotContain("Copilot CLI");
        await Assert.That(unknown).IsEqualTo(1);
        await Assert.That(stderr.ToString()).Contains("--agent: expected claude, copilot or all");
    }

    [Test]
    public async Task A_settings_file_over_a_megabyte_is_left_alone()
    {
        // Arrange
        string path = Settings("{\"pad\": \"" + new string('x', 1 << 20) + "\"}");

        // Act
        var check = StatusLineSetup.Inspect(StatusLineAgent.Claude, path);
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);

        // Assert
        await Assert.That(check.State).IsEqualTo(StatusLineState.Unusable);
        await Assert.That(check.Problem).IsEqualTo("it is larger than 1 MB");
        await Assert.That(result.Failed).IsTrue();
        await Assert.That(result.Message).IsEqualTo("left alone: it is larger than 1 MB");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // Unix permissions
    public async Task A_settings_file_that_cant_be_read_is_left_alone()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // Unix permissions, which root ignores

        // Arrange
        string path = Settings(StatusLine("my-prompt print"));
        File.SetUnixFileMode(path, UnixFileMode.None);

        // Act
        var check = StatusLineSetup.Inspect(StatusLineAgent.Claude, path);
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        // Assert
        await Assert.That(check.State).IsEqualTo(StatusLineState.Unusable);
        await Assert.That(check.Problem).StartsWith("it can't be read (");
        await Assert.That(result.Failed).IsTrue();
        await Assert.That(result.Message).StartsWith("left alone: it can't be read (");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // Unix permissions
    public async Task A_settings_file_in_a_folder_that_cant_be_written_says_so()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // Unix permissions, which root ignores

        // Arrange
        string original = StatusLine("my-prompt print");
        string path = Settings(original);
        string folder = Path.GetDirectoryName(path)!;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: false, dryRun: false);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // Assert
        await Assert.That(result.Failed).IsTrue();
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(result.Message).StartsWith("couldn't write it: ");
        await Assert.That(File.ReadAllText(path)).IsEqualTo(original);
    }

    [Test]
    [Arguments(null, "has no status line of erikterm's")]
    [Arguments("my-prompt print", "has no status line of erikterm's (its own is left alone)")]
    public async Task Uninstall_without_erikterms_status_line_changes_nothing(string? command, string expected)
    {
        // Arrange
        string original = command is null ? "{\n  \"model\": \"opus\"\n}\n" : StatusLine(command);
        string path = Settings(original);

        // Act
        var result = StatusLineSetup.Apply(StatusLineAgent.Claude, path, Erikterm, windows: false, uninstall: true, dryRun: false);

        // Assert
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(result.Message).IsEqualTo(expected);
        await Assert.That(File.ReadAllText(path)).IsEqualTo(original);
    }

    [Test]
    public async Task A_status_line_without_a_type_gets_one_when_erikterms_goes_in()
    {
        // Arrange
        var root = JsonNode.Parse("{\"statusLine\": {\"command\": \"my-prompt\", \"padding\": 1}}")!.AsObject();
        var check = new StatusLineCheck(StatusLineAgent.Claude, "/x/settings.json", StatusLineState.Other, "my-prompt");

        // Act
        string? updated = StatusLineSetup.Change(root, check, Erikterm, windows: false, uninstall: false, out string? command);

        // Assert
        var line = JsonNode.Parse(updated!)!["statusLine"]!;
        await Assert.That(command).IsEqualTo("erikterm cli statusline --passthrough 'my-prompt'");
        await Assert.That(line["type"]!.GetValue<string>()).IsEqualTo("command");
        await Assert.That(line["padding"]!.GetValue<int>()).IsEqualTo(1);
    }

    [Test]
    [Arguments("erikterm cli statusline", null)]
    [Arguments("erikterm cli statusline --passthrough=my-prompt", "my-prompt")]
    [Arguments("erikterm cli statusline --passthrough ''", null)]
    [Arguments("my-prompt print", null)]
    public async Task Only_erikterms_status_line_with_a_passthrough_unwraps(string command, string? expected)
    {
        // Act
        string? theirs = StatusLineSetup.Unwrap(command, windows: false);

        // Assert
        await Assert.That(theirs).IsEqualTo(expected);
    }

    [Test]
    [Arguments("\"a \\\"b\\\" $c\\x\" rest", "a \"b\" $c\\x")]
    [Arguments("\"unclosed and on", "unclosed and on")]
    [Arguments("a\\ b c", "a b")]
    [Arguments("end\\", "end\\")]
    [Arguments("'it''s' more", "its")]
    [Arguments("'open", "open")]
    public async Task Sh_reads_double_quotes_backslashes_and_single_quotes_as_it_would(string text, string expected)
    {
        // Act
        string? word = ShellQuote.FirstWord(text, windows: false);

        // Assert
        await Assert.That(word).IsEqualTo(expected);
    }

    [Test]
    [Arguments("a^&b rest", "a&b")]
    [Arguments("\"a^&b\" rest", "a^&b")]
    [Arguments("end^", "end^")]
    [Arguments("\"C:\\dir\\\\\" more", "C:\\dir\\")]
    [Arguments("a\\\\\\\"b", "a\\\"b")]
    [Arguments("trailing\\\\", "trailing\\\\")]
    [Arguments("", null)]
    public async Task Cmd_reads_carets_quotes_and_backslashes_as_it_would(string text, string? expected)
    {
        // Act
        string? word = ShellQuote.FirstWord(text, windows: true);

        // Assert
        await Assert.That(word).IsEqualTo(expected);
    }

    [Test]
    public async Task Without_a_home_variable_the_cli_uses_the_users_profile_folder()
    {
        // Act
        string home = StatusLineCli.Home(_ => "", windows: false);

        // Assert
        await Assert.That(home).IsEqualTo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    [Test]
    [Arguments("claude", "claude-code")]
    [Arguments("copilot", "copilot-cli")]
    [Arguments(null, "claude-code,copilot-cli")]
    [Arguments("all", "claude-code,copilot-cli")]
    public async Task The_agent_flag_picks_one_agent_or_both(string? which, string expected)
    {
        // Act
        string ids = string.Join(',', StatusLineCli.Agents(which).Select(a => a.Id));

        // Assert
        await Assert.That(ids).IsEqualTo(expected);
    }

    [Test]
    public async Task Without_its_own_path_erikterm_is_named_by_its_name()
    {
        // Act
        string command = StatusLineSetup.ErikTermCommand(_ => null, null, windows: false);

        // Assert
        await Assert.That(command).IsEqualTo("erikterm");
    }

    // ---- The offer --------------------------------------------------------------------------------

    private static StatusLineCheck Check(string state) =>
        new(StatusLineAgent.Claude, "/home/me/.claude/settings.json", Enum.Parse<StatusLineState>(state), state == "Other" ? "oh-my-posh" : null);

    [Test]
    public async Task An_agent_is_checked_once_and_offered_once_not_while_it_waits()
    {
        // Arrange
        var offers = new StatusLineOffers(() => [], _ => { });
        string id = StatusLineAgent.Claude.Id;

        // Act
        bool first = offers.ShouldCheck(id, enabled: true);
        bool second = offers.ShouldCheck(id, enabled: true);
        var beforeChecked = offers.ShouldAsk(id, AgentState.Idle, enabled: true);
        offers.Checked(id, Check("NotSetUp"));
        var waiting = offers.ShouldAsk(id, AgentState.Waiting, enabled: true);
        var asked = offers.ShouldAsk(id, AgentState.Working, enabled: true);
        var again = offers.ShouldAsk(id, AgentState.Idle, enabled: true);

        // Assert
        await Assert.That(first).IsTrue();
        await Assert.That(second).IsFalse();
        await Assert.That(beforeChecked).IsNull();
        await Assert.That(waiting).IsNull();
        await Assert.That(asked).IsNotNull();
        await Assert.That(again).IsNull(); // Not Now holds for the rest of the run
    }

    [Test]
    [Arguments("SetUp")]
    [Arguments("Unusable")]
    public async Task Nothing_is_offered_when_there_is_nothing_to_set_up(string state)
    {
        // Arrange
        var offers = new StatusLineOffers(() => [], _ => { });
        string id = StatusLineAgent.Claude.Id;
        offers.ShouldCheck(id, enabled: true);
        offers.Checked(id, Check(state));

        // Act
        var asked = offers.ShouldAsk(id, AgentState.Idle, enabled: true);

        // Assert
        await Assert.That(asked).IsNull();
    }

    [Test]
    public async Task Offers_off_unknown_agents_and_declined_ones_are_never_checked()
    {
        // Arrange
        var offers = new StatusLineOffers(() => [StatusLineAgent.Copilot.Id], _ => { });

        // Act
        bool off = offers.ShouldCheck(StatusLineAgent.Claude.Id, enabled: false);
        bool codex = offers.ShouldCheck("codex", enabled: true);
        bool declined = offers.ShouldCheck(StatusLineAgent.Copilot.Id, enabled: true);

        // Assert
        await Assert.That(off).IsFalse();
        await Assert.That(codex).IsFalse();
        await Assert.That(declined).IsFalse();
    }

    [Test]
    public async Task Dont_ask_again_is_saved_and_set_up_reads_the_settings_again()
    {
        // Arrange
        var saved = new List<string>();
        var offers = new StatusLineOffers(() => [], saved.Add);
        string claude = StatusLineAgent.Claude.Id, copilot = StatusLineAgent.Copilot.Id;
        offers.ShouldCheck(claude, enabled: true);
        offers.ShouldCheck(copilot, enabled: true);

        // Act
        offers.Decline(copilot);
        offers.Forget(claude);
        bool recheck = offers.ShouldCheck(claude, enabled: true);

        // Assert
        await Assert.That(saved).IsEquivalentTo([copilot]);
        await Assert.That(offers.IsDeclined(copilot)).IsTrue();
        await Assert.That(recheck).IsTrue();
    }

    [Test]
    public async Task The_offer_says_which_file_changes_and_that_your_own_keeps_working()
    {
        // Act
        string none = WindowStatusLines.OfferDetail(Check("NotSetUp"));
        string other = WindowStatusLines.OfferDetail(Check("Other"));

        // Assert
        await Assert.That(none).IsEqualTo("erikterm adds its status line to /home/me/.claude/settings.json");
        await Assert.That(other).EndsWith("(your current one keeps working)");
    }
}
