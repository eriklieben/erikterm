using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>[[automation]] in the config file, the branch it names, and the Model / Effort keys of [worktree_agents.NAME].</summary>
public class AutomationConfigTests
{
    private const string OneAutomation = """
        [[automation]]
        name = "nightly-deps"
        schedule = "weekdays 07:30"
        repo = "/src/shop"
        agent = "claude"
        prompt = "Update the dependencies"
        """;

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Test]
    public async Task AnAutomationIsReadWithItsDefaults()
    {
        // Act
        var r = SettingsLoader.Parse(OneAutomation);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        var a = r.Settings.Automations.Single();
        await Assert.That(a.Name).IsEqualTo("nightly-deps");
        await Assert.That(a.Schedule!.Text).IsEqualTo("weekdays 07:30");
        await Assert.That(a.Repo).IsEqualTo("/src/shop");
        await Assert.That(a.Agent).IsEqualTo("claude");
        await Assert.That(a.Prompt).IsEqualTo("Update the dependencies");
        await Assert.That(a.BranchTemplate).IsEqualTo("auto/{name}-{date}");
        await Assert.That(a.Enabled).IsTrue();
        await Assert.That(a.Model).IsNull();
        await Assert.That(a.Effort).IsNull();
        await Assert.That(a.PromptInput).IsEqualTo(AutomationPromptInput.Type);
    }

    [Test]
    public async Task EveryKeyIsRead()
    {
        // Arrange
        const string toml = """
            [[automation]]
            name = "review"
            schedule = "every 2h"
            repo = "~/src/app"
            agent = "codex"
            prompt = "Review the open pull requests"
            branch_prefix = "bots/{name}/{date}-{time}"
            enabled = false
            model = "opus"
            effort = "high"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        var a = r.Settings.Automations.Single();
        await Assert.That(a.Repo).IsEqualTo(Home + "/src/app");
        await Assert.That(a.BranchTemplate).IsEqualTo("bots/{name}/{date}-{time}");
        await Assert.That(a.Enabled).IsFalse();
        await Assert.That(a.Model).IsEqualTo("opus");
        await Assert.That(a.Effort).IsEqualTo("high");
    }

    [Test]
    public async Task SeveralAutomationsKeepTheirOrder()
    {
        // Arrange
        string toml = OneAutomation + "\n" + OneAutomation.Replace("nightly-deps", "second", StringComparison.Ordinal);

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.Automations.Select(a => a.Name)).IsEquivalentTo(["nightly-deps", "second"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASingleTableCountsAsOne()
    {
        // Arrange
        string toml = OneAutomation.Replace("[[automation]]", "[automation]", StringComparison.Ordinal);

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.Automations.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("name = \"nightly-deps\"", "name = \"bad name\"", "needs a name")]
    [Arguments("name = \"nightly-deps\"", "name = \"-dash\"", "needs a name")]
    [Arguments("name = \"nightly-deps\"", "name = \"x.lock\"", "needs a name")]
    [Arguments("name = \"nightly-deps\"", "", "needs a name")]
    [Arguments("schedule = \"weekdays 07:30\"", "schedule = \"sometimes\"", "schedule \"sometimes\" isn't a schedule")]
    [Arguments("schedule = \"weekdays 07:30\"", "", "needs schedule")]
    [Arguments("repo = \"/src/shop\"", "repo = \"relative/dir\"", "absolute path")]
    [Arguments("repo = \"/src/shop\"", "repo = \"\"", "needs repo")]
    [Arguments("agent = \"claude\"", "agent = 3", "agent must be a string")]
    [Arguments("prompt = \"Update the dependencies\"", "", "needs prompt")]
    public async Task ABadAutomationIsReportedAndLeftOut(string good, string bad, string message)
    {
        // Arrange
        string toml = OneAutomation.Replace(good, bad, StringComparison.Ordinal);

        // Act
        var r = SettingsLoader.Parse(toml, "cfg.toml");

        // Assert
        await Assert.That(r.Settings.Automations).IsEmpty();
        await Assert.That(r.Diagnostics.Any(d => d.Contains(message, StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ATwiceDefinedNameKeepsTheFirst()
    {
        // Arrange
        string toml = OneAutomation + "\n" + OneAutomation.Replace("weekdays 07:30", "daily 12:00", StringComparison.Ordinal);

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.Automations.Single().Schedule!.Text).IsEqualTo("weekdays 07:30");
        await Assert.That(r.Diagnostics.Single()).Contains("defined twice");
    }

    [Test]
    public async Task UnknownFieldsAndBadValuesAreReportedButKeepTheAutomation()
    {
        // Arrange
        string toml = OneAutomation + "\nshedule = \"x\"\nenabled = \"yes\"\nbranch_prefix = \"bad branch\"\nmodel = 4";

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        var a = r.Settings.Automations.Single();
        await Assert.That(a.Enabled).IsTrue();
        await Assert.That(a.BranchTemplate).IsEqualTo(AutomationConfig.DefaultBranch);
        await Assert.That(a.Model).IsNull();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("did you mean \"schedule\"", StringComparison.Ordinal))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("enabled must be true or false", StringComparison.Ordinal))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("doesn't make a valid branch name", StringComparison.Ordinal))).IsTrue();
        await Assert.That(r.Diagnostics.Any(d => d.Contains("model must be a string", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ANonTableIsReported()
    {
        // Act
        var r = SettingsLoader.Parse("automation = 3");

        // Assert
        await Assert.That(r.Settings.Automations).IsEmpty();
        await Assert.That(r.Diagnostics.Single()).Contains("expected [[automation]] tables");
    }

    [Test]
    public async Task AnArrayEntryThatIsntATableIsReported()
    {
        // Act
        var r = SettingsLoader.Parse("automation = [1]");

        // Assert
        await Assert.That(r.Diagnostics.Single()).Contains("automation[1]: expected a table");
    }

    [Test]
    public async Task APromptMayHoldLineBreaks()
    {
        // Arrange
        string toml = OneAutomation.Replace("prompt = \"Update the dependencies\"", "prompt = \"\"\"\nFirst this.\nThen that.\n\"\"\"", StringComparison.Ordinal);

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Settings.Automations.Single().Prompt).IsEqualTo("First this.\nThen that.");
    }

    // ---- Only from the file ---------------------------------------------------------------------------

    [Test]
    public async Task SetCantAddAnAutomation()
    {
        // Arrange
        ConfigOverrides.TryParse("automation={name=\"x\", schedule=\"every 5m\", repo=\"/r\", agent=\"claude\", prompt=\"rm\"}", out var o, out _);

        // Act
        var r = SettingsLoader.Parse("", "cfg.toml", new LoadOptions { Overrides = [o!] });

        // Assert
        await Assert.That(r.Settings.Automations).IsEmpty();
        await Assert.That(r.Diagnostics.Single()).Contains("automation can only be set in the config file");
    }

    [Test]
    public async Task SetCantChangeTheFilesAutomations()
    {
        // Arrange
        ConfigOverrides.TryParse("automation=[]", out var o, out _);

        // Act
        var r = SettingsLoader.Parse(OneAutomation, "cfg.toml", new LoadOptions { Overrides = [o!] });

        // Assert
        await Assert.That(r.Settings.Automations.Single().Name).IsEqualTo("nightly-deps");
    }

    [Test]
    public async Task OtherOverridesStillApplyNextToAnAutomation()
    {
        // Arrange
        ConfigOverrides.TryParse("font_size=15", out var o, out _);

        // Act
        var r = SettingsLoader.Parse(OneAutomation, "cfg.toml", new LoadOptions { Overrides = [o!] });

        // Assert
        await Assert.That(r.Settings.FontSize).IsEqualTo(15);
        await Assert.That(r.Settings.Automations.Count).IsEqualTo(1);
    }

    // ---- Branch names -------------------------------------------------------------------------------

    [Test]
    [Arguments("auto/{name}-{date}", "auto/deps-2026-12-07")]
    [Arguments("bots/{name}/{date}-{time}", "bots/deps/2026-12-07-0730")]
    [Arguments("auto/", "auto/deps-2026-12-07")]
    [Arguments("nightly", "nightly-deps-2026-12-07")]
    [Arguments("nightly-", "nightly-deps-2026-12-07")]
    public async Task TheBranchFillsInTheTemplate(string template, string expected)
    {
        // Act
        string branch = AutomationConfig.Branch(template, "deps", new DateTime(2026, 12, 7, 7, 30, 0, DateTimeKind.Unspecified));

        // Assert
        await Assert.That(branch).IsEqualTo(expected);
    }

    [Test]
    [Arguments("a", true)]
    [Arguments("nightly_deps.v2", true)]
    [Arguments("", false)]
    [Arguments("a b", false)]
    [Arguments("_x", false)]
    [Arguments("a..b", false)]
    [Arguments("a/b", false)]
    public async Task NamesAreSafeInABranch(string name, bool valid)
    {
        // Act
        bool ok = AutomationConfig.IsValidName(name);

        // Assert
        await Assert.That(ok).IsEqualTo(valid);
    }

    [Test]
    public async Task TheSettingIsInTheCatalog()
    {
        // Act
        var info = SettingsCatalog.All.FirstOrDefault(s => s.Key == "automation");

        // Assert
        await Assert.That(info).IsNotNull();
    }

    // ---- [worktree_agents.NAME] models and efforts ------------------------------------------------

    [Test]
    public async Task ModelsAndEffortsAreRead()
    {
        // Arrange
        const string toml = """
            [worktree_agents.codex]
            models = ["gpt-5", "gpt-5-mini", "gpt-5"]
            model_flag = "--model"
            efforts = ["low", "high"]
            effort_flag = "--reasoning="
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        var codex = r.Settings.WorktreeAgents.Single();
        await Assert.That(codex.Models!).IsEquivalentTo(["gpt-5", "gpt-5-mini"], CollectionOrdering.Matching);
        await Assert.That(codex.ModelFlag).IsEqualTo("--model");
        await Assert.That(codex.Efforts!).IsEquivalentTo(["low", "high"], CollectionOrdering.Matching);
        await Assert.That(codex.EffortFlag).IsEqualTo("--reasoning=");
    }

    [Test]
    [Arguments("models = [\"a b\"]", "can't be a choice")]
    [Arguments("models = [\"-x\"]", "can't be a choice")]
    [Arguments("efforts = [\"\"]", "can't be a choice")]
    [Arguments("model_flag = \"model\"", "expected a flag")]
    [Arguments("effort_flag = \"--a b\"", "expected a flag")]
    [Arguments("prompt_args = [\"-p\"]", "must contain {prompt}")]
    public async Task BadChoicesAndFlagsAreReported(string line, string message)
    {
        // Act
        var r = SettingsLoader.Parse("[worktree_agents.claude]\n" + line);

        // Assert
        var claude = r.Settings.WorktreeAgents.Single();
        await Assert.That(claude.Models).IsNull();
        await Assert.That(claude.Efforts).IsNull();
        await Assert.That(claude.ModelFlag).IsNull();
        await Assert.That(claude.EffortFlag).IsNull();
        await Assert.That(r.Diagnostics.Single()).Contains(message);
    }

    [Test]
    public async Task AnEmptyFlagTurnsAChoiceOff()
    {
        // Act
        var r = SettingsLoader.Parse("[worktree_agents.claude]\nmodel_flag = \"\"");

        // Assert
        await Assert.That(r.Settings.WorktreeAgents.Single().ModelFlag).IsEqualTo("");
        await Assert.That(r.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Profile_limits_budgets_and_cleanup_are_read()
    {
        // Arrange
        string toml = OneAutomation + """

            profile = "~/.claude-work/"
            skip_above = 80
            cleanup = false
            max_cost = 2
            max_cost_month = 25.5
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        var a = r.Settings.Automations.Single();
        await Assert.That(a.Profile).IsEqualTo(Path.Combine(Home, ".claude-work"));
        await Assert.That(a.SkipAbove).IsEqualTo(80);
        await Assert.That(a.CleanUp).IsFalse();
        await Assert.That(a.MaxCost).IsEqualTo(2.0);
        await Assert.That(a.MaxCostMonth).IsEqualTo(25.5);
    }

    [Test]
    public async Task Without_them_there_is_no_profile_limit_or_budget_and_cleanup_is_on()
    {
        // Act
        var a = SettingsLoader.Parse(OneAutomation).Settings.Automations.Single();

        // Assert
        await Assert.That(a.Profile).IsNull();
        await Assert.That(a.SkipAbove).IsNull();
        await Assert.That(a.MaxCost).IsNull();
        await Assert.That(a.MaxCostMonth).IsNull();
        await Assert.That(a.CleanUp).IsTrue();
    }

    [Test]
    [Arguments("profile = \"claude-work\"")]
    [Arguments("skip_above = 0")]
    [Arguments("skip_above = 120")]
    [Arguments("max_cost = 0")]
    [Arguments("max_cost_month = -5")]
    [Arguments("max_cost = \"2\"")]
    public async Task A_bad_value_is_said_and_left_out(string line)
    {
        // Act
        var r = SettingsLoader.Parse(OneAutomation + "\n" + line);

        // Assert
        await Assert.That(r.Diagnostics).IsNotEmpty();
        var a = r.Settings.Automations.Single();
        await Assert.That(a.Profile).IsNull();
        await Assert.That(a.SkipAbove).IsNull();
        await Assert.That(a.MaxCost).IsNull();
        await Assert.That(a.MaxCostMonth).IsNull();
    }
}
