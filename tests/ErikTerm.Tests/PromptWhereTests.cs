using System.Text.RegularExpressions;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>Where the shell runs (root, a container, a Codespace, ssh), the segments that show it, and the Aspire AppHost.</summary>
public partial class PromptWhereTests
{
    [GeneratedRegex(@"\e\[[0-9;]*m|\e\]2;[^\e]*\e\\")]
    private static partial Regex Escapes();

    private static string Visible(string text) => Escapes().Replace(text, "").Replace("%{", "").Replace("%}", "").Replace("\x01", "").Replace("\x02", "");

    private sealed class NoGit : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => null;
    }

    private static PromptInput Input(string cwd, PromptFacts facts, PromptShell shell = PromptShell.Fish) =>
        new(shell, cwd, 0, null, 0, null, DateTime.Now) { First = true, Facts = facts };

    private static string Left(string answer) => answer.Split(PromptBuilder.RightSeparator)[0];

    // ---- The facts ----------------------------------------------------------------------------------------------------

    [Test]
    public async Task The_facts_come_from_the_environment_and_marker_files()
    {
        // Arrange
        Func<string, string?> env = n => n switch { "SSH_TTY" => "/dev/pts/3", "CODESPACES" => "TRUE", "USER" => "erik", _ => null };
        Func<string, string?> container = n => n == "REMOTE_CONTAINERS" ? "true" : null;

        // Act
        var ssh = PromptFacts.Here(env, _ => false, "/nonexistent/os-release");
        var docker = PromptFacts.Here(_ => null, f => f == "/.dockerenv", "/nonexistent/os-release");
        var podman = PromptFacts.Here(_ => null, f => f == "/run/.containerenv", "/nonexistent/os-release");
        var devcontainer = PromptFacts.Here(container, _ => false, "/nonexistent/os-release");

        // Assert
        await Assert.That((ssh.Ssh, ssh.Codespaces, ssh.Container, ssh.User)).IsEqualTo((true, true, false, "erik"));
        await Assert.That((docker.Container, podman.Container, devcontainer.Container, docker.Ssh)).IsEqualTo((true, true, true, false));
        await Assert.That(docker.User).IsNotNull();
        await Assert.That(docker.Host).IsEqualTo(Environment.MachineName);
    }

    [Test]
    [Arguments("NAME=\"Arch Linux\"\nID=arch\n", "arch")]
    [Arguments("ID=\"Ubuntu\"\nID_LIKE=debian\n", "ubuntu")]
    [Arguments("NAME=x\n", "linux")]
    public async Task The_distribution_is_the_os_release_ID(string content, string expected)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string file = tmp.File("os-release", content);

        // Act
        string id = PromptFacts.LinuxId(file);
        string missing = PromptFacts.LinuxId(Path.Combine(tmp.Path, "none"));

        // Assert
        await Assert.That((id, missing)).IsEqualTo((expected, "linux"));
    }

    [Test]
    [Arguments("arch", "")]
    [Arguments("ubuntu", "")]
    [Arguments("debian", "")]
    [Arguments("fedora", "")]
    [Arguments("windows", "")]
    [Arguments("macos", "")]
    [Arguments("alpine", "")]
    public async Task Each_system_has_its_icon(string os, string icon)
    {
        // Arrange
        string name = os;

        // Act
        string found = PromptFacts.OsIcon(name);

        // Assert
        await Assert.That(found).IsEqualTo(icon);
    }

    // ---- The path's context ---------------------------------------------------------------------------------------------

    [Test]
    [Arguments(true, true, true, true, " ", PromptRender.Red, false)]   // elevated wins, the block keeps its colour
    [Arguments(false, true, true, true, "\U000F03D7 ", PromptRender.Magenta, true)]
    [Arguments(false, false, true, true, " ", PromptRender.Magenta, true)]
    [Arguments(false, false, false, true, " ", PromptRender.Cyan, true)]
    public async Task The_most_important_context_wins(bool elevated, bool container, bool codespaces, bool ssh, string icon, int color, bool colours)
    {
        // Arrange
        var facts = new PromptFacts { Elevated = elevated, Container = container, Codespaces = codespaces, Ssh = ssh };

        // Act
        var where = PromptBuilder.Where(facts);

        // Assert
        await Assert.That(where).IsEqualTo(new PromptBuilder.PathContext(icon, elevated ? "# " : "", color, colours));
    }

    [Test]
    public async Task Without_any_context_there_is_none()
    {
        // Arrange
        var facts = new PromptFacts();

        // Act
        var where = PromptBuilder.Where(facts);

        // Assert
        await Assert.That(where).IsNull();
    }

    [Test]
    public async Task Over_ssh_the_path_block_turns_cyan_with_a_globe_and_context_false_turns_it_off()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new NoGit(), _ => null);
        var on = new PromptSettings { Preset = PromptPreset.Powerline, Names = ["path"] };
        var off = SettingsLoader.Parse("[prompt]\nsegments = [\"path\"]\n[prompt.segment.path]\ncontext = false\n").Settings.Prompt;
        var ssh = new PromptFacts { Ssh = true };

        // Act
        string shown = Left(builder.Prompt(Input(tmp.Path, ssh), on));
        string plain = Left(builder.Prompt(Input(tmp.Path, ssh), on with { Preset = PromptPreset.Plain }));
        string switchedOff = Left(builder.Prompt(Input(tmp.Path, ssh), off));
        string local = Left(builder.Prompt(Input(tmp.Path, new PromptFacts()), on));

        // Assert
        await Assert.That(Visible(shown)).Contains(" " + tmp.Path);
        await Assert.That(shown).Contains("\e[7;36;49m"); // a solid cyan block
        await Assert.That(plain).Contains("36"); // the text in the context's colour
        await Assert.That(Visible(switchedOff)).DoesNotContain("");
        await Assert.That(Visible(local)).DoesNotContain("").And.DoesNotContain("");
        await Assert.That(on.Spec("path").Context).IsTrue();
    }

    [Test]
    public async Task Elevated_shows_a_red_bolt_and_the_block_keeps_its_colour()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new NoGit(), _ => null);
        var settings = new PromptSettings { Preset = PromptPreset.Powerline, Names = ["path"] };
        var root = new PromptFacts { Elevated = true, Ssh = true };

        // Act
        var nerd = builder.Prompt(Input(tmp.Path, root), settings);
        var words = Visible(Left(builder.Prompt(Input(tmp.Path, root), settings with { NerdGlyphs = false })));
        var normal = builder.Prompt(Input(tmp.Path, new PromptFacts()), settings);

        // Assert
        await Assert.That(Visible(Left(nerd))).Contains(" " + tmp.Path);
        await Assert.That(nerd).Contains(";31;").And.DoesNotContain("");
        await Assert.That(words).Contains("# " + tmp.Path);
        // The path is in runs (its last folder stands out): what its first folders are drawn in is the block's own style.
        string parents = tmp.Path[..(tmp.Path.LastIndexOfAny(['/', '\\']) + 1)];
        string StyleBefore(string prompt) => Regex.Match(prompt, @"(\e\[[0-9;]*m) ?" + Regex.Escape(parents)).Groups[1].Value;
        await Assert.That(StyleBefore(normal)).IsNotEmpty();
        await Assert.That(StyleBefore(nerd)).IsEqualTo(StyleBefore(normal)); // the same block style as without the bolt
    }

    // ---- The segments ---------------------------------------------------------------------------------------------------

    [Test]
    public async Task Elevated_session_and_shell_segments_show_where_the_shell_runs()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new NoGit(), _ => null);
        var settings = new PromptSettings { Preset = PromptPreset.Plain, Names = ["elevated", "session", "shell"] };
        var facts = new PromptFacts { Elevated = true, Ssh = true, User = "erik", Host = "build-01", Os = "arch" };
        var windows = new PromptFacts { Elevated = true, Codespaces = true, User = "erik", Os = "windows" };

        // Act
        string all = Visible(Left(builder.Prompt(Input(tmp.Path, facts, PromptShell.Zsh), settings)));
        string words = Visible(Left(builder.Prompt(Input(tmp.Path, facts, PromptShell.Bash), settings with { NerdGlyphs = false })));
        string admin = Visible(Left(builder.Prompt(Input(tmp.Path, windows, PromptShell.Pwsh), settings)));
        string none = Visible(Left(builder.Prompt(Input(tmp.Path, new PromptFacts(), PromptShell.None), settings)));

        // Assert
        await Assert.That(all).StartsWith(" root ·  erik@build-01   zsh");
        await Assert.That(words).StartsWith("root · erik@build-01  arch bash");
        await Assert.That(admin).StartsWith(" admin ·  erik   pwsh");
        await Assert.That(none).DoesNotContain("root").And.DoesNotContain("@");
    }

    // ---- Aspire ---------------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("<Project Sdk=\"Aspire.AppHost.Sdk/9.5.0\"><PropertyGroup><AssemblyName>Shop.Host</AssemblyName></PropertyGroup></Project>", "Shop.Host")]
    [Arguments("<Project><ItemGroup><PackageReference Include=\"Aspire.Hosting.AppHost\" /></ItemGroup></Project>", "Shop.AppHost")]
    [Arguments("<Project><PropertyGroup><AssemblyName>$(Name)</AssemblyName></PropertyGroup><Sdk Name=\"Aspire.AppHost.Sdk\" /></Project>", "Shop.AppHost")]
    [Arguments("<Project Sdk=\"Microsoft.NET.Sdk\" />", null)]
    public async Task An_AppHost_is_a_project_with_the_Aspire_sdk_or_package(string xml, string? expected)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string project = tmp.File(Path.Combine("src", "Shop.AppHost", "Shop.AppHost.csproj"), xml);

        // Act
        string? name = AspireAppHost.AppHostName(project);
        string? found = AspireAppHost.Find(tmp.Path);
        string? missing = AspireAppHost.AppHostName(Path.Combine(tmp.Path, "none.csproj"));

        // Assert
        await Assert.That((name, found, missing)).IsEqualTo((expected, expected, (string?)null));
    }

    [Test]
    public async Task Running_is_looked_up_in_the_background_and_kept_a_few_seconds()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("Shop.AppHost", "Shop.AppHost.csproj"), "<Project Sdk=\"Aspire.AppHost.Sdk/9.5.0\" />");
        tmp.Sub("bin");
        long now = 0;
        int looks = 0;
        bool running = true;
        var app = new AspireAppHost(() => now, _ => { looks++; return running; });

        // Act
        var first = app.In(tmp.Path);
        app.Settle();
        var second = app.In(tmp.Path);
        running = false;
        now = 1000;
        var kept = app.In(tmp.Path);
        now = 5000;
        app.In(tmp.Path);
        app.Settle();
        var later = app.In(tmp.Path);
        var none = app.In(tmp.Sub("empty"));

        // Assert
        await Assert.That((first?.Name, first?.Running, second?.Running, kept?.Running, later?.Running)).IsEqualTo(("Shop.AppHost", (bool?)false, (bool?)true, (bool?)true, (bool?)false));
        await Assert.That(looks).IsEqualTo(2);
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task The_aspire_segment_shows_the_AppHost_and_whether_it_runs()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n");
        tmp.File(Path.Combine("src", "Shop.AppHost", "Shop.AppHost.csproj"), "<Project Sdk=\"Aspire.AppHost.Sdk/9.5.0\" />");
        var app = new AspireAppHost(() => 0, _ => true);
        var builder = new PromptBuilder(new NoGit(), _ => null, aspire: app);
        var settings = new PromptSettings { Preset = PromptPreset.Plain, Names = ["aspire"] };
        builder.Prompt(Input(tmp.Path, new PromptFacts()), settings);
        app.Settle();

        // Act
        string shown = Visible(Left(builder.Prompt(Input(tmp.Path, new PromptFacts()), settings)));
        string words = Visible(Left(builder.Prompt(Input(tmp.Path, new PromptFacts()), settings with { NerdGlyphs = false })));
        string outside = Visible(Left(builder.Prompt(Input(tmp.Sub("src"), new PromptFacts()) with { Cwd = Path.GetTempPath() }, settings)));

        // Assert
        await Assert.That(shown).StartsWith(" Shop.AppHost · running");
        await Assert.That(words).StartsWith("Shop.AppHost · running");
        await Assert.That(outside).DoesNotContain("AppHost");
    }

    // ---- The hook finds the facts ---------------------------------------------------------------------------------------

    [Test]
    [Arguments("Zsh", "\\\"os\\\":\\\"arch\\\"}")]
    [Arguments("Pwsh", "'\",\"os\":\"arch\"}'")]
    public async Task The_hook_finds_the_facts_itself_and_carries_the_system_found_at_init(string shellName, string os)
    {
        // Arrange
        var shell = Enum.Parse<PromptShell>(shellName);

        // Act
        string script = PromptInit.Script(shell, "/usr/bin/erikterm", null, "arch");

        // Assert: the session's facts (ssh, root, user) come from the shell, so the script is the same in every session
        await Assert.That(script).Contains(os).And.Contains("SSH_CONNECTION").And.DoesNotContain("@OS@");
        await Assert.That(PromptInit.ZshDoubleQuoted("a\"$`\\")).IsEqualTo("a\\\"\\$\\`\\\\");
        await Assert.That(PromptInit.JsonString("a\"b")).IsEqualTo("\"a\\\"b\"");
    }
}
