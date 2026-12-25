using ErikTerm.App.Automations;
using ErikTerm.App.Cli;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>The pieces around the runner: prompt variables, quiet hours, battery, the new config keys.</summary>
public class AutomationExtrasTests
{
    [Test]
    public async Task Fill_replaces_known_variables_only()
    {
        // Act
        string filled = AutomationPrompt.Fill("{name} since {since}: {x} {unclosed", new Dictionary<string, string> { ["name"] = "deps", ["since"] = "yesterday" });

        // Assert
        await Assert.That(filled).IsEqualTo("deps since yesterday: {x} {unclosed");
    }

    [Test]
    [Arguments("22:00-07:00", 23, 30, true)]
    [Arguments("22:00-07:00", 6, 59, true)]
    [Arguments("22:00-07:00", 7, 0, false)]
    [Arguments("12:00-13:00", 12, 30, true)]
    [Arguments("12:00-13:00", 13, 30, false)]
    public async Task Quiet_hours_may_run_over_midnight(string range, int hour, int minute, bool quiet)
    {
        // Act
        bool inside = AutomationRunner.InQuietHours(AutomationConfig.QuietHours(range)!.Value, new DateTimeOffset(2026, 12, 7, hour, minute, 0, TimeSpan.Zero));

        // Assert
        await Assert.That(inside).IsEqualTo(quiet);
    }

    [Test]
    [Arguments("22:00")]
    [Arguments("25:00-07:00")]
    [Arguments("07:00-07:00")]
    [Arguments("7-8")]
    public async Task A_bad_quiet_hours_range_is_none(string range) =>
        await Assert.That(AutomationConfig.QuietHours(range)).IsNull();

