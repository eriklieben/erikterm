using ErikTerm.App.Agents;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>GitHub Copilot CLI profiles: the signed-in account, its labels, the profile folders and resuming from one.</summary>
public class CopilotProfileTests
{
    private const string Config = """
        // User settings belong in settings.json.
        // This file is managed automatically.
        {
          "firstLaunchAt": "2026-09-21T19:47:28.521Z",
          "lastLoggedInUser": { "host": "https://github.com", "login": "octo-cat" },
          "loggedInUsers": [ { "host": "https://github.com", "login": "octo-cat", "kind": "oauth" } ],
        }
        """;

    [Test]
    public async Task The_signed_in_account_is_read_from_config_json_with_its_comments()
    {
        // Act
        string account = CopilotAccount.FromConfig(Config);
        string enterprise = CopilotAccount.FromConfig("""{ "lastLoggedInUser": { "host": "https://ghe.example.com/", "login": "mona" } }""");
        string none = CopilotAccount.FromConfig("""{ "firstLaunchAt": "x" }""");
        string broken = CopilotAccount.FromConfig("{ not json");
        string odd = CopilotAccount.FromConfig("""{ "lastLoggedInUser": { "login": "../../etc" } }""");

        // Assert
        await Assert.That(account).IsEqualTo(":copilot:octo-cat");
        await Assert.That(enterprise).IsEqualTo(":copilot:mona@ghe.example.com");
        await Assert.That(none).IsEqualTo(AgentProfile.Copilot);
        await Assert.That(broken).IsEqualTo(AgentProfile.Copilot);
        await Assert.That(odd).IsEqualTo(AgentProfile.Copilot);
    }

    [Test]
    public async Task The_account_comes_from_COPILOT_HOME_else_the_default_folder()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("erikterm-copilot-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".copilot"));
            Directory.CreateDirectory(Path.Combine(root, ".copilot-work"));
            File.WriteAllText(Path.Combine(root, ".copilot", "config.json"), Config);
            File.WriteAllText(Path.Combine(root, ".copilot-work", "config.json"), """{ "lastLoggedInUser": { "host": "https://github.com", "login": "work-me" } }""");

            // Act
            string standard = CopilotAccount.Profile(null, root);
            string work = CopilotAccount.Profile(Path.Combine(root, ".copilot-work"), root);
            string missing = CopilotAccount.Profile(Path.Combine(root, "nope"), root);

            // Assert
            await Assert.That(standard).IsEqualTo(":copilot:octo-cat");
            await Assert.That(work).IsEqualTo(":copilot:work-me");
            await Assert.That(missing).IsEqualTo(AgentProfile.Copilot);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task Copilot_accounts_are_labelled_and_told_apart_from_Claude_profiles()
    {
        // Assert
        await Assert.That(AgentProfile.Label(":copilot:octo-cat")).IsEqualTo("copilot · octo-cat");
        await Assert.That(AgentProfile.IsCopilot(":copilot:octo-cat")).IsTrue();
        await Assert.That(AgentProfile.IsCopilot(AgentProfile.Copilot)).IsTrue();
        await Assert.That(AgentProfile.IsCopilot("/home/u/.claude-work")).IsFalse();
        await Assert.That(AgentProfile.IsCopilot(null)).IsFalse();
        await Assert.That(ErikTerm.App.Ui.AgentUsageSettingsOverlay.Where(":copilot:octo-cat", "/home/u")).IsEqualTo("GitHub Copilot CLI, octo-cat");
        await Assert.That(AgentProfile.HomeVariable("claude-code")).IsEqualTo("CLAUDE_CONFIG_DIR");
        await Assert.That(AgentProfile.HomeVariable("copilot-cli")).IsEqualTo("COPILOT_HOME");
        await Assert.That(AgentProfile.HomeVariable("codex")).IsNull();
    }

    [Test]
    public async Task Every_profile_folder_is_found_primary_first()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("erikterm-homes-").FullName;
        try
        {
            foreach (var d in new[] { ".copilot/session-state", ".copilot-work/session-state", ".copilot-empty", ".claude/projects", ".claude-temp/projects" })
                Directory.CreateDirectory(Path.Combine(root, d));

            // Act
            var copilot = AgentSessionFiles.Homes(Path.Combine(root, ".copilot"), root, ".copilot", "session-state");
            var moved = AgentSessionFiles.Homes(Path.Combine(root, ".copilot-work"), root, ".copilot", "session-state");
            var claude = AgentSessionFiles.Homes(Path.Combine(root, ".claude"), root, ".claude", "projects");

            // Assert
            await Assert.That(copilot).IsEquivalentTo(new[] { Path.Combine(root, ".copilot"), Path.Combine(root, ".copilot-work") });
            await Assert.That(moved).IsEquivalentTo(new[] { Path.Combine(root, ".copilot-work"), Path.Combine(root, ".copilot") });
            await Assert.That(claude).IsEquivalentTo(new[] { Path.Combine(root, ".claude"), Path.Combine(root, ".claude-temp") });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public async Task A_session_from_another_profile_folder_resumes_with_it_set()
    {
        // Arrange
        var now = DateTime.UtcNow;
        var standard = new PastSession("copilot-cli", "abc-1", "/src/shop", null, null, now, now, "/x");
        var work = standard with { Home = "/home/u/.copilot-work" };
        var claude = new PastSession("claude-code", "def-2", "/src/shop", null, null, now, now, "/y") { Home = "/home/u/.claude-work" };

        // Act
        var plain = WindowAgentSessions.ResumeArgv(standard, ["copilot", "--resume=abc-1"], null, out _);
        var moved = WindowAgentSessions.ResumeArgv(work, ["copilot", "--resume=abc-1"], null, out _);
        var claudeMoved = WindowAgentSessions.ResumeArgv(claude, ["claude", "--resume", "def-2"], null, out _);

        // Assert
        await Assert.That(plain).IsEquivalentTo(new[] { "copilot", "--resume=abc-1" });
        await Assert.That(moved).IsEquivalentTo(new[] { "env", "COPILOT_HOME=/home/u/.copilot-work", "copilot", "--resume=abc-1" });
        await Assert.That(claudeMoved).IsEquivalentTo(new[] { "env", "CLAUDE_CONFIG_DIR=/home/u/.claude-work", "claude", "--resume", "def-2" });
        await Assert.That(AgentSessionText.Agent(work)).IsEqualTo("Copilot (copilot-work)");
        await Assert.That(AgentSessionText.Agent(standard)).IsEqualTo("Copilot");
    }

    [Test]
    public async Task The_catalog_lists_sessions_from_every_profile_folder_with_their_folder()
    {
        // Arrange
        var root = Directory.CreateTempSubdirectory("erikterm-catalog-").FullName;
        try
        {
            foreach (var (home, id) in new[] { (".copilot", "aaa-1"), (".copilot-work", "bbb-2") })
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, home, "session-state", id)).FullName;
                File.WriteAllText(Path.Combine(dir, "workspace.yaml"), $"id: {id}\ncwd: {root}\nname: {id}\ncreated_at: 2026-12-01T10:00:00Z\nupdated_at: 2026-12-01T11:00:00Z\n");
            }
            var catalog = new AgentSessionCatalog([Path.Combine(root, "none")], [Path.Combine(root, ".copilot"), Path.Combine(root, ".copilot-work")]);

            // Act
            var sessions = catalog.Scan();

            // Assert
            await Assert.That(sessions.Single(s => s.Id == "aaa-1").Home).IsNull();
            await Assert.That(sessions.Single(s => s.Id == "bbb-2").Home).IsEqualTo(Path.Combine(root, ".copilot-work"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
