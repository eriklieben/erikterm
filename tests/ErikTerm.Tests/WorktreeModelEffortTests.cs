using ErikTerm.App.Native;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>New Agent Worktree's Model and Effort fields: the choices, cycling them, hiding them, remembering them, and the flags they add.</summary>
public class WorktreeModelEffortTests
{
    private static WorktreeAgent BuiltIn(string key) => WorktreeLauncher.BuiltIn.Single(a => a.Key == key);

    private static WorktreeForm Form(string agent = "claude", IReadOnlyDictionary<string, string>? models = null, IReadOnlyDictionary<string, string>? efforts = null) =>
        new(new WorktreeFormOptions
        {
            Cwd = "/src/app",
            RepoName = "app",
            MainRoot = "/src/app",
            Home = "/home/u",
            DirTemplate = WorktreeLauncher.DefaultDirTemplate,
            DefaultBase = "main",
            Agents = WorktreeLauncher.BuiltIn,
            Branches = [],
            PathExists = _ => false,
            LastAgent = agent,
            RememberedModels = models,
            RememberedEfforts = efforts,
            NameSeed = 7,
        });

    // ---- The built-in choices -----------------------------------------------------------------------

    [Test]
    public async Task ClaudeOffersItsModelsAndEfforts()
    {
        // Act
        var claude = BuiltIn("claude");

        // Assert
        await Assert.That(claude.Models).IsEquivalentTo(["sonnet", "opus", "haiku"], CollectionOrdering.Matching);
        await Assert.That(claude.ModelFlag).IsEqualTo("--model");
        await Assert.That(claude.Efforts).IsEquivalentTo(["low", "medium", "high", "xhigh", "max"], CollectionOrdering.Matching);
        await Assert.That(claude.EffortFlag).IsEqualTo("--effort");
        await Assert.That(claude.OffersModels && claude.OffersEfforts).IsTrue();
    }

    [Test]
    public async Task CopilotHasItsModelsAndReasoningEffortBuiltIn()
    {
        // Act
        var copilot = BuiltIn("copilot");
        var codex = BuiltIn("codex");

        // Assert
        await Assert.That(copilot.ModelFlag).IsEqualTo("--model");
        await Assert.That(copilot.Models).IsEquivalentTo(["auto", "claude-sonnet-5.6", "claude-opus-5.6", "claude-sonnet-5.5", "claude-opus-5.5", "gpt-6.3-astra", "gpt-6.2-sol", "gemini-4-neon"]);
        await Assert.That(copilot.EffortFlag).IsEqualTo("--reasoning-effort");
        await Assert.That(copilot.Efforts).IsEquivalentTo(["low", "medium", "high", "xhigh"]);
        await Assert.That(WorktreeLauncher.AgentArgv(copilot, [], "", "auto", "high")).IsEquivalentTo(["copilot", "--model", "auto", "--reasoning-effort", "high"]);
        await Assert.That(codex.OffersModels || codex.OffersEfforts).IsFalse();
    }

    [Test]
    public async Task TheConfigReplacesABuiltInAgentsChoices()
    {
        // Act
        var agents = WorktreeLauncher.MergeAgents([new WorktreeAgentOverride("copilot", null, null, null, null) { Models = ["gpt-5", "claude-sonnet-4.5"] }]);

        // Assert
        var copilot = agents.Single(a => a.Key == "copilot");
        await Assert.That(copilot.Models).IsEquivalentTo(["gpt-5", "claude-sonnet-4.5"]);
        await Assert.That(copilot.ModelFlag).IsEqualTo("--model");
        await Assert.That(copilot.Efforts.Count).IsEqualTo(4);
        await Assert.That(agents.Single(a => a.Key == "claude").Models.Count).IsEqualTo(3);
    }

    [Test]
    public async Task AnEmptyFlagHidesTheField()
    {
        // Act
        var claude = WorktreeLauncher.MergeAgents([new WorktreeAgentOverride("claude", null, null, null, null) { EffortFlag = "" }]).Single(a => a.Key == "claude");

        // Assert
        await Assert.That(claude.OffersEfforts).IsFalse();
        await Assert.That(claude.OffersModels).IsTrue();
    }

