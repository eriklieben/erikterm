using ErikTerm.App.Automations;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>The Automations tab: which automation it shows after a save, where the diagram's parts go, and finding one in the file.</summary>
public class AutomationsViewTests
{
    private static AutomationCard Card(string name, string prompt = "Run the tests", string more = "")
    {
        string toml = $"[[automation]]\nname = \"{name}\"\nschedule = \"daily 07:30\"\nrepo = \"/src/shop\"\nagent = \"claude\"\nprompt = \"{prompt}\"\n{more}";
        return new AutomationCard(SettingsLoader.Parse(toml).Settings.Automations.Single(), new AutomationLine(name, "daily 07:30", "today 07:30", AutomationText.NeverRun, "", true, false), null);
    }

    private static AutomationsView View(params AutomationCard[] cards)
    {
        var view = new AutomationsView();
        view.Update([.. cards], null);
        return view;
    }

    [Test]
    public async Task TheAutomationThatWasSavedIsChosen()
    {
        // Arrange
        var view = View(Card("a"), Card("b"), Card("c"));

        // Act
        bool same = view.Update([Card("a"), Card("b"), Card("c")], null);
        string before = view.Card!.Settings.Name;
        bool changed = view.Update([Card("a"), Card("b", "Something else"), Card("c")], null);

        // Assert
        await Assert.That((same, before)).IsEqualTo((false, "a"));
        await Assert.That((changed, view.Card!.Settings.Name)).IsEqualTo((true, "b"));
    }

    [Test]
    public async Task OneThatIsBrokenStaysAsItWasUntilItIsRepaired()
    {
        // Arrange
        var view = View(Card("a"), Card("b"), Card("c"));
        view.Select(1);

        // Act
        view.Update([Card("a"), Card("c")], "erikterm.toml: automation[2] needs a prompt");
        var broken = view.Cards.Select(c => c.Settings.Name).ToList();
        string chosen = view.Card!.Settings.Name;
        view.Update([Card("a"), Card("c")], null);

        // Assert
        await Assert.That(broken).IsEquivalentTo(["a", "b", "c"]);
        await Assert.That(chosen).IsEqualTo("b");
        await Assert.That(view.Cards.Count).IsEqualTo(2);
        await Assert.That(view.Card!.Settings.Name).IsEqualTo("c");
    }

    [Test]
    public async Task ANewOneIsChosenOnceItIsThere()
    {
        // Arrange
        var view = View(Card("a"), Card("b"));
        view.Wanted = "new";

        // Act
        view.Update([Card("a"), Card("b")], null);
        string waiting = view.Card!.Settings.Name;
        view.Update([Card("a"), Card("b"), Card("new")], null);

        // Assert
        await Assert.That(waiting).IsEqualTo("a");
        await Assert.That(view.Card!.Settings.Name).IsEqualTo("new");
        await Assert.That(view.Wanted).IsNull();
    }

    [Test]
    public async Task ScrollingStaysWithinTheDiagram()
    {
        // Arrange
        var view = View(Card("a"), Card("b"));
        view.ScrollMax = 50;

        // Act
        bool down = view.ScrollBy(80), further = view.ScrollBy(10);
        float at = view.Scroll;
        view.Select(1);

        // Assert
        await Assert.That((down, further, at)).IsEqualTo((true, false, 50f));
        await Assert.That(view.Scroll).IsEqualTo(0f);
    }

    [Test]
    [Arguments("", 300f)]
    [Arguments("", 1200f)]
    [Arguments("skip_above = 80", 300f)]
    [Arguments("skip_above = 80\nwhen_over = \"wait\"\nmax_cost_month = 20\non_change = \"draft-pr\"", 300f)]
    [Arguments("skip_above = 80\nwhen_over = \"wait\"\nmax_cost_month = 20\non_change = \"draft-pr\"", 1200f)]
    [Arguments("cleanup = false", 600f)]
    public async Task NoStepOverlapsAnotherOrLeavesThePane(string settings, float width)
    {
        // Arrange
        var graph = AutomationDiagram.Graph(Card("a", "Update the dependencies, run the tests and say what changed", settings).Settings);

        // Act
        var layout = AutomationLayout.Of(graph, t => t.Length * 10, 20, width);

        // Assert
        await Assert.That(layout.Boxes.Count).IsEqualTo(graph.Steps.Count);
        await Assert.That(layout.Arrows.Count).IsEqualTo(graph.Links.Count);
        foreach (var box in layout.Boxes)
        {
            await Assert.That(box.Rect.X >= 0 && box.Rect.Right <= width && box.Rect.Y >= 0 && box.Rect.Bottom <= layout.Height).IsTrue().Because($"{box.Step.Id} is at {box.Rect}");
            foreach (var other in layout.Boxes.Where(o => o != box)) await Assert.That(Overlap(box.Rect, other.Rect)).IsFalse().Because($"{box.Step.Id} and {other.Step.Id}");
        }
        var work = layout.Boxes.Single(b => b.Step.Kind == AutomationStepKind.Task).Rect;
        await Assert.That(layout.Agent.Contains(work.X, work.Y) && work.Right <= layout.Agent.Right && work.Bottom <= layout.Agent.Bottom).IsTrue();
    }

    private static bool Overlap(RectF a, RectF b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    [Test]
    public async Task AnAutomationIsFoundInTheFileByItsOwnName()
    {
        // Arrange
        const string toml = "[[profile]]\nname = \"check\"\n\n[[automation]]\nname = \"other\"\n\n [[ automation ]]\nschedule = \"daily 07:30\"\nname = 'check'\n";

        // Act
        int check = WindowAutomations.LineOf(toml, "check"), other = WindowAutomations.LineOf(toml, "other"), none = WindowAutomations.LineOf(toml, "none");

        // Assert
        await Assert.That((check, other, none)).IsEqualTo((7, 4, 0));
    }

    [Test]
    public async Task TheExampleIsAnAutomationThatIsOff()
    {
        // Arrange
        string first = WindowAutomations.Example(WindowAutomations.FreeName(""), "/src/a \"b\" \\c");

        // Act
        var read = SettingsLoader.Parse(first + WindowAutomations.Example(WindowAutomations.FreeName(first), "~"));

        // Assert
        await Assert.That(read.Diagnostics).IsEmpty();
        await Assert.That(read.Settings.Automations.Select(a => a.Name)).IsEquivalentTo(["my-automation", "my-automation-2"]);
        await Assert.That(read.Settings.Automations.Any(a => a.Enabled)).IsFalse();
        await Assert.That(read.Settings.Automations[0].Repo).IsEqualTo("/src/a \"b\" \\c");
    }

    [Test]
    public async Task ARunIsDescribedWithItsTimeAndCost()
    {
        // Arrange
        var card = Card("a");
        var running = card with { Run = new AutomationProgress(AutomationDiagram.Work, "Working", false, 1_000_000, 0.42, 7) };

        // Act
        string run = AutomationsRenderer.Status(running, 1_000_000 + 95_000), idle = AutomationsRenderer.Status(card, 0);

        // Assert
        await Assert.That(run).StartsWith("Working · 1m").And.EndsWith("$0.42");
        await Assert.That(idle).IsEqualTo("next today 07:30 · never run");
    }
}
