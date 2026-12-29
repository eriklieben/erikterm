using ErikTerm.App.Automations;
using ErikTerm.App.Cli;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>An [[automation]] as a Mermaid diagram: each setting has its place, and text from the config stays text.</summary>
public class AutomationDiagramTests
{
    private const string Required = """
        [[automation]]
        name = "check"
        schedule = "weekdays 07:30"
        repo = "/src/shop"
        agent = "claude"
        """;

    private static string Diagram(string more) => AutomationDiagram.Mermaid(SettingsLoader.Parse(Required + "\n" + more).Settings.Automations.Single());

    [Test]
    public async Task AnAutomationWithoutLimitsGoesStraightToTheAgent()
    {
        // Act
        string text = Diagram("prompt = \"Run the tests\"");

        // Assert
        await Assert.That(text).IsEqualTo("""
            agentflow TB
              when["Weekdays 07:30"]@{ shape: input }
              flow agent["claude in a new worktree of shop"]
                work["Run the tests"]@{ shape: task }
              end
              changed["The tab stays open for you"]@{ shape: action }
              unchanged["Close the tab and remove the worktree"]@{ shape: action }
              when --> work
              work -->|"something changed"| changed
              work -->|"nothing changed"| unchanged

            """.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task TwoLimitsThatSkipTheRunAreOneQuestion()
    {
        // Act
        string text = Diagram("prompt = \"x\"\nskip_above = 80\nmax_cost = 2.5\nmax_cost_month = 20\nmodel = \"sonnet\"");

        // Assert
        await Assert.That(text).Contains("when --> limit\n");
        await Assert.That(text).Contains("limit[\"$20 spent this month, or a usage limit at 80%?\"]");
        await Assert.That(text).Contains("limit_held[\"Skip the run\"]");
        await Assert.That(text).Contains("limit -->|\"no\"| work\n");
        await Assert.That(text).Contains("claude (sonnet) in a new worktree of shop, at most $2.50");
    }

    [Test]
    public async Task ALimitThatWaitsIsItsOwnQuestionAfterTheBudget()
    {
        // Act
        string text = Diagram("prompt = \"x\"\nskip_above = 80\nwhen_over = \"wait\"\nmax_cost_month = 20");

        // Assert
        await Assert.That(text).Contains("when --> budget\n");
        await Assert.That(text).Contains("budget[\"$20 spent this month?\"]");
        await Assert.That(text).Contains("budget -->|\"no\"| limit\n");
        await Assert.That(text).Contains("limit[\"A usage limit at 80%?\"]");
        await Assert.That(text).Contains("limit_held[\"Wait until it is lower\"]");
    }

    [Test]
    [Arguments("on_change = \"push\"", "changed[\"Commit and push the branch\"]", "unchanged[\"Close the tab and remove the worktree\"]")]
    [Arguments("on_change = \"draft-pr\"\ncleanup = false", "changed[\"Open a draft pull request\"]", "unchanged[\"The tab stays open for you\"]")]
    [Arguments("cleanup = false", "stays[\"The tab stays open for you\"]", "work --> stays")]
    public async Task TheEndSaysWhatHappensToTheWork(string more, string first, string second)
    {
        // Act
        string text = Diagram("prompt = \"x\"\n" + more);

        // Assert
        await Assert.That(text).Contains(first);
        await Assert.That(text).Contains(second);
    }

    [Test]
    public async Task ADisabledOneSaysSo()
    {
        // Act
        string text = Diagram("prompt = \"x\"\nenabled = false");

        // Assert
        await Assert.That(text).Contains("Weekdays 07:30 (switched off)");
    }

    [Test]
    public async Task APromptCannotAddToTheDiagram()
    {
        // Act
        string text = Diagram("prompt = '''a\"] --> evil\nclick `x` <b>;#'''");

        // Assert
        await Assert.That(text).Contains("work[\"a#34;#93; --#62; evil click #96;x#96; #60;b#62;#59;#35;\"]@{ shape: task }\n");
    }

    [Test]
    public async Task ALongPromptIsCutBetweenWords()
    {
        // Act
        string text = Diagram($"prompt = \"{string.Concat(Enumerable.Repeat("word ", 40))}\"");
        string unbroken = Diagram($"prompt = \"{new string('a', AutomationDiagram.MaxPrompt - 1)}😀 more\"");

        // Assert
        await Assert.That(text).Contains("word word…\"]");
        await Assert.That(unbroken).Contains(new string('a', AutomationDiagram.MaxPrompt - 1) + "…\"]");
    }

    [Test]
    public async Task OnlyThePromptsFirstSentenceIsShown()
    {
        // Act
        string text = Diagram("prompt = \"Run v1.2 of the tests. Then fix them.\"");

        // Assert
        await Assert.That(text).Contains("work[\"Run v1.2 of the tests…\"]");
    }

    [Test]
    public async Task APromptFileIsNamed()
    {
        // Act
        string text = Diagram("prompt_file = \"prompts/telemetry.md\"");

        // Assert
        await Assert.That(text).Contains("work[\"The prompt in telemetry.md\"]");
    }

    [Test]
    public async Task TheCommandReadsTheConfigFileAndNamesOneThatIsNotThere()
    {
        // Arrange
        string path = Path.GetTempFileName();
        await File.WriteAllTextAsync(path, Required + "\nprompt = \"Run the tests\"");
        using var found = new StringWriter();
        using var error = new StringWriter();
        try
        {
            // Act
            int ok = AutomationCli.Diagram("check", found, error, path);
            int missing = AutomationCli.Diagram("chek", TextWriter.Null, error, path);

            // Assert
            await Assert.That(ok).IsEqualTo(CliExit.Ok);
            await Assert.That(found.ToString()).StartsWith("agentflow TB\n");
            await Assert.That(missing).IsNotEqualTo(CliExit.Ok);
            await Assert.That(error.ToString()).Contains("no automation named 'chek'");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
