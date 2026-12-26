using System.Text;
using ErikTerm.App.Agents;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// Usage per model: reading Claude Code transcripts and GitHub Copilot CLI events a piece at a time, the Claude price
/// table and the split of a session's total, the ledger's per-model days, the pane's tracker and the texts the views show.
/// All files are small synthetic ones.
/// </summary>
public class AgentModelUsageTests : IDisposable
{
    private static readonly DateOnly Day1 = new(2026, 12, 4), Day2 = new(2026, 12, 5);
    private const long T0 = 1_796_000_000_000;
    private const string Session = "7d1c0a52-1111-4222-8333-944455556666";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("et-models-");

    public void Dispose()
    {
        _dir.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string Assistant(string id, string model, int input, int output, int write = 0, int read = 0) =>
        "{\"type\":\"assistant\",\"message\":{\"id\":\"" + id + "\",\"model\":\"" + model
        + "\",\"content\":[{\"type\":\"text\",\"text\":\"hi \\\"usage\\\"\"}],\"usage\":{\"input_tokens\":" + input
        + ",\"cache_creation_input_tokens\":" + write + ",\"cache_read_input_tokens\":" + read + ",\"output_tokens\":" + output + "}}}";

    private static string UsageRecord(string model, string display, long nanoAiu, double cost, int input = 100, int output = 10, int read = 40) =>
        "{\"type\":\"session.usage_record\",\"data\":{\"usage\":{\"model\":\"" + model + "\",\"modelDisplayName\":\"" + display
        + "\",\"copilotUsage\":{\"totalNanoAiu\":" + nanoAiu + "},\"cost\":" + cost.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ",\"inputTokens\":" + input + ",\"outputTokens\":" + output + ",\"cacheReadTokens\":" + read + ",\"cacheWriteTokens\":0}},\"id\":\"e1\"}";

    private static string Fusion(string model, string? at = null) =>
        "{\"type\":\"session.auto_mode_resolved\",\"data\":{\"chosenModel\":\"" + model + "\",\"selectionReason\":\"Copilot Fusion picked it\"}"
        + (at is null ? "" : ",\"timestamp\":\"" + at + "\"") + "}";

    private string Write(string relative, params string[] lines)
    {
        string path = Path.Combine(_dir.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(lines.Select(l => l + "\n")));
        return path;
    }

    private static void Append(string path, string text) => File.AppendAllText(path, text);

    private static ModelTally Of(ModelUsageSnapshot s, string model) => s.Models.Single(m => m.Model == model);

    // ---- Claude Code transcripts ----------------------------------------------------------------

    [Test]
    public async Task A_response_split_over_several_records_counts_once()
    {
        // Arrange
        string file = Write("t.jsonl",
            Assistant("msg_1", "claude-opus-5-5", 10, 5),
            Assistant("msg_1", "claude-opus-5-5", 10, 50), // the same response, with its final output count
            Assistant("msg_2", "claude-haiku-5-5", 100, 20, 30, 40));
        var reader = new ModelUsageReader(AgentSessionFiles.ClaudeAgent);

        // Act
        var usage = reader.Refresh([file]);

        // Assert
        var opus = Of(usage, "claude-opus-5-5");
        await Assert.That((opus.Calls, opus.Tokens)).IsEqualTo((1, new ModelTokens(10, 50, 0, 0)));
        await Assert.That(Of(usage, "claude-haiku-5-5").Tokens).IsEqualTo(new ModelTokens(100, 20, 30, 40));
    }

    [Test]
    public async Task Synthetic_messages_user_records_and_broken_lines_are_not_models()
    {
        // Arrange
        string file = Write("t.jsonl",
            Assistant("msg_1", "<synthetic>", 0, 0),
            """{"type":"user","message":{"role":"user","content":"what does \"usage\" mean","usage":{"input_tokens":5}}}""",
            """{"type":"assistant","message":{"id":"msg_2","model":"claude-opus-5-5","usage":{"input_tokens":1""",
            Assistant("msg_3", "claude-opus-5-5", 1, 2));
        var reader = new ModelUsageReader(AgentSessionFiles.ClaudeAgent);

        // Act
        var usage = reader.Refresh([file]);

        // Assert
        await Assert.That(usage.Models.Select(m => (m.Model, m.Calls))).IsEquivalentTo([("claude-opus-5-5", 1)]);
    }

    [Test]
    public async Task Only_what_was_written_since_the_last_refresh_is_read()
    {
        // Arrange
        string file = Write("t.jsonl", Assistant("msg_1", "claude-opus-5-5", 10, 5));
        var reader = new ModelUsageReader(AgentSessionFiles.ClaudeAgent);
        reader.Refresh([file]);
        long before = new FileInfo(file).Length;
        string half = Assistant("msg_3", "claude-opus-5-5", 1000, 1000);

        // Act
        Append(file, Assistant("msg_2", "claude-haiku-5-5", 7, 3) + "\n" + half[..20]); // a line still being written
        var meanwhile = reader.Refresh([file]);
        Append(file, half[20..] + "\n");
        var after = reader.Refresh([file]);

        // Assert
        await Assert.That(before).IsGreaterThan(0);
        await Assert.That(meanwhile.Models.Sum(m => m.Calls)).IsEqualTo(2);
        await Assert.That(Of(after, "claude-opus-5-5").Tokens).IsEqualTo(new ModelTokens(1010, 1005, 0, 0));
        await Assert.That(after.Models.Sum(m => m.Calls)).IsEqualTo(3);
    }

    [Test]
    public async Task A_file_that_got_shorter_is_read_again_from_the_start()
    {
        // Arrange
        string file = Write("t.jsonl", Assistant("msg_1", "claude-opus-5-5", 10, 5), Assistant("msg_2", "claude-opus-5-5", 10, 5));
        var reader = new ModelUsageReader(AgentSessionFiles.ClaudeAgent);
        reader.Refresh([file]);

        // Act
        Write("t.jsonl", Assistant("msg_9", "claude-sonnet-5-5", 1, 1));
        var usage = reader.Refresh([file]);

        // Assert
        await Assert.That(usage.Models.Select(m => (m.Model, m.Calls))).IsEquivalentTo([("claude-sonnet-5-5", 1)]);
    }

    [Test]
    public async Task A_line_too_long_to_keep_is_passed_over()
    {
        // Arrange
        var big = new StringBuilder(JsonLinesTail.MaxLineBytes + 10).Append('x', JsonLinesTail.MaxLineBytes + 5).ToString();
        string file = Write("t.jsonl", big, Assistant("msg_1", "claude-opus-5-5", 3, 4));
        var reader = new ModelUsageReader(AgentSessionFiles.ClaudeAgent);

        // Act
        var usage = reader.Refresh([file]);

        // Assert
        await Assert.That(Of(usage, "claude-opus-5-5").Tokens).IsEqualTo(new ModelTokens(3, 4, 0, 0));
    }

    [Test]
    public async Task The_catalog_finds_a_Claude_transcript_and_its_subagents()
    {
        // Arrange
        Write($"claude/projects/-home-me-repo/{Session}.jsonl", Assistant("msg_1", "claude-opus-5-5", 10, 5));
        Write($"claude/projects/-home-me-repo/{Session}/subagents/agent-a1.jsonl",
            Assistant("msg_2", "claude-haiku-5-5", 10, 5), Assistant("msg_1", "claude-opus-5-5", 10, 5)); // the same response seen twice
        Write("claude/projects/-home-me-other/other.jsonl", Assistant("msg_x", "claude-opus-5-5", 999, 999));
        var catalog = new AgentModelUsageCatalog([Path.Combine(_dir.FullName, "claude")], [Path.Combine(_dir.FullName, "copilot")]);

        // Act
        var usage = await catalog.ReadAsync(AgentSessionFiles.ClaudeAgent, Session);

        // Assert
        await Assert.That(usage!.Models.Select(m => (m.Model, m.Calls))).IsEquivalentTo([("claude-opus-5-5", 1), ("claude-haiku-5-5", 1)]);
    }

    [Test]
    public async Task A_session_of_another_profile_is_found_in_that_profiles_folder()
    {
        // Arrange
        Write("claude/projects/-home-me-other/other.jsonl", Assistant("msg_x", "claude-opus-5-5", 999, 999));
        Write($"claude-work/projects/-home-me-repo/{Session}.jsonl", Assistant("msg_1", "claude-haiku-5-5", 10, 5));
        var catalog = new AgentModelUsageCatalog([Path.Combine(_dir.FullName, "claude"), Path.Combine(_dir.FullName, "claude-work")], [Path.Combine(_dir.FullName, "copilot")]);

        // Act
        var usage = await catalog.ReadAsync(AgentSessionFiles.ClaudeAgent, Session);

        // Assert
        await Assert.That(usage!.Models.Select(m => m.Model)).IsEquivalentTo(["claude-haiku-5-5"]);
    }

    [Test]
    public async Task Subagents_use_per_model_is_kept_apart_from_the_main_transcript()
    {
        // Arrange
        Write($"claude/projects/-home-me-repo/{Session}.jsonl", Assistant("msg_1", "claude-opus-5-5", 10, 5), Assistant("msg_2", "claude-opus-5-5", 10, 5));
        Write($"claude/projects/-home-me-repo/{Session}/subagents/agent-a.jsonl", Assistant("msg_3", "claude-haiku-5-5", 100, 1), Assistant("msg_4", "claude-opus-5-5", 1, 1));
        Write($"claude/projects/-home-me-repo/{Session}/subagents/agent-b.jsonl", Assistant("msg_5", "claude-haiku-5-5", 200, 2));
        var catalog = new AgentModelUsageCatalog([Path.Combine(_dir.FullName, "claude")], [Path.Combine(_dir.FullName, "copilot")]);

        // Act
        var usage = catalog.Read(AgentSessionFiles.ClaudeAgent, Session)!;

        // Assert
        var opus = Of(usage, "claude-opus-5-5");
        var haiku = Of(usage, "claude-haiku-5-5");
        await Assert.That((opus.Calls, opus.SubagentCalls, opus.SubagentFiles, opus.SubagentTokens)).IsEqualTo((3, 1, 1, new ModelTokens(1, 1, 0, 0)));
        await Assert.That((haiku.Calls, haiku.SubagentCalls, haiku.SubagentFiles, haiku.SubagentTokens)).IsEqualTo((2, 2, 2, new ModelTokens(300, 3, 0, 0)));
    }

    [Test]
    public async Task A_models_cost_splits_into_main_and_subagents_by_their_tokens()
    {
        // Arrange: Opus 5.5, 1M output tokens of which a quarter by subagents; Haiku 5.5 only in the main transcript
        var usage = new ModelUsageSnapshot([
            new ModelTally("claude-opus-5-5", null, 4, new ModelTokens(0, 1_000_000, 0, 0)) { SubagentCalls = 1, SubagentTokens = new ModelTokens(0, 250_000, 0, 0), SubagentFiles = 1 },
            new ModelTally("claude-haiku-5-5", null, 2, new ModelTokens(0, 1_000_000, 0, 0)),
        ]);

        // Act
        var costs = ModelCosts.Of(AgentSessionFiles.ClaudeAgent, usage, sessionTotalUsd: 4.10);

        // Assert
        await Assert.That(costs[0].SubagentCostUsd!.Value).IsEqualTo(1.0).Within(1e-9);
        await Assert.That((costs[0].SubagentCalls, costs[0].SubagentFiles, costs[0].Tokens.Output)).IsEqualTo((1, 1, 1_000_000L));
        await Assert.That(costs[1].SubagentCostUsd).IsNull();
    }

    [Test]
    public async Task An_unknown_session_or_agent_reads_as_nothing()
    {
        // Arrange
        var catalog = new AgentModelUsageCatalog([Path.Combine(_dir.FullName, "claude")], [Path.Combine(_dir.FullName, "copilot")]);

        // Act
        var missing = catalog.Read(AgentSessionFiles.ClaudeAgent, Session);
        var codex = catalog.Read("codex", Session);

        // Assert
        await Assert.That(missing!.Models.Count).IsEqualTo(0);
        await Assert.That(codex).IsNull();
    }

    // ---- GitHub Copilot CLI events --------------------------------------------------------------

    [Test]
    public async Task Copilot_usage_records_add_up_per_model_with_Fusions_last_pick()
    {
        // Arrange
        Write($"copilot/session-state/{Session}/events.jsonl",
            """{"type":"user.message","data":{"content":"say session.usage_record"}}""",
            Fusion("mai-code-2-flash"),
            UsageRecord("mai-code-2-flash", "MAI Code 2 Flash", 91_372_000, 1.0),
            UsageRecord("mai-code-2-flash", "MAI Code 2 Flash", 8_628_000, 1.0),
            Fusion("gpt-5.4"),
            UsageRecord("gpt-5.4", "GPT-5.4", 2_000_000_000, 0.33));
        var catalog = new AgentModelUsageCatalog([Path.Combine(_dir.FullName, "claude")], [Path.Combine(_dir.FullName, "copilot")]);

        // Act
        var usage = catalog.Read(AgentSessionFiles.CopilotAgent, Session)!;

        // Assert
        var mai = Of(usage, "mai-code-2-flash");
        await Assert.That((mai.DisplayName, mai.Calls, mai.NanoAiu)).IsEqualTo(("MAI Code 2 Flash", 2, 100_000_000d));
        await Assert.That(mai.Tokens).IsEqualTo(new ModelTokens(120, 20, 0, 80)); // input counts the cached tokens: fresh is the rest
        await Assert.That(usage.FusionModel).IsEqualTo("gpt-5.4");
    }

    [Test]
    public async Task Fusion_picks_count_and_a_new_model_is_a_switch_with_its_time()
    {
        // Arrange
        string events = Write("events.jsonl",
            Fusion("mai-code-2-flash", "2026-12-06T15:29:07.585Z"),
            Fusion("mai-code-2-flash", "2026-12-06T15:30:00.000Z"),
            Fusion("gpt-5.4", "2026-12-06T15:31:00.000Z"),
            Fusion("mai-code-2-flash", "2026-12-06T15:32:30.000Z"));
        var reader = new ModelUsageReader(AgentSessionFiles.CopilotAgent);

        // Act
        var fusion = reader.Refresh([events]).Fusion!;

        // Assert
        await Assert.That((fusion.Picks, fusion.Switches)).IsEqualTo((4, 2));
        await Assert.That(fusion.Last).IsEqualTo(new FusionSwitch("gpt-5.4", "mai-code-2-flash", new DateTime(2026, 12, 6, 15, 32, 30, DateTimeKind.Utc)));
        await Assert.That(fusion.Last!.Value.AtUtc!.Value.Kind).IsEqualTo(DateTimeKind.Utc);
    }

    [Test]
    public async Task Only_the_last_Fusion_switches_are_kept_and_the_count_carries_on_across_reads()
    {
        // Arrange
        string events = Write("events.jsonl", [.. Enumerable.Range(0, 15).Select(i => Fusion(i % 2 == 0 ? "a" : "b"))]);
        var reader = new ModelUsageReader(AgentSessionFiles.CopilotAgent);
        reader.Refresh([events]);

        // Act
        Append(events, string.Concat(Enumerable.Range(15, 15).Select(i => Fusion(i % 2 == 0 ? "a" : "b") + "\n")));
        var fusion = reader.Refresh([events]).Fusion!;

        // Assert
        await Assert.That((fusion.Picks, fusion.Switches, fusion.Recent.Count)).IsEqualTo((30, 29, AgentModelUsageCatalog.MaxFusionSwitches));
        await Assert.That(fusion.Last!.Value.AtUtc).IsNull(); // no timestamp in these events
    }

    [Test]
    public async Task A_session_Fusion_never_picked_for_has_no_history()
    {
        // Arrange
        string events = Write("events.jsonl", UsageRecord("gpt-5.4", "GPT-5.4", 1, 1));
        var reader = new ModelUsageReader(AgentSessionFiles.CopilotAgent);

        // Act
        var usage = reader.Refresh([events]);

        // Assert
        await Assert.That(usage.Fusion).IsNull();
    }

    [Test]
    public async Task A_Copilot_session_without_usage_records_takes_its_shutdown_totals()
    {
        // Arrange
        string events = Write("events.jsonl",
            """{"type":"session.shutdown","data":{"accountingSnapshot":{"modelMetrics":{"gpt-5.4":{"requests":{"count":3,"cost":3.0},"usage":{"inputTokens":50,"outputTokens":5,"cacheReadTokens":0,"cacheWriteTokens":0},"totalNanoAiu":300000000}}}}}""");
        var reader = new ModelUsageReader(AgentSessionFiles.CopilotAgent);

        // Act
        var usage = reader.Refresh([events]);

        // Assert
        var gpt = Of(usage, "gpt-5.4");
        await Assert.That((gpt.Calls, gpt.NanoAiu)).IsEqualTo((3, 300_000_000d));
    }

    [Test]
    public async Task Copilot_costs_are_its_credits_in_dollars()
    {
        // Arrange
        var usage = new ModelUsageSnapshot([
            new ModelTally("mai-code-2-flash", "MAI Code 2 Flash", 7, default, 500_400_000),
            new ModelTally("gpt-5.4", null, 2, default, 0),
        ]);

        // Act
        var costs = ModelCosts.Of(AgentSessionFiles.CopilotAgent, usage, sessionTotalUsd: 99);

        // Assert
        await Assert.That(costs[0].CostUsd!.Value).IsEqualTo(0.005004).Within(1e-12);
        await Assert.That((ModelCosts.Cost(costs[0].CostUsd), ModelCosts.Cost(costs[1].CostUsd))).IsEqualTo(("~$0.01", "~$0.00"));
        await Assert.That((costs[0].Subagents, ModelCosts.Where(costs[0]))).IsEqualTo((false, ""));
    }

    // ---- Claude prices and the split ------------------------------------------------------------

    [Test]
    [Arguments("claude-opus-5-5", 4.0)]
    [Arguments("claude-opus-5-5-20261101", 4.0)]
    [Arguments("claude-opus-5-5[1m]", 4.0)]
    [Arguments("us.anthropic.claude-opus-5-5", 4.0)]
    [Arguments("claude-opus-5", 5.0)]
    [Arguments("claude-opus-4-8", 5.0)]
    [Arguments("claude-opus-7", 4.0)]
    [Arguments("claude-haiku-5-5", 0.10)]
    [Arguments("claude-haiku-4-5-20251001", 1.0)]
    [Arguments("claude-sonnet-5-5", 2.0)]
    [Arguments("claude-sonnet-4-6", 3.0)]
    [Arguments("claude-fable-5-2", 8.0)]
    [Arguments("claude-fable-5-1", 10.0)]
    [Arguments("some-gateway-model", 4.0)]
    public async Task A_model_id_finds_its_list_price_by_prefix(string model, double input)
    {
        // Act
        var price = ClaudePrices.For(model);

        // Assert
        await Assert.That(price.Input).IsEqualTo(input);
    }

    [Test]
    [Arguments("claude-opus-5-6", 0.20)]
    [Arguments("claude-opus-5-6[1m]", 0.20)]
    [Arguments("claude-opus-5-5", 0.20)]
    [Arguments("claude-opus-5", 0.50)]
    [Arguments("claude-sonnet-5-6", 0.10)]
    [Arguments("claude-sonnet-5-5", 0.10)]
    [Arguments("claude-sonnet-5", 0.20)]
    public async Task A_point_versions_cache_reads_have_their_own_price(string model, double cacheRead)
    {
        // Act
        var price = ClaudePrices.For(model);

        // Assert
        await Assert.That(price.CacheRead).IsEqualTo(cacheRead);
    }

    [Test]
    [Arguments("{\"ephemeral_5m_input_tokens\":400000,\"ephemeral_1h_input_tokens\":600000}", 600_000L, 0.4 * 5 + 0.6 * 8)]
    [Arguments("{\"ephemeral_1h_input_tokens\":9000000}", 1_000_000L, 8.0)] // never more than all the writes
    [Arguments("{}", 0L, 5.0)]
    [Arguments("null", 0L, 5.0)]
    [Arguments("[1]", 0L, 5.0)]
    public async Task An_hours_cache_writes_cost_more_than_five_minutes(string cacheCreation, long hour, double usd)
    {
        // Arrange
        string file = Write("t.jsonl", "{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"model\":\"claude-opus-5-6\",\"usage\":{\"input_tokens\":0,"
            + "\"cache_creation\":" + cacheCreation + ",\"cache_creation_input_tokens\":1000000,\"output_tokens\":0}}}");
        var usage = new ModelUsageReader(AgentSessionFiles.ClaudeAgent).Refresh([file]);

        // Act
        var costs = ModelCosts.Of(AgentSessionFiles.ClaudeAgent, usage, sessionTotalUsd: null);

        // Assert
        await Assert.That(Of(usage, "claude-opus-5-6").Tokens).IsEqualTo(new ModelTokens(0, 0, 1_000_000, 0) { CacheWrite1h = hour });
        await Assert.That(costs[0].CostUsd!.Value).IsEqualTo(usd).Within(1e-9);
    }

    [Test]
    public async Task The_session_total_is_split_over_the_models_by_list_price_and_adds_up()
    {
        // Arrange: a million output tokens: $20 on Opus 5.5, $0.50 on Haiku 5.5
        var usage = new ModelUsageSnapshot([
            new ModelTally("claude-opus-5-5", null, 10, new ModelTokens(0, 1_000_000, 0, 0)),
            new ModelTally("claude-haiku-5-5", null, 30, new ModelTokens(0, 1_000_000, 0, 0)),
        ]);

        // Act
        var costs = ModelCosts.Of(AgentSessionFiles.ClaudeAgent, usage, sessionTotalUsd: 4.10);

        // Assert
        await Assert.That(costs.Sum(c => c.CostUsd!.Value)).IsEqualTo(4.10).Within(1e-9);
        await Assert.That(costs[0].CostUsd!.Value).IsEqualTo(4.0).Within(1e-9);
        await Assert.That(costs[0].Name).IsEqualTo("Opus 5.5");
        await Assert.That((costs[1].Name, ModelCosts.Cost(costs[1].CostUsd))).IsEqualTo(("Haiku 5.5", "~$0.10"));
    }

    [Test]
    public async Task Without_a_total_a_Claude_model_costs_its_list_price()
    {
        // Arrange
        var usage = new ModelUsageSnapshot([new ModelTally("claude-sonnet-5-5", null, 1, new ModelTokens(1_000_000, 0, 1_000_000, 1_000_000))]);

        // Act
        var costs = ModelCosts.Of(AgentSessionFiles.ClaudeAgent, usage, sessionTotalUsd: null);

        // Assert
        await Assert.That(costs[0].CostUsd!.Value).IsEqualTo(2 + 2.5 + 0.10).Within(1e-9);
    }

    [Test]
    [Arguments("claude-opus-5-5", null, "Opus 5.5")]
    [Arguments("claude-haiku-4-5-20251001", null, "Haiku 4.5")]
    [Arguments("claude-opus-5-5[1m]", null, "Opus 5.5")]
    [Arguments("claude-fable-5", null, "Fable 5")]
    [Arguments("claude-3-5-sonnet-20241022", null, "claude-3-5-sonnet-20241022")]
    [Arguments("mai-code-2-flash", "MAI Code 2 Flash", "MAI Code 2 Flash")]
    [Arguments("gpt-5.4", null, "gpt-5.4")]
    public async Task Model_names_read_as_the_agents_show_them(string model, string? display, string expected)
    {
        // Act
        string name = ModelCosts.Name(model, display);

        // Assert
        await Assert.That(name).IsEqualTo(expected);
    }

    // ---- Ledger ---------------------------------------------------------------------------------

    private const string Claude = AgentSessionFiles.ClaudeAgent;

    private static string K(string model) => AgentCostLedger.ModelKey(Claude, model);

    private static List<ModelCost> Costs(params (string Model, double Cost)[] models) =>
        [.. models.Select(m => new ModelCost(m.Model, m.Model, m.Cost, 1))];

    [Test]
    public async Task Per_model_costs_add_only_what_is_new_for_a_session_the_status_line_reported()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", new AgentCostReport(1.0, null, null), Day1, T0, 0);

        // Act
        bool unknown = ledger.RecordModels("s2", Claude, Costs(("claude-opus-5-5", 5)), Day1, 0);
        ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 0.8), ("claude-haiku-5-5", 0.2)), Day1, 0);
        ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 0.8), ("claude-haiku-5-5", 0.2)), Day1, 1); // the same again
        ledger.Record("s1", new AgentCostReport(2.0, null, null), Day2, T0, 2);
        ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 1.5), ("claude-haiku-5-5", 0.5)), Day2, 2);

        // Assert
        await Assert.That(unknown).IsFalse();
        var day1 = ledger.ModelsBetween(Day1, Day1);
        await Assert.That(day1[K("claude-opus-5-5")]).IsEqualTo(0.8).Within(1e-9);
        var both = ledger.ModelsBetween(Day1, Day2);
        await Assert.That(both[K("claude-opus-5-5")]).IsEqualTo(1.5).Within(1e-9);
        await Assert.That(both[K("claude-haiku-5-5")]).IsEqualTo(0.5).Within(1e-9);
    }

    [Test]
    public async Task A_share_that_moved_between_models_adds_nothing_without_new_spend()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", new AgentCostReport(1.0, null, null), Day1, T0, 0);
        ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 0.9), ("claude-haiku-5-5", 0.1)), Day1, 0);

        // Act: the same total, but the split moved
        bool added = ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 0.7), ("claude-haiku-5-5", 0.3)), Day1, 1);

        // Assert
        await Assert.That(added).IsFalse();
        await Assert.That(ledger.ModelsBetween(Day1, Day1).Values.Sum()).IsEqualTo(1.0).Within(1e-9);
    }

    [Test]
    public async Task Models_read_lower_and_higher_by_turns_never_add_more_than_the_session_spent()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", new AgentCostReport(100, null, null), Day1, T0, 0);

        // Act: a list price while the status line's total is unknown, then the total, again and again
        for (int i = 0; i < 5; i++)
        {
            ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 40)), Day1, i);
            ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 100)), Day1, i);
        }

        // Assert
        await Assert.That(ledger.ModelsBetween(Day1, Day1)[K("claude-opus-5-5")]).IsEqualTo(100).Within(1e-9);
    }

    [Test]
    public async Task A_sessions_earlier_spend_is_not_counted_again_in_the_next_days_models()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", new AgentCostReport(50, null, null), Day1, T0, 0);
        ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 50)), Day1, 0);

        // Act
        ledger.Record("s1", new AgentCostReport(53, null, null), Day2, T0, 1);
        ledger.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 51), ("claude-haiku-5-5", 2)), Day2, 1);

        // Assert
        var day2 = ledger.ModelsBetween(Day2, Day2);
        await Assert.That(day2[K("claude-opus-5-5")]).IsEqualTo(1).Within(1e-9);
        await Assert.That(day2[K("claude-haiku-5-5")]).IsEqualTo(2).Within(1e-9);
    }

    [Test]
    public async Task Per_model_totals_survive_a_restart_without_counting_twice()
    {
        // Arrange
        string path = Path.Combine(_dir.FullName, AgentCostLedger.FileName);
        var first = new AgentCostLedger();
        first.Record("s1", new AgentCostReport(1.0, null, null), Day1, T0, 0);
        first.RecordModels("s1", Claude, Costs(("gpt-5.4", 1.0)), Day1, 0);
        first.Save(path, Day1, T0);

        // Act
        var second = AgentCostLedger.Load(path);
        second.Record("s1", new AgentCostReport(1.5, null, null), Day1, T0, 0);
        second.RecordModels("s1", Claude, Costs(("gpt-5.4", 1.5)), Day1, 0);
        second.Save(path, Day1, T0);
        var loaded = AgentCostLedger.Load(path);

        // Assert
        await Assert.That(loaded.ModelsBetween(Day1, Day1)[K("gpt-5.4")]).IsEqualTo(1.5);
    }

    [Test]
    public async Task Two_processes_add_up_their_per_model_costs()
    {
        // Arrange
        string path = Path.Combine(_dir.FullName, AgentCostLedger.FileName);
        var a = new AgentCostLedger();
        var b = new AgentCostLedger();
        a.Record("s1", new AgentCostReport(1.0, null, null), Day1, T0, 0);
        b.Record("s2", new AgentCostReport(2.0, null, null), Day1, T0, 0);
        a.RecordModels("s1", Claude, Costs(("claude-opus-5-5", 1.0)), Day1, 0);
        b.RecordModels("s2", Claude, Costs(("claude-opus-5-5", 2.0)), Day1, 0);

        // Act
        a.Save(path, Day1, T0);
        b.Save(path, Day1, T0);
        var loaded = AgentCostLedger.Load(path);

        // Assert
        await Assert.That(loaded.ModelsBetween(Day1, Day1)[K("claude-opus-5-5")]).IsEqualTo(3.0).Within(1e-9);
    }

    [Test]
    public async Task Days_without_per_model_costs_are_written_as_before_and_old_files_load()
    {
        // Arrange
        string path = Path.Combine(_dir.FullName, AgentCostLedger.FileName);
        File.WriteAllText(path, """{"version":1,"days":[{"day":"2026-12-04","cost_usd":2.5,"duration_ms":0,"api_duration_ms":0,"sessions":1}],"sessions":[{"id":"s1","cost_usd":2.5,"duration_ms":0,"api_duration_ms":0,"day":"2026-12-04","seen":1796000000000}]}""");
        var ledger = AgentCostLedger.Load(path);

        // Act
        ledger.Record("s1", new AgentCostReport(3.0, null, null), Day1, T0, 0);
        ledger.Save(path, Day1, T0);
        string json = File.ReadAllText(path);

        // Assert
        await Assert.That(json).DoesNotContain("models");
        await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(3.0).Within(1e-9);
        await Assert.That(ledger.ModelsBetween(Day1, Day1).Count).IsEqualTo(0);
    }

    [Test]
    public async Task Bad_per_model_amounts_in_the_file_are_dropped()
    {
        // Arrange
        string path = Path.Combine(_dir.FullName, AgentCostLedger.FileName);
        File.WriteAllText(path, """{"version":1,"days":[{"day":"2026-12-04","cost_usd":2.5,"duration_ms":0,"api_duration_ms":0,"sessions":1,"models":{"claude-code/good":{"cost_usd":1.5},"claude-code/bad":{"cost_usd":-3},"":{"cost_usd":1},"no-agent":{"cost_usd":1}}}],"sessions":[]}""");

        // Act
        var ledger = AgentCostLedger.Load(path);

        // Assert
        await Assert.That(ledger.ModelsBetween(Day1, Day1).Keys).IsEquivalentTo([K("good")]);
        await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(2.5).Within(1e-9);
    }

    [Test]
    public async Task A_full_ledger_with_models_every_day_fits_in_the_file()
    {
        // Arrange
        string path = Path.Combine(_dir.FullName, AgentCostLedger.FileName);
        var ledger = new AgentCostLedger();
        for (int i = 0; i < AgentCostLedger.KeepDays; i++)
        {
            string id = $"session-{Guid.NewGuid():N}";
            var day = Day2.AddDays(-i);
            ledger.Record(id, new AgentCostReport(1235.06, 3_600_000, 1_800_000), day, T0 - i, 0);
            ledger.RecordModels(id, Claude, Costs(("claude-opus-5-5", 1000), ("claude-haiku-5-5", 34.56), ("claude-sonnet-5-5", 200), ("gpt-5.4", 0.5)), day, 0);
        }

        // Act
        ledger.Save(path, Day2, T0);
        var loaded = AgentCostLedger.Load(path);

        // Assert
        var oldest = Day2.AddDays(1 - AgentCostLedger.KeepDays);
        await Assert.That(loaded.ModelsBetween(oldest, oldest)[K("claude-opus-5-5")]).IsEqualTo(1000).Within(1e-9);
    }

    // ---- Views ----------------------------------------------------------------------------------

    private const string Copilot = AgentSessionFiles.CopilotAgent;

    private static AgentUsageView ByModel(params AgentModelLine[] models) =>
        new([], default, default, new double[7], Day1, [], DateTimeOffset.UnixEpoch, Models: [.. models]);

    private static string Text(AgentModelRow r) =>
        $"{(r.Agent ? "# " : "")}{r.Name}:{r.Cost}:{r.Share.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";

    [Test]
    [Arguments("Month", "# Claude Code:$12:0.968", "Opus 5.5:~$12:0.96", "Haiku 5.5:~$0.10:0.008", "# Copilot CLI:~$0.40:0.032", "Sonnet 5.5:~$0.40:0.032")]
    [Arguments("Week", "# Claude Code:$3.20:1", "Opus 5.5:~$3.10:0.969", "Haiku 5.5:~$0.10:0.031")]
    [Arguments("Today", "# Copilot CLI:~$0.50:0.543", "Sonnet 5.5:~$0.50:0.543", "# Claude Code:$0.42:0.457", "Opus 5.5:~$0.42:0.457")]
    public async Task The_panel_groups_the_periods_models_under_their_agent(string period, params string[] expected)
    {
        // Arrange: Copilot CLI ran a Claude model too
        var view = ByModel(
            new AgentModelLine(Claude, "claude-haiku-5-5", 0, 0.1, 0.1),
            new AgentModelLine(Claude, "claude-opus-5-5", 0.42, 3.1, 12),
            new AgentModelLine(Copilot, "claude-sonnet-5-5", 0.5, 0, 0.4));

        // Act
        var rows = AgentUsageOverlay.ModelRows(view, Enum.Parse<ModelPeriod>(period), out int more);

        // Assert
        await Assert.That(more).IsEqualTo(0);
        await Assert.That(rows.Select(Text)).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task What_no_model_is_known_for_has_its_own_row_so_the_rows_add_up_to_the_cost()
    {
        // Arrange: 20 this month of which 5 without a model; today all of it has one
        var view = ByModel(new AgentModelLine(Claude, "claude-opus-5-5", 2, 15, 15)) with
        {
            TodayTotals = new AgentCostTotals(2, 0, 0, 1), WeekTotals = new AgentCostTotals(15, 0, 0, 1), MonthTotals = new AgentCostTotals(20, 0, 0, 2),
        };

        // Act
        var month = AgentUsageOverlay.ModelRows(view, ModelPeriod.Month, out _);
        var today = AgentUsageOverlay.ModelRows(view, ModelPeriod.Today, out _);

        // Assert
        await Assert.That(month.Select(Text)).IsEquivalentTo(["# Claude Code:$15:0.75", "Opus 5.5:~$15:0.75", "# Unknown model:$5.00:0.25"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(today.Select(r => r.Name)).DoesNotContain(AgentUsageOverlay.UnknownModel);
    }

    [Test]
    public async Task Past_five_models_of_an_agent_the_panel_says_how_many_more_and_an_empty_period_says_so()
    {
        // Arrange
        var many = ByModel([.. Enumerable.Range(1, 8).Select(i => new AgentModelLine(Copilot, $"m{i}", 0, 0, i))]);

        // Act
        var rows = AgentUsageOverlay.ModelRows(many, ModelPeriod.Month, out int more);
        var today = AgentUsageOverlay.ModelRows(many, ModelPeriod.Today, out int moreToday);

        // Assert
        await Assert.That((rows.Count, more)).IsEqualTo((1 + AgentUsageOverlay.MaxModelLines, 3));
        await Assert.That(rows[1].Model).IsEqualTo("m8");
        await Assert.That(AgentUsageOverlay.ModelNote(rows.Count, more, ModelPeriod.Month)).IsEqualTo("3 more models");
        await Assert.That((today.Count, moreToday)).IsEqualTo((0, 0));
        await Assert.That(AgentUsageOverlay.ModelNote(0, 0, ModelPeriod.Today)).IsEqualTo("Nothing recorded today");
        await Assert.That(AgentUsageOverlay.ModelNote(3, 0, ModelPeriod.Month)).IsNull();
    }

    [Test]
    public async Task The_ledger_keeps_each_models_name_as_its_agent_shows_it()
    {
        // Arrange
        string path = Path.Combine(_dir.FullName, AgentCostLedger.FileName);
        var ledger = new AgentCostLedger();
        ledger.Record("c1", new AgentCostReport(0.5, null, null), Day1, T0, 0);
        var costs = new List<ModelCost> { new("claude-sonnet-5-5", "Claude Sonnet 5.5", 0.3, 1), new("gpt-5.4", "GPT-5.4", 0.2, 1) };

        // Act
        ledger.RecordModels("c1", Copilot, costs, Day1, 0);
        ledger.Save(path, Day1, T0);
        var loaded = AgentCostLedger.Load(path);

        // Assert
        await Assert.That(loaded.ModelName("copilot-cli/claude-sonnet-5-5")).IsEqualTo("Claude Sonnet 5.5");
        await Assert.That(loaded.ModelName("copilot-cli/gpt-5.4")).IsEqualTo("GPT-5.4");
        await Assert.That(loaded.ModelName("claude-code/claude-sonnet-5-5")).IsNull();
    }

    [Test]
    public async Task The_panel_shows_the_name_the_agent_gave_a_model()
    {
        // Arrange
        var view = ByModel(new AgentModelLine(Copilot, "gpt-5.4", 1, 1, 1) { Name = "GPT-5.4" }, new AgentModelLine(Claude, "claude-opus-5-5", 1, 1, 1));

        // Act
        var rows = AgentUsageOverlay.ModelRows(view, ModelPeriod.Today, out _);

        // Assert
        await Assert.That(rows.Where(r => !r.Agent).Select(r => r.Name)).IsEquivalentTo(["Opus 5.5", "GPT-5.4"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_same_model_under_two_agents_is_kept_apart_in_the_ledger()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", new AgentCostReport(1.0, null, null), Day1, T0, 0);
        ledger.Record("c1", new AgentCostReport(0.5, null, null), Day1, T0, 0);

        // Act
        ledger.RecordModels("s1", Claude, Costs(("claude-sonnet-5-5", 1.0)), Day1, 0);
        ledger.RecordModels("c1", Copilot, Costs(("claude-sonnet-5-5", 0.5)), Day1, 0);
        var day = ledger.ModelsBetween(Day1, Day1);

        // Assert
        await Assert.That(day[AgentCostLedger.ModelKey(Claude, "claude-sonnet-5-5")]).IsEqualTo(1.0);
        await Assert.That(day["copilot-cli/claude-sonnet-5-5"]).IsEqualTo(0.5);
        await Assert.That(AgentCostLedger.SplitKey("copilot-cli/claude-sonnet-5-5")).IsEqualTo(("copilot-cli", "claude-sonnet-5-5"));
        await Assert.That(AgentCostLedger.SplitKey("claude-sonnet-5-5")).IsNull();
    }

    [Test]
    public async Task The_period_cycles_from_this_month_through_today_and_the_week()
    {
        // Act
        var order = new List<ModelPeriod> { ModelPeriod.Month };
        for (int i = 0; i < 3; i++) order.Add(AgentUsageOverlay.Next(order[^1]));

        // Assert
        await Assert.That(order).IsEquivalentTo([ModelPeriod.Month, ModelPeriod.Today, ModelPeriod.Week, ModelPeriod.Month],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(order.Take(3).Select(AgentUsageOverlay.PeriodTitle))
            .IsEquivalentTo(["By model · this month", "By model · today", "By model · last 7 days"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_panel_opens_on_this_month_and_a_click_elsewhere_than_the_title_is_not_taken()
    {
        // Arrange
        var overlay = new AgentUsageOverlay();
        var view = new AgentUsageView([], default, default, new double[7], Day1, [], DateTimeOffset.UnixEpoch);
        overlay.Open(new Theme(), view, 0);
        overlay.NextPeriod();

        // Act
        bool taken = overlay.Click(10, 10); // not drawn yet: no title to click
        overlay.Close(0);
        overlay.Open(new Theme(), view, 0);

        // Assert
        await Assert.That(taken).IsFalse();
        await Assert.That(overlay.Period).IsEqualTo(ModelPeriod.Month);
    }

    [Test]
    [Arguments("Month", 14)]
    [Arguments("Today", 7)]
    [Arguments("Week", 7)]
    public async Task The_bars_show_the_months_days_for_this_month_and_a_week_otherwise(string period, int bars)
    {
        // Arrange
        var view = new AgentUsageView([], default, default, new double[7], Day1, [], DateTimeOffset.UnixEpoch, MonthDays: new double[14]);

        // Act
        var days = AgentUsageOverlay.BarDays(view, Enum.Parse<ModelPeriod>(period));

        // Assert
        await Assert.That(days.Length).IsEqualTo(bars);
    }

    [Test]
    [Arguments(1, false, true, "1")]
    [Arguments(13, false, true, "")]
    [Arguments(10, false, true, "10")]
    [Arguments(13, true, true, "13")]
    [Arguments(13, false, false, "13")]
    public async Task Narrow_month_bars_label_every_fifth_day_and_today(int day, bool today, bool narrow, string expected)
    {
        // Act
        string label = AgentUsageOverlay.DayName(new DateOnly(2026, 12, day), 14, today, narrow);

        // Assert
        await Assert.That(label).IsEqualTo(expected);
    }

    // ---- Model colours ----------------------------------------------------------------------------

    [Test]
    [Arguments("claude-sonnet-5-5", 0)]
    [Arguments("claude-opus-5-5", 1)]
    [Arguments("claude-opus-4-8", 1)]
    [Arguments("claude-fable-5-2", 2)]
    [Arguments("claude-haiku-5-5", 3)]
    public async Task Claude_families_have_their_own_colour(string model, int slot)
    {
        // Arrange
        var map = new ModelColorMap();

        // Act
        int got = map.Slot(model, 9);

        // Assert
        await Assert.That(got).IsEqualTo(slot);
    }

    [Test]
    public async Task Other_models_take_red_only_when_every_other_colour_is_taken()
    {
        // Arrange
        var map = new ModelColorMap();

        // Act: five models for the five places after the families'
        int[] slots = [.. Enumerable.Range(0, 5).Select(i => map.Slot($"model-{i}", 9))];

        // Assert
        await Assert.That(slots.Take(4)).DoesNotContain(ModelColorMap.RedSlot);
        await Assert.That(slots[4]).IsEqualTo(ModelColorMap.RedSlot);
    }

    [Test]
    public async Task Other_models_each_get_a_colour_of_their_own_and_keep_it()
    {
        // Arrange
        var map = new ModelColorMap();
        string[] models = ["gpt-5.4", "mai-code-2-flash", "gpt-6.2-sol", "gemini-3-pro", "grok-4"];

        // Act
        int[] slots = [.. models.Select(m => map.Slot(m, 9))];
        int again = map.Slot("GPT-5.4", 9);
        int sixth = map.Slot("o4-mini", 9);

        // Assert: five places after the families' four, one each; a sixth model has to share
        await Assert.That(slots.Distinct().Count()).IsEqualTo(5);
        await Assert.That(slots.All(s => s is >= ModelColorMap.FamilySlots and < 9)).IsTrue();
        await Assert.That(again).IsEqualTo(slots[0]); // the same every time, whatever the case
        await Assert.That(sixth is >= ModelColorMap.FamilySlots and < 9).IsTrue();
    }

    [Test]
    public async Task A_models_colour_comes_from_the_theme()
    {
        // Arrange
        var map = new ModelColorMap();
        var th = new Theme { ModelPalette = [1, 2, 3, 4, 5, 6, 7, 8, 9] };

        // Act
        uint opus = ModelSwatch.Color(th, "claude-opus-5-5", map);
        uint gpt = ModelSwatch.Color(th, "gpt-5.4", map);

        // Assert
        await Assert.That(opus).IsEqualTo(2u);
        await Assert.That(gpt).IsEqualTo(th.ModelPalette[map.Slot("gpt-5.4", 9)]);
        await Assert.That(ModelSwatch.Color(new Theme { Accent = 0xABCDEF }, "gpt-5.4", map)).IsEqualTo(0xABCDEFu); // no palette: the accent
    }

    [Test]
    public async Task The_theme_takes_the_model_colours_from_the_schemes_ansi_colours()
    {
        // Arrange
        var scheme = ColorSchemes.All[0];

        // Act
        var th = Theme.From(new Settings(), scheme, 1);

        // Assert: blue, magenta, yellow and green for Claude, then cyan, red and three mixed from them
        var a = scheme.Ansi;
        await Assert.That(th.ModelPalette.Length).IsEqualTo(9);
        await Assert.That(th.ModelPalette.Take(6)).IsEquivalentTo([a[4], a[5], a[3], a[2], a[6], a[1]],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(th.ModelPalette.Distinct().Count()).IsGreaterThanOrEqualTo(8);
    }

    [Test]
    public async Task The_expanded_box_has_a_row_per_model_line()
    {
        // Arrange
        var widths = new AgentBoxWidths(100, 40, 40, 0, Models: 80, ModelRows: 3);

        // Act
        int expanded = AgentCornerBox.Rows(AgentBoxShape.Expanded, in widths, bar: false);
        int collapsed = AgentCornerBox.Rows(AgentBoxShape.Collapsed, in widths, bar: false);

        // Assert
        await Assert.That((expanded, collapsed)).IsEqualTo((6, 1));
    }

    private static readonly Func<string, string> Plain = id => id;

    [Test]
    public async Task The_box_lines_fold_past_four_models_and_unfold_on_request()
    {
        // Arrange
        var four = Costs(("a", 5), ("b", 4), ("c", 3), ("d", 2));
        var six = Costs(("a", 5), ("b", 4), ("c", 3), ("d", 2), ("e", 1), ("f", 0.5));

        // Act
        var all = AgentModelTracker.BoxLines(four, null, Plain);
        var folded = AgentModelTracker.BoxLines(six, null, Plain);
        var unfolded = AgentModelTracker.BoxLines(six, null, Plain, unfolded: true);

        // Assert
        await Assert.That(all.Select(l => l.Text)).IsEquivalentTo(["a · ~$5.00", "b · ~$4.00", "c · ~$3.00", "d · ~$2.00"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(folded.Select(l => (l.Kind, l.Text))).IsEquivalentTo(
            [(BoxLineKind.Model, "a · ~$5.00"), (BoxLineKind.Model, "b · ~$4.00"), (BoxLineKind.Model, "c · ~$3.00"), (BoxLineKind.More, "+3 more")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(unfolded.Length).IsEqualTo(7);
        await Assert.That((unfolded[^1].Kind, unfolded[^1].Text)).IsEqualTo((BoxLineKind.More, "show fewer"));
        await Assert.That(folded[0].Model).IsEqualTo("a");
    }

    [Test]
    public async Task A_single_model_has_no_box_lines_but_Fusions_last_switch_shows()
    {
        // Arrange
        var at = new DateTime(2026, 12, 6, 9, 12, 0, DateTimeKind.Utc);
        var fusion = new FusionHistory(3, 1, [new FusionSwitch("mai-code-2-flash", "gpt-5.4", at)]);
        var one = Costs(("gpt-5.4", 1));

        // Act
        var plain = AgentModelTracker.BoxLines(one, null, Plain);
        var withFusion = AgentModelTracker.BoxLines(one, fusion, id => id == "gpt-5.4" ? "GPT-5.4" : id);
        var picksOnly = AgentModelTracker.BoxLines(one, new FusionHistory(2, 0, []), Plain);

        // Assert
        await Assert.That(plain).IsEmpty();
        await Assert.That(picksOnly).IsEmpty();
        string clock = at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        await Assert.That(withFusion).IsEquivalentTo([new BoxModelLine(BoxLineKind.Fusion, "Fusion → GPT-5.4 · " + clock)]);
    }

    [Test]
    public async Task Claude_models_say_where_they_ran()
    {
        // Arrange
        var main = new ModelCost("m", "Opus 5.5", 1, 40, Subagents: true);
        var both = new ModelCost("m", "Opus 5.5", 1, 43, 0.1, SubagentCalls: 3, SubagentFiles: 2, Subagents: true);
        var subagent = new ModelCost("m", "Haiku 5.5", 1, 3, 1, SubagentCalls: 3, SubagentFiles: 1, Subagents: true);
        var copilot = new ModelCost("m", "GPT-5.4", 1, 7);

        // Act
        string[] where = [.. new[] { main, both, subagent, copilot }.Select(ModelCosts.Where)];

        // Assert
        await Assert.That(where).IsEquivalentTo(["main", "main · 2 subagents", "1 subagent", ""], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_details_tell_the_tokens_and_the_answers_or_calls()
    {
        // Arrange
        var claude = new ModelCost("m", "Opus 5.5", 1, 43, 0.1, SubagentCalls: 3, SubagentFiles: 2,
            Tokens: new ModelTokens(1_000, 34_000, 200_000, 1_000_000), Subagents: true);
        var copilot = new ModelCost("m", "GPT-5.4", 1, 1, Tokens: new ModelTokens(950, 12_345_678, 0, 0));

        // Act
        string c = ModelCosts.Usage(claude), g = ModelCosts.Usage(copilot);

        // Assert
        await Assert.That(c).IsEqualTo("1.2M in · 34k out · main: 40 answers · subagents: 3 answers");
        await Assert.That(g).IsEqualTo("950 in · 12M out · 1 call");
    }

    [Test]
    public async Task The_switches_line_names_the_last_picks_and_counts_them_all()
    {
        // Arrange
        var t = new DateTime(2026, 12, 6, 9, 12, 0, DateTimeKind.Utc);
        var fusion = new FusionHistory(9, 4, [
            new FusionSwitch(null, "a", t), new FusionSwitch("a", "b", t.AddMinutes(10)),
            new FusionSwitch("b", "a", t.AddMinutes(20)), new FusionSwitch("a", "gpt-5.4", null),
        ]);
        string Clock(DateTime d) => d.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        // Act
        string? line = ModelCosts.Switches(fusion, id => id.ToUpperInvariant());

        // Assert
        await Assert.That(line).IsEqualTo($"Fusion picked B at {Clock(t.AddMinutes(10))}, A at {Clock(t.AddMinutes(20))}, GPT-5.4 (4 switches)");
        await Assert.That(ModelCosts.Switches(new FusionHistory(2, 0, []), id => id)).IsNull();
        await Assert.That(ModelCosts.Switches(null, id => id)).IsNull();
    }

    [Test]
    public async Task The_session_details_list_each_model_with_its_share_and_then_the_switches()
    {
        // Arrange
        var models = new List<ModelCost>
        {
            new("claude-opus-5-5", "Opus 5.5", 3, 10, Tokens: new ModelTokens(100, 10, 0, 0), Subagents: true),
            new("claude-haiku-5-5", "Haiku 5.5", 1, 4, 1, SubagentCalls: 4, SubagentFiles: 1, Tokens: new ModelTokens(50, 5, 0, 0), Subagents: true),
        };

        // Act
        var lines = AgentSessionsOverlay.ModelLines(models, "Fusion picked x (1 switch)");
        var none = AgentSessionsOverlay.ModelLines([], null);

        // Assert
        await Assert.That(lines.Select(l => (l.Label, l.Value, l.Model, l.Share, l.Cost))).IsEquivalentTo(
            [("By model", "Opus 5.5", (string?)"claude-opus-5-5", 0.75, "~$3.00"), ("", "Haiku 5.5", "claude-haiku-5-5", 0.25, "~$1.00"),
             ("Switches", "Fusion picked x (1 switch)", null, 0, "")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(lines[1].Detail).IsEqualTo("50 in · 5 out · subagents: 4 answers");
        await Assert.That(none).IsEmpty();
    }

    // ---- The pane's tracker ---------------------------------------------------------------------

    private sealed class FakeRead
    {
        public readonly List<(string Agent, string Id)> Calls = [];
        public ModelUsageSnapshot? Answer = ModelUsageSnapshot.Empty;

        public Task<ModelUsageSnapshot?> Read(string agent, string id)
        {
            Calls.Add((agent, id));
            return Task.FromResult(Answer);
        }
    }

    private static AgentPane CopilotPane() =>
        new() { Definition = AgentCatalog.Copilot, Usage = new AgentUsage("auto", 0.01, null, null, null, Session) };

    [Test]
    public async Task The_tracker_reads_the_session_and_takes_what_it_found()
    {
        // Arrange
        var at = new DateTime(2026, 12, 6, 9, 12, 0, DateTimeKind.Utc);
        var read = new FakeRead { Answer = new ModelUsageSnapshot([new ModelTally("mai-code-2-flash", "MAI Code 2 Flash", 1, default, 1e9)], "mai-code-2-flash") };
        var tracker = new AgentModelTracker(read.Read);
        var a = CopilotPane();
        tracker.Poll(a, false, 0); // starts the read
        tracker.Poll(a, false, 400); // takes it

        // Act
        read.Answer = new ModelUsageSnapshot([
            new ModelTally("gpt-5.4", "GPT-5.4", 1, default, 2e9),
            new ModelTally("mai-code-2-flash", "MAI Code 2 Flash", 1, default, 1e9),
        ], "gpt-5.4", new FusionHistory(2, 1, [new FusionSwitch("mai-code-2-flash", "gpt-5.4", at)]));
        tracker.Poll(a, false, AgentModelTracker.IdleMs); // reads again
        bool changed = tracker.Poll(a, false, AgentModelTracker.IdleMs + 400);
        a.RefreshModelText();

        // Assert
        string clock = at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        await Assert.That(changed).IsTrue();
        await Assert.That(read.Calls).IsEquivalentTo([(AgentSessionFiles.CopilotAgent, Session), (AgentSessionFiles.CopilotAgent, Session)]);
        await Assert.That(a.ModelLines.Select(l => l.Text)).IsEquivalentTo(["Fusion → GPT-5.4 · " + clock, "GPT-5.4 · ~$0.02", "MAI Code 2 Flash · ~$0.01"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_new_session_folds_the_models_again()
    {
        // Arrange
        var tracker = new AgentModelTracker(new FakeRead().Read);
        var a = CopilotPane();
        a.ModelSession = "an-earlier-session";
        a.ModelsUnfolded = true;

        // Act
        tracker.Poll(a, false, 0);

        // Assert
        await Assert.That(a.ModelsUnfolded).IsFalse();
        await Assert.That(a.ModelSession).IsEqualTo(Session);
    }

    [Test]
    public async Task Agents_without_session_files_or_a_session_are_not_read()
    {
        // Arrange
        var read = new FakeRead();
        var tracker = new AgentModelTracker(read.Read);
        var codex = new AgentPane { Definition = AgentCatalog.Codex, Usage = new AgentUsage("gpt", 1, null, null, null, Session) };
        var noSession = new AgentPane { Definition = AgentCatalog.Claude };

        // Act
        for (long t = 0; t < 60_000; t += 400)
        {
            tracker.Poll(codex, false, t);
            tracker.Poll(noSession, false, t);
        }

        // Assert
        await Assert.That(read.Calls.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_Claude_pane_splits_its_status_line_total_over_its_models()
    {
        // Arrange
        var a = new AgentPane
        {
            Definition = AgentCatalog.Claude,
            Usage = new AgentUsage("Opus", 2.0, null, null, null, Session),
            Models = new ModelUsageSnapshot([
                new ModelTally("claude-opus-5-5", null, 3, new ModelTokens(0, 1_000_000, 0, 0)),
                new ModelTally("claude-opus-4-8", null, 1, new ModelTokens(0, 1_000_000, 0, 0)),
            ]),
        };

        // Act
        a.RefreshModelText();

        // Assert: $20 against $25 at list price
        await Assert.That(a.ModelLines.Select(l => (l.Text, l.Detail))).IsEquivalentTo([("Opus 4.8 · ~$1.11", "main"), ("Opus 5.5 · ~$0.89", "main")],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }
}
