using System.Text.Json;
using ErikTerm.App.Cli;

namespace ErikTerm.Tests;

public class TranscriptForkTests
{
    private static string Record(params (string Id, string Via)[] sessions) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["type"] = "derived-from",
        ["sessionId"] = "me",
        ["sessions"] = sessions.Select(s => new Dictionary<string, string> { ["id"] = s.Id, ["via"] = s.Via }),
    });

    [Test]
    [Arguments("fork", "parent")]
    [Arguments("resume", "parent")]
    [Arguments("compact", null)]
    [Arguments("subprocess", null)]
    public async Task The_parent_is_a_session_whose_totals_carry_on(string via, string? expected)
    {
        // Arrange
        string head = "{\"type\":\"mode\"}\n" + Record(("parent", via)) + "\n{\"cut off";

        // Act
        string? parent = TranscriptFork.Parse(head, "me");

        // Assert
        await Assert.That(parent).IsEqualTo(expected);
    }

    [Test]
    public async Task A_session_resumed_under_its_own_id_has_no_parent()
    {
        // Act
        string? parent = TranscriptFork.Parse(Record(("me", "resume")), "me");

        // Assert
        await Assert.That(parent).IsNull();
    }

    [Test]
    public async Task The_status_line_report_names_the_fork_its_transcript_records()
    {
        // Arrange
        string path = Path.Combine(Path.GetTempPath(), "et-fork-" + Guid.NewGuid().ToString("N") + ".jsonl");
        await File.WriteAllTextAsync(path, Record(("parent", "compact"), ("parent", "fork")) + "\n");
        string json = JsonSerializer.Serialize(new Dictionary<string, string> { ["session_id"] = "me", ["transcript_path"] = path });

        // Act
        var usage = AgentCli.ParseStatusline(json);
        File.Delete(path);

        // Assert
        await Assert.That(usage!.ForkedFrom).IsEqualTo("parent");
    }
}
