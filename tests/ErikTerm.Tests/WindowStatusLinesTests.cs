using ErikTerm.App.Agents;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// A window's side of setting up the agents' status lines (Agents/WindowStatusLines.cs): the offer in the info bar when
/// an agent runs without erikterm's status line, its buttons, and the palette's Set Up Agent Status Lines….
/// </summary>
public class WindowStatusLinesTests
{
    private readonly InfoBar _bar = new();
    private readonly BackgroundJobs _jobs = new(() => { });
    private readonly List<string> _toasts = [];
    private readonly List<string> _installed = [];
    private readonly List<string> _declined = [];
    private readonly Dictionary<string, StatusLineState> _states = new(StringComparer.Ordinal);
    private int _redraws;

    private WindowStatusLines Make(Settings? settings = null, bool installFails = false)
    {
        settings ??= new Settings();
        var window = new StatusLineWindow(() => new Theme(), () => settings, (kind, title, detail) => _toasts.Add($"{kind}: {title} | {detail}"), () => _redraws++);
        var offers = new StatusLineOffers(() => [], _declined.Add);
        return new WindowStatusLines(window, _bar, _jobs, offers, Inspect, agent => Install(agent, installFails));
    }

    private StatusLineCheck Inspect(StatusLineAgent agent) =>
        new(agent, "/home/you/" + agent.HomeFolder + "/settings.json", _states.GetValueOrDefault(agent.Id, StatusLineState.NotSetUp), Command: "my-prompt statusline");

    private StatusLineResult Install(StatusLineAgent agent, bool fails)
    {
        _installed.Add(agent.Id);
        var check = Inspect(agent);
        return fails ? new(check, false, "couldn't write it: disk full", Failed: true) : new(check, true, "added erikterm's status line");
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

    /// <summary>Claude Code is seen twice: the first time its settings are read, the second time the offer shows.</summary>
    private async Task<WindowStatusLines> Offered(string agentId = AgentSessionFiles.ClaudeAgent, bool installFails = false)
    {
        var sut = Make(installFails: installFails);
        sut.AgentSeen(agentId, AgentState.Idle);
        await Settle();
        sut.AgentSeen(agentId, AgentState.Idle);
        return sut;
    }

    private static void Press(InfoBarMessage m, string label) => m.Buttons.First(b => b.Label == label).Run();

    [Test]
    public async Task An_agent_without_erikterms_status_line_is_offered_set_up_once_its_settings_are_read()
    {
        // Arrange
        var sut = Make();

        // Act
        sut.AgentSeen(AgentSessionFiles.ClaudeAgent, AgentState.Idle);
        bool before = _bar.IsShown;
        await Settle();
        sut.AgentSeen(AgentSessionFiles.ClaudeAgent, AgentState.Idle);

        // Assert
        var m = _bar.Current!;
        await Assert.That(before).IsFalse();
        await Assert.That(m.Key).IsEqualTo(WindowStatusLines.OfferKey + AgentSessionFiles.ClaudeAgent);
        await Assert.That(m.Text).IsEqualTo("Show Claude Code's model, cost and context use here?");
        await Assert.That(m.Buttons.Select(b => b.Label)).IsEquivalentTo(["Set Up", "Not Now", "Don't Ask Again"], CollectionOrdering.Matching);
        await Assert.That(_redraws).IsGreaterThan(0);
    }

    [Test]
    public async Task No_offer_while_offers_are_off_or_for_an_agent_without_a_status_line()
    {
        // Arrange
        var off = Make(new Settings { AgentStatuslineOffer = false });

        // Act
        off.AgentSeen(AgentSessionFiles.ClaudeAgent, AgentState.Idle);
        await Settle();
        off.AgentSeen(AgentSessionFiles.ClaudeAgent, AgentState.Idle);
        var other = Make();
        other.AgentSeen("aider", AgentState.Idle);
        await Settle();
        other.AgentSeen("aider", AgentState.Idle);

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
    }

    [Test]
    public async Task Set_Up_on_the_offer_installs_it_and_says_where()
    {
        // Arrange
        await Offered();

        // Act
        Press(_bar.Current!, "Set Up");
        await Settle();

        // Assert
        await Assert.That(_installed).IsEquivalentTo([AgentSessionFiles.ClaudeAgent], CollectionOrdering.Matching);
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_toasts.Count).IsEqualTo(1);
        await Assert.That(_toasts[0]).StartsWith("Success: Status line set up | ");
        await Assert.That(_toasts[0]).EndsWith("settings.json");
    }