    // ---- The argv -----------------------------------------------------------------------------------

    [Test]
    public async Task TheFlagsGoBeforeTheArgumentsAndThePrompt()
    {
        // Act
        var argv = WorktreeLauncher.AgentArgv(BuiltIn("claude"), ["--verbose"], "fix it", "opus", "high");

        // Assert
        await Assert.That(argv).IsEquivalentTo(["claude", "--model", "opus", "--effort", "high", "--verbose", "--", "fix it"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AFlagEndingInEqualsTakesTheValueInOneArgument()
    {
        // Arrange
        var agent = new WorktreeAgent("x", "X", "x", [], []) { ModelFlag = "--model=", EffortFlag = "-e" };

        // Act
        var argv = WorktreeLauncher.AgentArgv(agent, [], "", "big", "low");

        // Assert
        await Assert.That(argv).IsEquivalentTo(["x", "--model=big", "-e", "low"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task NoChoiceAddsNoFlag()
    {
        // Act
        var argv = WorktreeLauncher.AgentArgv(BuiltIn("claude"), [], "");

        // Assert
        await Assert.That(argv).IsEquivalentTo(["claude"]);
    }

    [Test]
    [Arguments("opus", null)]
    [Arguments("claude-opus-4-1@2025", null)]
    [Arguments("", "Enter a model")]
    [Arguments("-rf", "can't start with -")]
    [Arguments("a b", "can't contain spaces")]
    [Arguments("a\u0007", "can't contain spaces or control characters")]
    public async Task AChoiceIsOneWordThatIsntAFlag(string value, string? problem)
    {
        // Act
        string? found = WorktreeLauncher.ChoiceProblem("model", value);

        // Assert
        if (problem is null) await Assert.That(found).IsNull();
        else await Assert.That(found!).Contains(problem);
    }

    [Test]
    public async Task AVeryLongChoiceIsRefused()
    {
        // Act
        string? found = WorktreeLauncher.ChoiceProblem("effort", new string('x', 201));

        // Assert
        await Assert.That(found!).Contains("longer than 200");
    }

    // ---- The form -----------------------------------------------------------------------------------

    [Test]
    public async Task ModelAndEffortStartAtTheAgentsDefault()
    {
        // Act
        var form = Form();

        // Assert
        await Assert.That(form.Model).IsNull();
        await Assert.That(form.Effort).IsNull();
        await Assert.That(form.Choices(WorktreeField.Model)).IsEquivalentTo([null, "sonnet", "opus", "haiku"], CollectionOrdering.Matching);
        await Assert.That(form.Preview).IsEqualTo("claude");
    }

    [Test]
    public async Task CyclingGoesRoundTheChoicesAndBackToTheDefault()
    {
        // Arrange
        var form = Form();
        var seen = new List<string?>();

        // Act
        for (int i = 0; i < 4; i++)
        {
            form.CycleChoice(WorktreeField.Model, 1);
            seen.Add(form.Model);
        }

        // Assert
        await Assert.That(seen).IsEquivalentTo(["sonnet", "opus", "haiku", null], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CyclingBackwardsWrapsToTheLast()
    {
        // Arrange
        var form = Form();

        // Act
        form.CycleChoice(WorktreeField.Effort, -1);

        // Assert
        await Assert.That(form.Effort).IsEqualTo("max");
    }

    [Test]
    public async Task ThePreviewShowsTheFlags()
    {
        // Arrange
        var form = Form();
        form.Prompt.Set("fix the bug");
        form.Changed(WorktreeField.Prompt);

        // Act
        form.SelectChoice(WorktreeField.Model, 2);
        form.SelectChoice(WorktreeField.Effort, 3);

        // Assert
        await Assert.That(form.Preview).IsEqualTo("claude --model opus --effort high -- 'fix the bug'");
    }

    [Test]
    public async Task TheLaunchCarriesTheChoices()
    {
        // Arrange
        var form = Form();
        form.SetChoice(WorktreeField.Model, "haiku");
        form.SetChoice(WorktreeField.Effort, "low");

        // Act
        var request = form.TrySubmit();

        // Assert
        await Assert.That(request!.Model).IsEqualTo("haiku");
        await Assert.That(request.Effort).IsEqualTo("low");
        await Assert.That(request.AgentArgv).IsEquivalentTo(["claude", "--model", "haiku", "--effort", "low"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AChoiceOutOfRangeIsIgnored()
    {
        // Arrange
        var form = Form();

        // Act
        form.SelectChoice(WorktreeField.Model, 9);
        form.SelectChoice(WorktreeField.Model, -1);

        // Assert
        await Assert.That(form.Model).IsNull();
    }

    [Test]
    public async Task FieldsWithoutChoicesAreHidden()
    {
        // Act
        var form = Form("codex");

        // Assert
        await Assert.That(form.IsShown(WorktreeField.Model)).IsFalse();
        await Assert.That(form.IsShown(WorktreeField.Effort)).IsFalse();
        await Assert.That(form.IsShown(WorktreeField.Arguments)).IsTrue();
        await Assert.That(form.Choices(WorktreeField.Model)).IsEmpty();
    }

    [Test]
    public async Task CyclingAHiddenFieldDoesNothing()
    {
        // Arrange
        var form = Form("codex");

        // Act
        form.CycleChoice(WorktreeField.Model, 1);

        // Assert
        await Assert.That(form.Model).IsNull();
    }

    [Test]
    public async Task FocusVisitsTheChoicesAfterThePrompt()
    {
        // Arrange
        var form = Form();
        var order = new List<WorktreeField>();

        // Act
        for (int i = 0; i < 6; i++)
        {
            form.MoveFocus(1);
            order.Add(form.Focus);
        }

        // Assert
        await Assert.That(order).IsEquivalentTo(
            [WorktreeField.Model, WorktreeField.Effort, WorktreeField.Arguments, WorktreeField.Branch, WorktreeField.Base, WorktreeField.Prompt], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FocusSkipsHiddenFields()
    {
        // Arrange
        var form = Form("codex");

        // Act
        form.MoveFocus(1);
        var down = form.Focus;
        form.MoveFocus(-1);
        form.MoveFocus(-1);
        var up = form.Focus;

        // Assert
        await Assert.That(down).IsEqualTo(WorktreeField.Arguments);
        await Assert.That(up).IsEqualTo(WorktreeField.Base);
    }

    [Test]
    public async Task SwitchingToAnAgentWithoutChoicesMovesTheFocusOn()
    {
        // Arrange
        var form = Form();
        form.Focus = WorktreeField.Effort;

        // Act
        form.SelectAgent(WorktreeLauncher.BuiltIn.ToList().FindIndex(a => a.Key == "codex"));

        // Assert
        await Assert.That(form.Focus).IsEqualTo(WorktreeField.Arguments);
        await Assert.That(form.Preview).IsEqualTo("codex");
    }

    [Test]
    public async Task EachAgentKeepsItsOwnChoiceInTheForm()
    {
        // Arrange
        var form = Form();
        form.SetChoice(WorktreeField.Model, "opus");
        int claude = form.AgentIndex;

        // Act
        form.CycleAgent(1);
        var other = form.Model;
        form.SelectAgent(claude);

        // Assert
        await Assert.That(other).IsNull();
        await Assert.That(form.Model).IsEqualTo("opus");
    }

    [Test]
    public async Task TheLastChoiceComesBack()
    {
        // Act
        var form = Form(models: new Dictionary<string, string> { ["claude"] = "opus" }, efforts: new Dictionary<string, string> { ["claude"] = "xhigh" });

        // Assert
        await Assert.That(form.Model).IsEqualTo("opus");
        await Assert.That(form.Effort).IsEqualTo("xhigh");
    }

    [Test]
    public async Task ARememberedChoiceThatIsNoLongerOfferedIsDropped()
    {
        // Act
        var form = Form(models: new Dictionary<string, string> { ["claude"] = "retired-model" });

        // Assert
        await Assert.That(form.Model).IsNull();
    }

    [Test]
    public async Task AModelForAnAgentWithoutAFlagIsAnError()
    {
        // Arrange
        var form = Form("codex");

        // Act
        form.SetChoice(WorktreeField.Model, "gpt-5");

        // Assert
        await Assert.That(form.Error!).Contains("takes no model");
        await Assert.That(form.TrySubmit()).IsNull();
    }

    [Test]
    public async Task ABadModelIsAnError()
    {
        // Arrange
        var form = Form();

        // Act
        form.SetChoice(WorktreeField.Effort, "-x");

        // Assert
        await Assert.That(form.Error!).Contains("can't start with -");
    }

    [Test]
    public async Task AnEmptyChoiceIsTheDefault()
    {
        // Arrange
        var form = Form();
        form.SetChoice(WorktreeField.Model, "opus");

        // Act
        form.SetChoice(WorktreeField.Model, "");

        // Assert
        await Assert.That(form.Model).IsNull();
        await Assert.That(form.Choice(WorktreeField.Model)).IsNull();
    }

    [Test]
    public async Task AChoiceFieldTakesNoText()
    {
        // Arrange
        var form = Form();

        // Act
        var field = form.Field(WorktreeField.Model);
        field.Insert("hello");

        // Assert
        await Assert.That(field.Text).IsEqualTo("");
        await Assert.That(WorktreeForm.IsChoice(WorktreeField.Effort)).IsTrue();
        await Assert.That(WorktreeForm.IsChoice(WorktreeField.Prompt)).IsFalse();
    }

    // ---- The overlay's keys -------------------------------------------------------------------------

    private static (AgentWorktreeOverlay Overlay, WorktreeForm Form) Overlay()
    {
        var form = Form();
        var overlay = new AgentWorktreeOverlay();
        overlay.Open(form, new Theme(), 0);
        return (overlay, form);
    }

    [Test]
    public async Task OnTheModelRowTabAndTheArrowsCycleIt()
    {
        // Arrange
        var (overlay, form) = Overlay();
        overlay.HandleKey(Sdl.K_DOWN, 0, 0);

        // Act
        overlay.HandleKey(Sdl.K_TAB, 0, 0);
        overlay.HandleKey(Sdl.K_RIGHT, 0, 0);
        overlay.HandleKey(Sdl.K_LEFT, 0, 0);
        overlay.HandleKey(Sdl.K_RIGHT, 0, 0);
        int agent = form.AgentIndex;

        // Assert
        await Assert.That(form.Focus).IsEqualTo(WorktreeField.Model);
        await Assert.That(form.Model).IsEqualTo("opus");
        await Assert.That(agent).IsEqualTo(WorktreeLauncher.BuiltIn.ToList().FindIndex(a => a.Key == "claude"));
    }

    [Test]
    public async Task ShiftTabOnTheEffortRowGoesBack()
    {
        // Arrange
        var (overlay, form) = Overlay();
        overlay.HandleKey(Sdl.K_DOWN, 0, 0);
        overlay.HandleKey(Sdl.K_DOWN, 0, 0);

        // Act
        overlay.HandleKey(Sdl.K_TAB, Sdl.KMOD_SHIFT, 0);

        // Assert
        await Assert.That(form.Focus).IsEqualTo(WorktreeField.Effort);
        await Assert.That(form.Effort).IsEqualTo("max");
    }

    [Test]
    public async Task TypingOnAChoiceRowDoesNothing()
    {
        // Arrange
        var (overlay, form) = Overlay();
        overlay.HandleKey(Sdl.K_DOWN, 0, 0);

        // Act
        overlay.HandleText("abc", 0);
        overlay.HandleKey(Sdl.K_BACKSPACE, 0, 0);

        // Assert
        await Assert.That(form.Prompt.Text).IsEqualTo("");
        await Assert.That(form.Arguments.Text).IsEqualTo("");
        await Assert.That(form.Model).IsNull();
    }

    [Test]
    public async Task TabOnATextFieldStillCyclesTheAgent()
    {
        // Arrange
        var (overlay, form) = Overlay();
        int before = form.AgentIndex;

        // Act
        overlay.HandleKey(Sdl.K_TAB, 0, 0);

        // Assert
        await Assert.That(form.AgentIndex).IsNotEqualTo(before);
    }
}