    [Test]
    public async Task Battery_is_read_from_the_power_supplies()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("erikterm-power-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "AC"));
            File.WriteAllText(Path.Combine(root, "AC", "type"), "Mains\n");
            File.WriteAllText(Path.Combine(root, "AC", "online"), "0\n");
            Directory.CreateDirectory(Path.Combine(root, "BAT0"));
            File.WriteAllText(Path.Combine(root, "BAT0", "type"), "Battery\n");
            File.WriteAllText(Path.Combine(root, "BAT0", "status"), "Discharging\n");

            // Act
            bool? unplugged = AutomationPower.Linux(root);
            File.WriteAllText(Path.Combine(root, "AC", "online"), "1\n");
            bool? plugged = AutomationPower.Linux(root);

            // Assert
            await Assert.That(unplugged).IsTrue();
            await Assert.That(plugged).IsFalse();
            await Assert.That(AutomationPower.Mac("Now drawing from 'Battery Power'\n -InternalBattery-0")).IsTrue();
            await Assert.That(AutomationPower.Mac("Now drawing from 'AC Power'")).IsFalse();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task The_new_keys_are_read()
    {
        // Arrange
        const string toml = """
            automation_max_running = 2
            automation_quiet_hours = "22:00-07:00"
            automation_on_battery = false
            automation_digest = "08:00"

            [[automation]]
            name = "reviews"
            trigger = "review-requested"
            repo = "/src/shop"
            agent = "claude"
            prompt = "Review {item_url}"
            when_over = "wait"
            catch_up = true
            on_change = "draft-pr"
            branch_prefix = "review/{item}"

            [[automation]]
            name = "telemetry"
            schedule = "@hourly"
            repo = "/src/shop"
            agent = "claude"
            prompt = "Check"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        var s = r.Settings;
        await Assert.That(s.AutomationMaxRunning).IsEqualTo(2);
        await Assert.That(s.AutomationQuietHours).IsEqualTo("22:00-07:00");
        await Assert.That(s.AutomationOnBattery).IsFalse();
        await Assert.That(s.AutomationDigest).IsEqualTo("08:00");
        var reviews = s.Automations[0];
        await Assert.That(reviews.Schedule).IsNull();
        await Assert.That(reviews.Trigger).IsEqualTo(AutomationTrigger.ReviewRequested);
        await Assert.That(reviews.When).IsEqualTo("on review requests");
        await Assert.That(reviews.WhenOver).IsEqualTo(AutomationWhenOver.Wait);
        await Assert.That(reviews.CatchUp).IsTrue();
        await Assert.That(reviews.OnChange).IsEqualTo(AutomationOnChange.DraftPr);
        await Assert.That(AutomationConfig.Branch(reviews.BranchTemplate, "reviews", new DateTime(2026, 12, 7), 42)).IsEqualTo("review/42");
        await Assert.That(s.Automations[1].Schedule!.Text).IsEqualTo("@hourly");
    }

    [Test]
    [Arguments("[[automation]]\nname = \"x\"\nrepo = \"/r\"\nagent = \"claude\"\nprompt = \"p\"", "needs schedule")]
    [Arguments("[[automation]]\nname = \"x\"\nschedule = \"@hourly\"\nrepo = \"/r\"\nagent = \"claude\"\nprompt = \"p\"\ntrigger = \"push\"", "trigger \"push\" should be")]
    [Arguments("automation_quiet_hours = \"late\"", "automation_quiet_hours")]
    [Arguments("automation_digest = \"8am\"", "automation_digest")]
    public async Task A_wrong_value_is_said(string toml, string said)
    {
        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(string.Join("\n", r.Diagnostics)).Contains(said);
    }

    [Test]
    public async Task With_env_and_digest_are_parsed()
    {
        // Act
        var withEnv = CliParser.Parse(["with-env", "CLAUDE_CONFIG_DIR=C:\\Users\\e\\.claude-work", "--", "claude", "--model", "opus"]).Request;
        var digest = CliParser.Parse(["automation", "digest"]).Request;

        // Assert
        await Assert.That(withEnv.AgentEnvironment!["CLAUDE_CONFIG_DIR"]).IsEqualTo("C:\\Users\\e\\.claude-work");
        await Assert.That(withEnv.Argv!).IsEquivalentTo(new[] { "claude", "--model", "opus" });
        await Assert.That(digest.AutomationAction).IsEqualTo("digest");
        await Assert.That(() => CliParser.Parse(["with-env", "NOEQUALS", "--", "x"])).Throws<CliUsageException>();
        await Assert.That(() => CliParser.Parse(["with-env", "A=b"])).Throws<CliUsageException>();
    }

    [Test]
    public async Task A_prompt_file_is_read_next_to_the_config()
    {
        // Arrange
        var dir = Directory.CreateTempSubdirectory("erikterm-prompts-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "prompts"));
            File.WriteAllText(Path.Combine(dir, "prompts", "telemetry.md"), "# Telemetry\n\nCheck since {since}.\n\n");
            File.WriteAllText(Path.Combine(dir, "prompts", "empty.md"), "  \n");

            // Act
            string? text = AutomationPrompt.Read("prompts/telemetry.md", dir, out var error);
            string? missing = AutomationPrompt.Read("prompts/nope.md", dir, out var missingError);
            string? empty = AutomationPrompt.Read(Path.Combine(dir, "prompts", "empty.md"), null, out var emptyError);

            // Assert
            await Assert.That(text).IsEqualTo("# Telemetry\n\nCheck since {since}.");
            await Assert.That(error).IsNull();
            await Assert.That(missing).IsNull();
            await Assert.That(missingError).IsEqualTo($"prompt_file {Path.Combine(dir, "prompts", "nope.md")} doesn't exist");
            await Assert.That(empty).IsNull();
            await Assert.That(emptyError).EndsWith("is empty");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task Prompt_file_takes_the_place_of_prompt()
    {
        // Arrange
        const string toml = """
            [[automation]]
            name = "telemetry"
            schedule = "@hourly"
            repo = "/src/shop"
            agent = "claude"
            prompt_file = "prompts/telemetry.md"
            """;

        // Act
        var r = SettingsLoader.Parse(toml);
        var both = SettingsLoader.Parse(toml + "\nprompt = \"inline\"");

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        var a = r.Settings.Automations.Single();
        await Assert.That(a.PromptFile).IsEqualTo("prompts/telemetry.md");
        await Assert.That(a.Prompt).IsEqualTo("");
        await Assert.That(string.Join("\n", both.Diagnostics)).Contains("prompt_file is used");
    }

    // ---- on_change and triggers: what runs unattended ------------------------------------------------------------

    [Test]
    public async Task On_change_runs_no_hooks_quotes_no_screen_and_triggers_ten_runs_a_day_unless_set()
    {
        // Arrange
        const string Base = "[[automation]]\nname = \"x\"\ntrigger = \"review-requested\"\nrepo = \"/r\"\nagent = \"claude\"\nprompt = \"p\"\non_change = \"draft-pr\"\n";

        // Act
        var defaults = SettingsLoader.Parse(Base);
        var set = SettingsLoader.Parse(Base + "on_change_hooks = true\non_change_output = true\nmax_triggered_day = 0\n");

        // Assert
        await Assert.That(defaults.Diagnostics).IsEmpty();
        var byDefault = defaults.Settings.Automations.Single();
        await Assert.That(byDefault.OnChangeHooks).IsFalse();
        await Assert.That(byDefault.OnChangeOutput).IsFalse();
        await Assert.That(byDefault.MaxTriggeredDay).IsEqualTo(10);
        await Assert.That(set.Diagnostics).IsEmpty();
        var asSet = set.Settings.Automations.Single();
        await Assert.That(asSet.OnChangeHooks).IsTrue();
        await Assert.That(asSet.OnChangeOutput).IsTrue();
        await Assert.That(asSet.MaxTriggeredDay).IsEqualTo(0);
    }

    [Test]
    [Arguments("max_triggered_day = -1")]
    [Arguments("max_triggered_day = 5000")]
    [Arguments("max_triggered_day = \"many\"")]
    public async Task A_bad_trigger_limit_is_reported_and_the_default_stands(string line)
    {
        // Arrange
        string toml = "[[automation]]\nname = \"x\"\ntrigger = \"assigned\"\nrepo = \"/r\"\nagent = \"claude\"\nprompt = \"p\"\n" + line + "\n";

        // Act
        var r = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(r.Diagnostics.Single()).Contains("max_triggered_day must be a whole number");
        await Assert.That(r.Settings.Automations.Single().MaxTriggeredDay).IsEqualTo(AutomationConfig.DefaultMaxTriggeredDay);
    }

    [Test]
    public async Task On_change_s_commit_and_push_skip_the_hooks_unless_the_automation_asks_for_them()
    {
        // Arrange
        // Act
        string[] commit = ErikTerm.App.Automations.AutomationGit.CommitCommand("/wt", "deps: bump", hooks: false);
        string[] push = ErikTerm.App.Automations.AutomationGit.PushCommand("/wt", "auto/deps", hooks: false);
        string[] commitWithHooks = ErikTerm.App.Automations.AutomationGit.CommitCommand("/wt", "deps: bump", hooks: true);
        string[] pushWithHooks = ErikTerm.App.Automations.AutomationGit.PushCommand("/wt", "auto/deps", hooks: true);

        // Assert
        await Assert.That(commit).IsEquivalentTo(new[] { "git", "-C", "/wt", "commit", "--no-verify", "-m", "deps: bump" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(push).IsEquivalentTo(new[] { "git", "-C", "/wt", "push", "--no-verify", "-u", "origin", "auto/deps" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(commitWithHooks).DoesNotContain("--no-verify");
        await Assert.That(pushWithHooks).DoesNotContain("--no-verify");
    }

    [Test]
    public async Task With_a_hooks_folder_of_the_user_s_own_the_commit_and_push_name_it_and_verify()
    {
        // Arrange
        // Act
        string[] commit = ErikTerm.App.Automations.AutomationGit.CommitCommand("/wt", "deps: bump", hooks: false, ownHooks: "/home/u/.config/git/hooks");
        string[] push = ErikTerm.App.Automations.AutomationGit.PushCommand("/wt", "auto/deps", hooks: false, ownHooks: "/home/u/.config/git/hooks");
        string[] withRepositoryHooks = ErikTerm.App.Automations.AutomationGit.PushCommand("/wt", "auto/deps", hooks: true, ownHooks: "/home/u/.config/git/hooks");

        // Assert: the user's folder by name, so the repository can't put its own in place, and no --no-verify (it would skip the user's hooks too)
        await Assert.That(commit).IsEquivalentTo(new[] { "git", "-C", "/wt", "-c", "core.hooksPath=/home/u/.config/git/hooks", "commit", "-m", "deps: bump" },
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(push).IsEquivalentTo(new[] { "git", "-C", "/wt", "-c", "core.hooksPath=/home/u/.config/git/hooks", "push", "-u", "origin", "auto/deps" },
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(withRepositoryHooks).IsEquivalentTo(new[] { "git", "-C", "/wt", "push", "-u", "origin", "auto/deps" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_draft_pull_request_is_opened_in_origin_s_repository_by_name()
    {
        // Arrange
        // Act
        string[] argv = ErikTerm.App.Automations.AutomationGit.PullRequestCommand("erik/term", "auto/deps", "deps: bump", "body");

        // Assert
        await Assert.That(argv).IsEquivalentTo(new[] { "gh", "pr", "create", "--repo", "erik/term", "--draft", "--head", "auto/deps", "--title", "deps: bump", "--body", "body" },
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("https://github.com/erik/term.git", "erik/term")]
    [Arguments("git@github.com:erik/term.git", "erik/term")]
    [Arguments("https://ghe.example.com/team/shop.git", "ghe.example.com/team/shop")]
    [Arguments("git@ghe.example.com:team/shop", "ghe.example.com/team/shop")]
    [Arguments("ssh://git@ghe.example.com/team/shop.git", "ghe.example.com/team/shop")]
    [Arguments("/srv/git/shop.git", null)]
    [Arguments("https://ghe.example.com/team/--web", null)]
    [Arguments("https://ghe.example.com/a/b/c", null)]
    [Arguments("", null)]
    public async Task Origin_s_address_gives_the_repository_gh_is_pointed_at(string url, string? expected)
    {
        // Arrange
        // Act
        string? repository = ErikTerm.App.Automations.AutomationGit.GhRepository(url);

        // Assert
        await Assert.That(repository).IsEqualTo(expected);
    }
}