    [Test]
    public async Task A_set_up_that_fails_says_why()
    {
        // Arrange
        await Offered(installFails: true);

        // Act
        Press(_bar.Current!, "Set Up");
        await Settle();

        // Assert
        await Assert.That(_toasts).IsEquivalentTo(["Error: Couldn't set up the status line | Claude Code: couldn't write it: disk full"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Not_Now_and_the_close_button_take_the_offer_away()
    {
        // Arrange
        await Offered(AgentSessionFiles.ClaudeAgent);
        var claude = _bar.Current!;
        Press(claude, "Not Now");
        bool afterNotNow = _bar.IsShown;
        await Offered(AgentSessionFiles.CopilotAgent);
        var copilot = _bar.Current!;

        // Act
        copilot.Dismissed!();

        // Assert
        await Assert.That(afterNotNow).IsFalse();
        await Assert.That(copilot.Text).IsEqualTo("Show Copilot CLI's model, cost and context use here?");
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_installed).IsEmpty();
    }

    [Test]
    public async Task Dont_Ask_Again_keeps_the_answer_and_says_how_to_do_it_later()
    {
        // Arrange
        await Offered();

        // Act
        Press(_bar.Current!, "Don't Ask Again");

        // Assert
        await Assert.That(_declined).IsEquivalentTo([AgentSessionFiles.ClaudeAgent], CollectionOrdering.Matching);
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_toasts).IsEquivalentTo(
            ["Info: erikterm won't ask about Claude Code's status line again | Set Up Agent Status Lines… in the palette still does it"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_offer_says_when_the_agents_own_status_line_keeps_working()
    {
        // Arrange
        var mine = new StatusLineCheck(StatusLineAgent.Claude, "/x/settings.json", StatusLineState.Other, "my-prompt statusline");
        var none = mine with { State = StatusLineState.NotSetUp };

        // Act
        string other = WindowStatusLines.OfferDetail(mine);
        string notSetUp = WindowStatusLines.OfferDetail(none);

        // Assert
        await Assert.That(other).IsEqualTo("erikterm adds its status line to /x/settings.json (your current one keeps working)");
        await Assert.That(notSetUp).IsEqualTo("erikterm adds its status line to /x/settings.json");
    }

    [Test]
    public async Task The_palette_asks_for_the_agents_that_can_be_set_up_and_Set_Up_does_them()
    {
        // Arrange
        _states[AgentSessionFiles.CopilotAgent] = StatusLineState.SetUp;
        var sut = Make();

        // Act
        sut.OpenSetUp();
        await Settle();
        var m = _bar.Current!;
        Press(m, "Set Up");
        await Settle();

        // Assert
        await Assert.That(m.Key).IsEqualTo(WindowStatusLines.SetUpKey);
        await Assert.That(m.Text).IsEqualTo("Set up erikterm's status line for Claude Code?");
        await Assert.That(m.Detail).IsEqualTo("Claude Code: none yet · Copilot CLI: already set up");
        await Assert.That(_installed).IsEquivalentTo([AgentSessionFiles.ClaudeAgent], CollectionOrdering.Matching);
        await Assert.That(_bar.IsShown).IsFalse();
    }

    [Test]
    public async Task The_palettes_question_goes_away_on_Cancel_or_close()
    {
        // Arrange
        var sut = Make();
        sut.OpenSetUp();
        await Settle();
        var first = _bar.Current!;
        Press(first, "Cancel");
        bool afterCancel = _bar.IsShown;
        sut.OpenSetUp();
        await Settle();

        // Act
        _bar.Current!.Dismissed!();

        // Assert
        await Assert.That(first.Text).IsEqualTo("Set up erikterm's status line for Claude Code and Copilot CLI?");
        await Assert.That(afterCancel).IsFalse();
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_installed).IsEmpty();
    }

    [Test]
    public async Task The_palette_with_everything_set_up_says_so()
    {
        // Arrange
        _states[AgentSessionFiles.ClaudeAgent] = StatusLineState.SetUp;
        _states[AgentSessionFiles.CopilotAgent] = StatusLineState.Unusable;
        var sut = Make();

        // Act
        sut.OpenSetUp();
        await Settle();

        // Assert
        await Assert.That(_bar.IsShown).IsFalse();
        await Assert.That(_toasts).IsEquivalentTo(["Info: Nothing to set up | Claude Code: already set up · Copilot CLI: left alone, "], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("NotSetUp", "none yet")]
    [Arguments("Other", "yours keeps working inside erikterm's")]
    [Arguments("SetUp", "already set up")]
    [Arguments("Unusable", "left alone, it is larger than 1 MB")]
    public async Task Each_state_reads_as_short_text(string state, string expected)
    {
        // Arrange
        var check = new StatusLineCheck(StatusLineAgent.Claude, "/x/settings.json", Enum.Parse<StatusLineState>(state), Problem: "it is larger than 1 MB");

        // Act
        string text = StatusLineText.State(check);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }
}
