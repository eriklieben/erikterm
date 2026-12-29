using System.Text.RegularExpressions;
using ErikTerm.App.Agents;
using ErikTerm.App.Cli;

namespace ErikTerm.Tests;

/// <summary>
/// Installing erikterm's skill for coding agents (SkillSetup, SkillCli), always in a temporary home folder, and the guide it
/// points to: every command and option the guide names has to exist in CliParser.
/// </summary>
public partial class SkillSetupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("erikterm-skill-");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Home => _root.FullName;
    private string ClaudeFile => Path.Combine(Home, ".claude", "skills", "erikterm", "SKILL.md");
    private string CodexFile => Path.Combine(Home, ".agents", "skills", "erikterm", "SKILL.md");

    private string? Env(string name) => name is "HOME" or "USERPROFILE" ? Home : null;

    private (int Exit, string Output) Run(string? answer, params string[] args) => RunWith(Env, answer, args);

    private static (int Exit, string Output) RunWith(Func<string, string?> env, string? answer, params string[] args)
    {
        var stdout = new StringWriter();
        TextReader stdin = answer is null ? TextReader.Null : new StringReader(answer + "\n");
        int exit = CliMain.Run(args, stdin, stdout, stdout, env);
        return (exit, stdout.ToString());
    }

    private static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // ---- Preview and the question -------------------------------------------------------------------

    [Test]
    public async Task A_dry_run_shows_the_file_and_both_places_and_writes_nothing()
    {
        // Act
        var (exit, output) = Run(null, "install-skill", "--dry-run");

        // Assert
        char sep = Path.DirectorySeparatorChar;
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains($"Claude Code (~{sep}.claude{sep}skills{sep}erikterm{sep}SKILL.md): would add erikterm's skill");
        await Assert.That(output).Contains($"Codex, Copilot CLI, Gemini CLI, Droid (~{sep}.agents{sep}skills{sep}erikterm{sep}SKILL.md): would add erikterm's skill");
        await Assert.That(output).Contains("    name: erikterm");
        await Assert.That(output).DoesNotContain("[y/N]");
        await Assert.That(_root.EnumerateFileSystemInfos()).IsEmpty();
    }

    [Test]
    [Arguments("n")]
    [Arguments("")]
    [Arguments(null)]
    public async Task Without_a_yes_nothing_is_written(string? answer)
    {
        // Act
        var (exit, output) = Run(answer, "install-skill");

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains("Write it? [y/N] ");
        await Assert.That(output).Contains("Nothing changed");
        await Assert.That(output.Contains("--yes", StringComparison.Ordinal)).IsEqualTo(answer is null);
        await Assert.That(_root.EnumerateFileSystemInfos()).IsEmpty();
    }

    // ---- Installing ---------------------------------------------------------------------------------

    [Test]
    public async Task After_a_yes_both_agents_have_the_skill()
    {
        // Act
        var (exit, output) = Run("y", "install-skill");

        // Assert
        string text = File.ReadAllText(ClaudeFile);
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("): added erikterm's skill");
        await Assert.That(text).StartsWith("---\nname: erikterm\ndescription: ");
        await Assert.That(text).Contains(" cli skill\n");
        await Assert.That(File.ReadAllText(CodexFile)).IsEqualTo(text);
        await Assert.That(Directory.GetFiles(Path.GetDirectoryName(ClaudeFile)!)).Count().IsEqualTo(1);
    }

    [Test]
    public async Task One_agent_can_be_named_and_yes_skips_the_question()
    {
        // Act
        var (exit, output) = Run(null, "install-skill", "--agent", "codex", "--yes");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).DoesNotContain("[y/N]");
        await Assert.That(File.Exists(CodexFile)).IsTrue();
        await Assert.That(File.Exists(ClaudeFile)).IsFalse();
    }

    [Test]
    public async Task Claude_config_dir_moves_claudes_skill_and_codex_home_moves_nothing()
    {
        // Arrange
        string work = Path.Combine(Home, "claude-work");
        string? Moved(string name) => name switch
        {
            "CLAUDE_CONFIG_DIR" => work,
            "CODEX_HOME" => Path.Combine(Home, "codex-work"),
            _ => Env(name),
        };

        // Act
        var (exit, _) = RunWith(Moved, null, "install-skill", "--yes");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(File.Exists(Path.Combine(work, "skills", "erikterm", "SKILL.md"))).IsTrue();
        await Assert.That(File.Exists(CodexFile)).IsTrue();
        await Assert.That(File.Exists(ClaudeFile)).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(Home, "codex-work"))).IsFalse();
    }

    [Test]
    public async Task Installed_already_there_is_nothing_to_ask()
    {
        // Arrange
        Run(null, "install-skill", "--yes");
        var written = File.GetLastWriteTimeUtc(ClaudeFile);

        // Act
        var (exit, output) = Run(null, "install-skill");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("already has erikterm's skill");
        await Assert.That(output).DoesNotContain("[y/N]");
        await Assert.That(File.GetLastWriteTimeUtc(ClaudeFile)).IsEqualTo(written);
    }

    [Test]
    public async Task The_untouched_skill_of_another_version_is_updated()
    {
        // Arrange
        WriteFile(ClaudeFile, SkillSetup.Sign("---\nname: erikterm\n---\nAn older text.\n", revision: 0));

        // Act
        var (exit, output) = Run("yes", "install-skill", "--agent", "claude");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("would update erikterm's skill");
        await Assert.That(output).Contains("): updated erikterm's skill");
        await Assert.That(File.ReadAllText(ClaudeFile)).DoesNotContain("An older text.");
    }

    // ---- What isn't erikterm's to change ------------------------------------------------------------

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_skill_the_user_changed_is_neither_replaced_nor_removed(bool uninstall)
    {
        // Arrange
        Run(null, "install-skill", "--yes");
        string changed = File.ReadAllText(ClaudeFile).Replace("# erikterm", "# erikterm, my way", StringComparison.Ordinal);
        File.WriteAllText(ClaudeFile, changed);
        string[] args = uninstall ? ["install-skill", "--yes", "--uninstall"] : ["install-skill", "--yes"];

        // Act
        var (exit, output) = Run(null, args);

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains("left alone: it was changed since erikterm wrote it");
        await Assert.That(File.ReadAllText(ClaudeFile)).IsEqualTo(changed);
        await Assert.That(File.Exists(CodexFile)).IsEqualTo(!uninstall); // the other agent's goes ahead
    }

    [Test]
    public async Task Another_skill_of_the_same_name_is_left_alone()
    {
        // Arrange
        WriteFile(ClaudeFile, "my own notes\n");

        // Act
        var (exit, output) = Run(null, "install-skill", "--agent", "claude", "--yes");

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains("left alone: it isn't erikterm's");
        await Assert.That(File.ReadAllText(ClaudeFile)).IsEqualTo("my own notes\n");
    }

    [Test, ExcludeOn(OS.Windows)] // making a link there needs a privilege
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_link_in_the_skills_place_is_not_written_through(bool linkedFile)
    {
        // Arrange
        string elsewhere = Path.Combine(Home, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        string folder = Path.GetDirectoryName(ClaudeFile)!;
        Directory.CreateDirectory(linkedFile ? folder : Path.GetDirectoryName(folder)!);
        if (linkedFile) File.CreateSymbolicLink(ClaudeFile, Path.Combine(elsewhere, "SKILL.md")); // dangling
        else Directory.CreateSymbolicLink(folder, elsewhere);

        // Act
        var (exit, output) = Run(null, "install-skill", "--agent", "claude", "--yes");

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains($"is a link to {elsewhere}");
        await Assert.That(Directory.GetFileSystemEntries(elsewhere)).IsEmpty();
    }

    [Test, ExcludeOn(OS.Windows)] // making a link there needs a privilege
    public async Task A_linked_skills_folder_is_followed_and_the_preview_says_where()
    {
        // Arrange
        string dotfiles = Path.Combine(Home, "dotfiles");
        Directory.CreateDirectory(dotfiles);
        Directory.CreateDirectory(Path.Combine(Home, ".claude"));
        Directory.CreateSymbolicLink(Path.Combine(Home, ".claude", "skills"), dotfiles);

        // Act
        var (_, preview) = Run(null, "install-skill", "--agent", "claude", "--dry-run");
        var (exit, _) = Run("y", "install-skill", "--agent", "claude");

        // Assert
        await Assert.That(preview).Contains($"skills is a link to {dotfiles})");
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(File.Exists(Path.Combine(dotfiles, "erikterm", "SKILL.md"))).IsTrue();
    }

    // ---- Uninstalling -------------------------------------------------------------------------------

    [Test]
    public async Task Uninstall_asks_and_takes_out_the_file_and_its_empty_folder()
    {
        // Arrange
        Run(null, "install-skill", "--yes");
        string notes = Path.Combine(Path.GetDirectoryName(CodexFile)!, "notes.txt");
        File.WriteAllText(notes, "mine");

        // Act
        var (refused, question) = Run("n", "install-skill", "--uninstall");
        bool still = File.Exists(ClaudeFile);
        var (exit, output) = Run("y", "install-skill", "--uninstall");

        // Assert
        await Assert.That(refused).IsEqualTo(1);
        await Assert.That(question).Contains("Remove it? [y/N] ");
        await Assert.That(still).IsTrue();
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("): removed erikterm's skill");
        await Assert.That(Directory.Exists(Path.GetDirectoryName(ClaudeFile)!)).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(Home, ".claude", "skills"))).IsTrue();
        await Assert.That(File.Exists(CodexFile)).IsFalse();
        await Assert.That(File.Exists(notes)).IsTrue();
    }

    [Test]
    public async Task Uninstall_without_a_skill_has_nothing_to_do()
    {
        // Act
        var (exit, output) = Run(null, "install-skill", "--uninstall");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("has no skill of erikterm's");
    }

    [Test]
    public async Task An_unknown_agent_is_refused()
    {
        // Act
        var (exit, output) = Run(null, "install-skill", "--agent", "aider", "--yes");

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains("expected claude, codex, copilot, gemini, droid or all, got 'aider'");
    }

    // ---- The skill and the guide ----------------------------------------------------------------------

    [Test]
    public async Task A_changed_skill_text_gets_a_new_revision()
    {
        // Act
        string checksum = SkillSetup.Checksum(SkillSetup.Resource(SkillSetup.FileName, "erikterm"));

        // Assert: another text needs a higher SkillSetup.Revision (that is what updates the installed files); then change both here
        await Assert.That((SkillSetup.Revision, checksum)).IsEqualTo((2, "eb0a89d0338f6aaa1b6f8c944b0aacd431ee0409871133575917590c6c522f5d"));
    }

    [Test]
    public async Task A_newer_erikterms_skill_and_one_that_starts_another_erikterm_stay()
    {
        // Arrange
        string other = Path.Combine(Home, "erikterm-beta");
        File.WriteAllText(other, "");
        string newer = SkillSetup.Sign(SkillSetup.Resource(SkillSetup.FileName, other) + "More.\n", SkillSetup.Revision + 1);
        WriteFile(ClaudeFile, newer);
        WriteFile(CodexFile, SkillSetup.SkillFile(other));

        // Act
        var (exit, output) = Run(null, "install-skill");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).DoesNotContain("would");
        await Assert.That(File.ReadAllText(ClaudeFile)).IsEqualTo(newer);
    }

    [Test]
    public async Task A_skill_that_starts_an_erikterm_that_is_gone_is_updated()
    {
        // Arrange
        WriteFile(ClaudeFile, SkillSetup.SkillFile(Path.Combine(Home, "gone")));

        // Act
        var (exit, output) = Run(null, "install-skill", "--agent", "claude", "--yes");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("): updated erikterm's skill");
        await Assert.That(File.ReadAllText(ClaudeFile)).DoesNotContain("gone cli skill");
    }

    [Test]
    public async Task The_skill_gives_no_permissions_and_its_frontmatter_is_plain()
    {
        // Act
        string text = SkillSetup.SkillFile("erikterm");
        string[] frontmatter = text.Split("---\n")[1].TrimEnd('\n').Split('\n');

        // Assert
        await Assert.That(frontmatter.Select(l => l[..l.IndexOf(':')])).IsEquivalentTo(["name", "description"], CollectionOrdering.Matching);
        await Assert.That(frontmatter[1]["description: ".Length..]).DoesNotContain(": "); // would end a plain YAML value
        await Assert.That(frontmatter[1]).DoesNotContain(" #");
        await Assert.That(frontmatter[1].Length).IsLessThan(1024);
        await Assert.That(text).Contains("$ERIKTERM_PANE");
    }

    [Test]
    public async Task The_guide_is_printed_with_the_command_that_starts_this_erikterm()
    {
        // Act
        var (exit, output) = Run(null, "skill");
        string moved = SkillSetup.Guide("/opt/erikterm/erikterm");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).StartsWith("# Using erikterm's panes\n");
        await Assert.That(output.All(char.IsAscii)).IsTrue(); // Windows' console streams use the code page
        await Assert.That(moved).Contains("/opt/erikterm/erikterm cli list");
        await Assert.That(moved).DoesNotContain(" erikterm cli ");
    }

    [Test]
    public async Task Every_example_in_the_guide_and_the_skill_parses()
    {
        // Arrange
        var examples = Examples(SkillSetup.Guide("erikterm") + SkillSetup.SkillFile("erikterm")).ToList();

        // Act
        var parsed = examples.ConvertAll(e => CliParser.Parse(Words(e)));

        // Assert: Parse throws on a command or option that doesn't exist, or that don't go together
        string[] covered = ["list", "agents", "split-pane", "spawn", "activate-pane", "send-text", "get-text", "wait-for-state", "kill-pane", "skill"];
        await Assert.That(covered.Except(parsed.Select(p => p.Request.Command))).IsEmpty();
    }

    [Test]
    public async Task Every_command_and_option_the_guides_text_names_exists()
    {
        // Arrange
        string guide = SkillSetup.Guide("erikterm");
        var options = CliParser.CommandNames.SelectMany(CliParser.OptionsOf).Append("help").ToHashSet();
        var spans = InlineCode().Matches(guide).Select(m => m.Groups[1].Value).ToList();

        // Act
        var unknownOptions = Option().Matches(guide).Select(m => m.Groups[1].Value).Where(o => !options.Contains(o));
        var commands = spans.Where(s => Command().IsMatch(s) && !s.StartsWith("data-", StringComparison.Ordinal)) // an attribute in a page's HTML
            .Select(s => s.Split(' ')[0]).ToList();
        var misused = spans.Select(s => s.Split(' ')).Where(w => w.Length > 1 && CliParser.CommandNames.Contains(w[0]))
            .Where(w => w.Skip(1).Any(o => o.StartsWith("--", StringComparison.Ordinal) && !CliParser.OptionsOf(w[0]).Contains(o[2..])));

        // Assert
        await Assert.That(unknownOptions).IsEmpty();
        await Assert.That(commands).Contains("kill-pane");
        await Assert.That(commands.Except(CliParser.CommandNames)).IsEmpty();
        await Assert.That(misused).IsEmpty();
    }

    /// <summary>What follows "erikterm cli" on the lines of the sh blocks, and in inline code.</summary>
    private static IEnumerable<string> Examples(string text) =>
        text.Split('\n').Where(l => l.StartsWith("erikterm cli ", StringComparison.Ordinal))
            .Concat(InlineCode().Matches(text).Select(m => m.Groups[1].Value).Where(s => s.StartsWith("erikterm cli ", StringComparison.Ordinal)))
            .Select(l => l["erikterm cli ".Length..]);

    /// <summary>The words of an example up to its comment, with quotes and $'…' taken off (the escapes don't matter here).</summary>
    private static List<string> Words(string example) =>
        [.. Word().Matches(example).Select(m => m.Value).TakeWhile(w => w != "#" && !w.StartsWith("<<", StringComparison.Ordinal)).Select(w => w.TrimStart('$').Trim('\'', '"'))];

    [GeneratedRegex("""\$?'[^']*'|"[^"]*"|\S+""")]
    private static partial Regex Word();

    [GeneratedRegex("(?<!`)`([^`\n]+)`(?!`)")]
    private static partial Regex InlineCode();

    [GeneratedRegex("(?<![\\w-])--([a-z][a-z-]*)")]
    private static partial Regex Option();

    /// <summary>A hyphenated word, perhaps with options: how the text names a command ("kill-pane", "spawn --new-window").</summary>
    [GeneratedRegex("^(?:[a-z]+(?:-[a-z]+)+|[a-z]+ --.*)")]
    private static partial Regex Command();
}
