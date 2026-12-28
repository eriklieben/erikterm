using ErikTerm.App.Agents;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// A window's side of the agents' skill (Agents/WindowSkills.cs): when the offer comes and when it doesn't, its buttons,
/// and the palette's Set Up and Remove Agent Skills…. The files are real ones in a temporary home folder.
/// </summary>
public class WindowSkillsTests : IDisposable
{
    private const string Claude = AgentSessionFiles.ClaudeAgent, Copilot = AgentSessionFiles.CopilotAgent, Codex = "codex";

    /// <summary>What a test changes about the window as it goes.</summary>
    private sealed class FakeState
    {
        public Settings Settings = new();
        public bool Closed;
    }

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("erikterm-skills-");
    private readonly InfoBar _bar = new();
    private readonly BackgroundJobs _jobs = new(() => { });
    private readonly List<string> _toasts = [];
    private readonly List<string> _declined = [];
    private readonly OfferTurns _turns = new();
    private readonly StatusLineOffers _statusLines = new(() => StatusLineAgent.All.Select(a => a.Id).ToList(), _ => { });
    private readonly WindowSkills _sut;
    private readonly FakeState _state = new();

    public WindowSkillsTests() => _sut = Make(_statusLines, []);

    public void Dispose()
    {
        try { _root.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private StatusLineWindow Window => new(() => new Theme(), () => _state.Settings, (kind, title, detail) => _toasts.Add($"{kind}: {title} | {detail}"), () => { }, () => _state.Closed);

    private WindowSkills Make(StatusLineOffers statusLines, string[] declined) =>
        new(Window, _bar, _jobs, new SkillSetup(_ => null, _root.FullName, "erikterm"), new SkillOffers(() => declined, _declined.Add), statusLines, _turns);

    private string ClaudeFile => SkillFile(".claude");
    private string SharedFile => SkillFile(".agents");
    private string SkillFile(string folder) => Path.Combine(_root.FullName, folder, "skills", "erikterm", "SKILL.md");
    private static string Tilde(string folder) => string.Join(Path.DirectorySeparatorChar, "~", folder, "skills", "erikterm", "SKILL.md");

    private void Uses(params string[] settingsFolders)
    {
        foreach (string folder in settingsFolders) _root.CreateSubdirectory(folder);
    }

    private static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task Settle()
    {
        for (int i = 0; i < 200 && _jobs.Busy; i++)
        {
            _jobs.Drain();
            await Task.Delay(10);
        }
        _jobs.Drain();
    }

    /// <summary>The agent runs in a pane: seen, its skill looked for, and seen again. Returns which start it was.</summary>
    private async Task<int> Runs(string agentId, AgentState state = AgentState.Idle, bool local = true, int? run = null, WindowSkills? sut = null)
    {
        var seen = new AgentSighting(agentId, state, run ?? _turns.NextRun(), local);
        (sut ?? _sut).AgentSeen(seen);
        await Settle();
        (sut ?? _sut).AgentSeen(seen);
        return seen.Run;
    }

    private async Task Press(string label)
    {
        _bar.Current!.Buttons.First(b => b.Label == label).Run();
        await Settle();
    }

    private List<string> PaletteEntries()
    {
        var titles = new List<string>();
        _sut.AddCommands((category, title, _, _, _) => titles.Add($"{category}: {title}"));
        return titles;
    }

    // ---- When the offer comes -------------------------------------------------------------------------

    [Test]
    public async Task An_agent_without_the_skill_is_offered_it_and_nothing_is_written_before_the_click()
    {
        // Arrange
        Uses(".claude");

        // Act
        await Runs(Claude);

        // Assert
        var m = _bar.Current!;
        await Assert.That(m.Text).IsEqualTo("Teach Claude Code to use erikterm's panes?");
        await Assert.That(m.Detail).IsEqualTo($"Adds a skill to {string.Join(Path.DirectorySeparatorChar, "~", ".claude", "skills")} for all your projects.");
        await Assert.That(m.Buttons.Select(b => b.Label)).IsEquivalentTo(["Install", "Not Now", "Don't Ask Again"], CollectionOrdering.Matching);
        await Assert.That(File.Exists(ClaudeFile)).IsFalse();
    }

    [Test]
    public async Task No_offer_when_it_is_switched_off_or_the_commands_cannot_work()
    {
        // Arrange
        Uses(".claude");

        // Act
        _state.Settings = new Settings { AgentSkillOffer = false };
        await Runs(Claude);
        bool off = _bar.IsShown;
        _state.Settings = new Settings { RemoteControl = "off" };
        await Runs(Claude);

        // Assert
        await Assert.That(off).IsFalse();
        await Assert.That(_bar.IsShown).IsFalse();
    }

    [Test]
    public async Task No_offer_over_ssh_without_a_settings_folder_or_for_an_agent_without_skills()
    {
        // Arrange
        Uses(".claude");

        // Act
        await Runs(Claude, local: false);
        await Runs(Codex);
        await Runs("aider");

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
    }

    [Test]
    public async Task No_offer_while_the_agent_waits_for_you()
    {
        // Arrange
        Uses(".claude");

        // Act
        int run = await Runs(Claude, AgentState.Waiting);
        bool waiting = _bar.IsShown;
        await Runs(Claude, AgentState.Working, run: run);

        // Assert
        await Assert.That(waiting).IsFalse();
        await Assert.That(_bar.IsShown).IsTrue();
    }

    [Test]
    public async Task No_offer_for_an_installed_skill_or_a_file_that_isnt_erikterms()
    {
        // Arrange
        Uses(".claude", ".codex");
        WriteFile(ClaudeFile, SkillSetup.SkillFile("erikterm"));
        WriteFile(SharedFile, "my own\n");

        // Act
        await Runs(Claude);
        await Runs(Codex);

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(File.ReadAllText(SharedFile)).IsEqualTo("my own\n");
    }

    [Test]
    public async Task An_older_erikterms_unchanged_skill_is_updated_without_a_question_and_a_changed_one_is_not()
    {
        // Arrange
        Uses(".claude", ".codex");
        WriteFile(ClaudeFile, SkillSetup.Sign("An older text.\n", revision: 0));
        string changed = SkillSetup.Sign("An older text.\n", revision: 0) + "and mine\n";
        WriteFile(SharedFile, changed);

        // Act
        await Runs(Claude);
        await Runs(Codex);

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(File.ReadAllText(ClaudeFile)).IsEqualTo(SkillSetup.SkillFile("erikterm"));
        await Assert.That(File.ReadAllText(SharedFile)).IsEqualTo(changed);
    }

    // ---- One offer at a time --------------------------------------------------------------------------

    [Test]
    public async Task The_status_line_offer_goes_first_and_the_skill_waits_for_a_later_start()
    {
        // Arrange
        Uses(".claude");
        var statusLines = new StatusLineOffers(() => [], _ => { });
        var first = new WindowStatusLines(Window, _bar, _jobs, statusLines,
            agent => new(agent, "/x/settings.json", StatusLineState.NotSetUp), agent => throw new InvalidOperationException(agent.Id), _turns);
        var sut = Make(statusLines, []);
        async Task<string?> Start(int run)
        {
            for (int i = 0; i < 3; i++)
            {
                first.AgentSeen(Claude, AgentState.Idle);
                sut.AgentSeen(new AgentSighting(Claude, AgentState.Idle, run, Local: true));
                await Settle();
            }
            return _bar.Current?.Key;
        }

        // Act
        int run = _turns.NextRun();
        string? shown = await Start(run);
        await Press("Not Now");
        string? rightAfter = await Start(run);
        string? later = await Start(_turns.NextRun());

        // Assert
        await Assert.That(shown).IsEqualTo(WindowStatusLines.OfferKey + Claude);
        await Assert.That(rightAfter).IsNull();
        await Assert.That(later).IsEqualTo(WindowSkills.OfferKey + Claude);
    }

    [Test]
    public async Task A_second_agent_waits_until_the_first_offer_is_answered_or_its_window_is_gone()
    {
        // Arrange
        Uses(".claude", ".codex");
        await Runs(Claude);

        // Act
        await Runs(Codex);
        bool both = _bar.Contains(WindowSkills.OfferKey + Codex);
        _state.Closed = true;
        await Runs(Codex); // sees that the window is gone
        await Runs(Codex);

        // Assert
        await Assert.That(both).IsFalse();
        await Assert.That(_bar.Contains(WindowSkills.OfferKey + Codex)).IsTrue();
    }

    // ---- The offer's buttons --------------------------------------------------------------------------

    [Test]
    public async Task Install_writes_the_skill_and_says_where_and_covers_the_agents_that_share_it()
    {
        // Arrange
        Uses(".copilot", ".codex");
        await Runs(Copilot);
        string? detail = _bar.Current!.Detail;

        // Act
        await Press("Install");
        await Runs(Codex);

        // Assert
        await Assert.That(detail).EndsWith("for all your projects. Other agents read it there too.");
        await Assert.That(File.ReadAllText(SharedFile)).IsEqualTo(SkillSetup.SkillFile("erikterm"));
        await Assert.That(_toasts).IsEquivalentTo([$"Success: Skill installed | {Tilde(".agents")} · a running Copilot CLI needs /skills reload"], CollectionOrdering.Matching);
        await Assert.That(_bar.IsShown).IsFalse();
    }

    [Test]
    public async Task Not_Now_holds_for_the_rest_of_the_run()
    {
        // Arrange
        Uses(".claude");
        await Runs(Claude);

        // Act
        await Press("Not Now");
        await Runs(Claude);

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_declined).IsEmpty();
        await Assert.That(File.Exists(ClaudeFile)).IsFalse();
    }

    [Test]
    public async Task Dont_Ask_Again_is_kept_and_stops_only_the_offer()
    {
        // Arrange
        Uses(".claude");
        await Runs(Claude);

        // Act
        await Press("Don't Ask Again");
        await Runs(Claude, sut: Make(_statusLines, [Claude])); // the next erikterm
        bool offered = _bar.IsShown;
        _sut.OpenSetUp();
        await Settle();

        // Assert
        await Assert.That(_declined).IsEquivalentTo([Claude], CollectionOrdering.Matching);
        await Assert.That(_toasts).IsEquivalentTo(["Info: erikterm won't ask about Claude Code's skill again | Set Up Agent Skills… in the palette still does it"], CollectionOrdering.Matching);
        await Assert.That(offered).IsFalse();
        await Assert.That(_bar.Current!.Key).IsEqualTo(WindowSkills.SetUpKey);
    }

    [Test]
    public async Task A_file_that_changed_after_the_offer_is_not_overwritten()
    {
        // Arrange
        Uses(".claude");
        await Runs(Claude);
        WriteFile(ClaudeFile, "mine\n");

        // Act
        await Press("Install");

        // Assert
        await Assert.That(File.ReadAllText(ClaudeFile)).IsEqualTo("mine\n");
        await Assert.That(_toasts).IsEquivalentTo([$"Error: Couldn't install the skill | {Tilde(".claude")}: left alone: it isn't erikterm's"], CollectionOrdering.Matching);
    }

    // ---- The palette ----------------------------------------------------------------------------------

    [Test]
    public async Task The_palette_lists_Remove_only_with_a_skill_and_Set_Up_only_when_the_commands_work()
    {
        // Act
        var none = PaletteEntries();
        WriteFile(ClaudeFile, SkillSetup.SkillFile("erikterm"));
        _state.Settings = new Settings { AgentSkillOffer = false };
        var installed = PaletteEntries();
        _state.Settings = new Settings { RemoteControl = "off" };
        var noControl = PaletteEntries();

        // Assert
        await Assert.That(none).IsEquivalentTo(["Agents: Set Up Agent Skills…"], CollectionOrdering.Matching);
        await Assert.That(installed).IsEquivalentTo(["Agents: Set Up Agent Skills…", "Agents: Remove Agent Skills…"], CollectionOrdering.Matching);
        await Assert.That(noControl).IsEquivalentTo(["Agents: Remove Agent Skills…"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Set_Up_asks_once_for_the_agents_used_here_and_names_the_files()
    {
        // Arrange
        Uses(".claude", ".codex", ".copilot");
        WriteFile(ClaudeFile, SkillSetup.Sign("An older text.\n", revision: 0));

        // Act
        _sut.OpenSetUp();
        await Settle();
        var m = _bar.Current!;
        await Press("Set Up");

        // Assert
        await Assert.That(m.Text).IsEqualTo("Set up erikterm's skill for Claude Code and Codex, Copilot CLI?");
        await Assert.That(m.Detail).IsEqualTo($"{Tilde(".claude")}: an older one · {Tilde(".agents")}: none yet");
        await Assert.That(File.ReadAllText(ClaudeFile)).IsEqualTo(SkillSetup.SkillFile("erikterm"));
        await Assert.That(File.Exists(SharedFile)).IsTrue();
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_toasts[0]).StartsWith($"Success: Skill installed | {Tilde(".claude")} · {Tilde(".agents")}");
    }

    [Test]
    public async Task Set_Up_with_nothing_to_do_says_what_there_is()
    {
        // Arrange
        _sut.OpenSetUp();
        await Settle();
        Uses(".claude", ".codex");
        WriteFile(ClaudeFile, SkillSetup.SkillFile("erikterm"));
        WriteFile(SharedFile, "mine\n");

        // Act
        _sut.OpenSetUp();
        await Settle();
        _state.Settings = new Settings { RemoteControl = "off" };
        _sut.OpenSetUp();

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_toasts).IsEquivalentTo(
        [
            "Info: No agent to set up | None of Claude Code, Codex, Copilot CLI, Gemini CLI, Droid has a settings folder here",
            $"Info: Nothing to set up | {Tilde(".claude")}: installed · {Tilde(".agents")}: left alone, it isn't erikterm's",
            "Info: Agents can't use erikterm's panes | remote_control = \"off\" in the config",
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Remove_asks_and_leaves_a_changed_file_which_it_names()
    {
        // Arrange
        WriteFile(ClaudeFile, SkillSetup.SkillFile("erikterm"));
        WriteFile(SharedFile, SkillSetup.SkillFile("erikterm") + "mine\n");

        // Act
        _sut.OpenRemove();
        await Settle();
        var m = _bar.Current!;
        await Press("Cancel");
        bool afterCancel = File.Exists(ClaudeFile);
        _sut.OpenRemove();
        await Settle();
        await Press("Remove");

        // Assert
        await Assert.That(m.Text).IsEqualTo("Remove erikterm's skill for Claude Code?");
        await Assert.That(m.Detail).IsEqualTo($"{Tilde(".claude")}: installed · {Tilde(".agents")}: left alone, it was changed since erikterm wrote it");
        await Assert.That(afterCancel).IsTrue();
        await Assert.That(File.Exists(ClaudeFile)).IsFalse();
        await Assert.That(File.Exists(SharedFile)).IsTrue();
        await Assert.That(_toasts).IsEquivalentTo([$"Success: Skill removed | {Tilde(".claude")}"], CollectionOrdering.Matching);
    }
}
