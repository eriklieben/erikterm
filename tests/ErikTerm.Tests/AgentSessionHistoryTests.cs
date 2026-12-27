using System.Text;
using ErikTerm.App.Agents;

namespace ErikTerm.Tests;

/// <summary>
/// Reading past Claude Code and Copilot CLI sessions for the session browser (PastSessionFiles, AgentSessionCatalog):
/// metadata only, from the head and tail of a transcript, cached by file time and size. Every fixture is made up here.
/// </summary>
public class AgentSessionHistoryTests : IDisposable
{
    private const string IdA = "0a1b2c3d-1111-4222-8333-444455556666";
    private const string IdB = "0b1b2c3d-1111-4222-8333-444455556666";
    private const string IdC = "0c1b2c3d-1111-4222-8333-444455556666";

    private static readonly DateTime T0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("erikterm-session-history-");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Claude => Path.Combine(_root.FullName, "claude");
    private string Copilot => Path.Combine(_root.FullName, "copilot");

    private string Work(string name)
    {
        string dir = Path.Combine(_root.FullName, "work", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Record(string json) => json + "\n";

    private static string UserLine(string cwd, DateTime at, string text) =>
        Record("{\"type\":\"user\",\"cwd\":\"" + Json(cwd) + "\",\"sessionId\":\"x\",\"timestamp\":\"" + at.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)
            + "\",\"message\":{\"role\":\"user\",\"content\":\"" + text + "\"}}");

    private static string AssistantLine(string cwd, string? requested, string? messageModel) =>
        Record("{\"type\":\"assistant\",\"cwd\":\"" + Json(cwd) + "\"," + (requested is null ? "" : "\"requestedModel\":\"" + requested + "\",")
            + "\"message\":{\"id\":\"m\",\"content\":[{\"type\":\"text\",\"text\":\"made-up reply\"}]" + (messageModel is null ? "" : ",\"model\":\"" + messageModel + "\"") + "}}");

    /// <summary>A path inside a JSON string: Windows' backslashes escaped.</summary>
    private static string Json(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal);

    private static string AiTitle(string title) => Record($$"""{"type":"ai-title","sessionId":"x","aiTitle":"{{title}}"}""");

    /// <summary>A transcript at projects/&lt;folder&gt;/&lt;id&gt;.jsonl, written at <paramref name="written"/>.</summary>
    private string Transcript(string id, string content, DateTime? written = null, string folder = "-work-app")
    {
        string dir = Path.Combine(Claude, "projects", folder);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, id + ".jsonl");
        File.WriteAllText(file, content);
        File.SetLastWriteTimeUtc(file, written ?? T0.AddHours(1));
        return file;
    }

    private string CopilotSession(string id, string yaml, DateTime? written = null, DateTime? events = null)
    {
        string dir = Path.Combine(Copilot, "session-state", id);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "workspace.yaml");
        File.WriteAllText(file, yaml);
        File.SetLastWriteTimeUtc(file, written ?? T0);
        if (events is { } e)
        {
            string ev = Path.Combine(dir, "events.jsonl");
            File.WriteAllText(ev, "{}\n");
            File.SetLastWriteTimeUtc(ev, e);
        }
        return file;
    }

    private static PastSession? Read(string file) => PastSessionFiles.ReadClaude(file, new FileInfo(file).Length, new FileInfo(file).LastWriteTimeUtc);

    // ---- Claude Code transcripts ------------------------------------------------------------------

    [Test]
    public async Task A_transcript_gives_its_id_folder_start_title_and_model()
    {
        // Arrange
        string cwd = Work("app");
        string file = Transcript(IdA,
            Record("""{"type":"mode","mode":"default","sessionId":"x"}""") +
            UserLine(cwd, T0, "made-up question") +
            AssistantLine(cwd, "model-one", "model-one") +
            AiTitle("Fix the parser"),
            written: T0.AddHours(2));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s).IsNotNull();
        await Assert.That(s!.Agent).IsEqualTo("claude-code");
        await Assert.That(s.Id).IsEqualTo(IdA);
        await Assert.That(s.Directory).IsEqualTo(cwd);
        await Assert.That(s.Title).IsEqualTo("Fix the parser");
        await Assert.That(s.Model).IsEqualTo("model-one");
        await Assert.That(s.StartedUtc).IsEqualTo(T0);
        await Assert.That(s.UpdatedUtc).IsEqualTo(T0.AddHours(2));
        await Assert.That(s.File).IsEqualTo(file);
    }

    [Test]
    public async Task A_title_the_user_gave_wins_over_a_generated_one_and_a_summary()
    {
        // Arrange
        string file = Transcript(IdA,
            Record("""{"type":"summary","summary":"Old summary","leafUuid":"u"}""") +
            UserLine("/w", T0, "q") +
            Record("""{"type":"custom-title","customTitle":"My name","sessionId":"x"}""") +
            AiTitle("Generated"));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsEqualTo("My name");
    }

    [Test]
    public async Task A_teammates_name_is_read_from_its_team_records_only()
    {
        // Arrange: a branched teammate has a title, which an agent-name record (without a team) repeats
        const string named = """{"type":"agent-name","agentName":"Branched session (Branch)","sessionId":"x"}""";
        string teammate = Transcript(IdA, Record(named) + UserLine("/w", T0, "q") +
            Record("""{"type":"user","agentName":"reviewer","teamName":"session-1","message":{"role":"user","content":"q"}}""") +
            Record("""{"type":"custom-title","customTitle":"Branched session (Branch)","sessionId":"x"}"""));

        // Act
        var s = Read(teammate);

        // Assert
        await Assert.That(s!.Teammate).IsEqualTo("reviewer");
        await Assert.That(s.Title).IsEqualTo("Branched session (Branch)");
    }

    [Test]
    public async Task A_named_session_outside_a_team_is_not_a_teammate()
    {
        // Arrange
        string file = Transcript(IdA, UserLine("/w", T0, "q") + Record("""{"type":"agent-name","agentName":"My name","sessionId":"x"}"""));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Teammate).IsNull();
    }

    [Test]
    public async Task A_summary_record_is_the_title_when_there_is_nothing_else()
    {
        // Arrange
        string file = Transcript(IdA, Record("""{"type":"summary","summary":"Old  summary\twith\nspaces","leafUuid":"u"}""") + UserLine("/w", T0, "q"));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsEqualTo("Old summary with spaces");
    }

    [Test]
    public async Task The_last_generated_title_wins()
    {
        // Arrange
        string file = Transcript(IdA, UserLine("/w", T0, "q") + AiTitle("First") + AiTitle("Second"));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsEqualTo("Second");
    }

    [Test]
    public async Task Title_like_text_inside_a_message_is_never_taken()
    {
        // Arrange: the user's message mentions the fields the reader looks for, as text.
        string file = Transcript(IdA,
            UserLine("/w", T0, "type ai-title aiTitle summary") +
            Record("""{"type":"user","cwd":"/w","message":{"content":[{"type":"text","aiTitle":"Not a title","summary":"nor this"}]}}"""));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsNull();
    }

    [Test]
    public async Task The_model_comes_from_the_message_when_no_requested_model_is_recorded_and_synthetic_is_ignored()
    {
        // Arrange
        string file = Transcript(IdA, UserLine("/w", T0, "q") + AssistantLine("/w", null, "model-two") + AssistantLine("/w", null, "<synthetic>"));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Model).IsEqualTo("model-two");
    }

    [Test]
    public async Task Only_the_head_and_tail_of_a_long_transcript_are_read()
    {
        // Arrange: a title in the middle, past the head and before the tail, is never seen; the tail's is.
        var sb = new StringBuilder();
        sb.Append(UserLine("/w/first", T0, "q"));
        string filler = Record($$"""{"type":"attachment","cwd":"/w/later","data":"{{new string('x', 1000)}}"}""");
        while (sb.Length < PastSessionFiles.HeadBytes + 4096) sb.Append(filler);
        sb.Append(AiTitle("In the middle"));
        while (sb.Length < PastSessionFiles.HeadBytes + PastSessionFiles.TailBytes + 8192) sb.Append(filler);
        sb.Append(AssistantLine("/w/later", "model-tail", null));
        sb.Append(AiTitle("At the end"));
        string file = Transcript(IdA, sb.ToString());

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsEqualTo("At the end");
        await Assert.That(s.Directory).IsEqualTo("/w/first");
        await Assert.That(s.Model).IsEqualTo("model-tail");
    }

    [Test]
    public async Task A_middle_title_is_lost_when_the_tail_has_none_so_the_head_one_stays()
    {
        // Arrange
        var sb = new StringBuilder();
        sb.Append(UserLine("/w", T0, "q")).Append(AiTitle("Early title"));
        string filler = Record($$"""{"type":"attachment","data":"{{new string('y', 2000)}}"}""");
        while (sb.Length < PastSessionFiles.HeadBytes + PastSessionFiles.TailBytes + 10_000) sb.Append(filler);
        string file = Transcript(IdA, sb.ToString());

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsEqualTo("Early title");
    }

    [Test]
    public async Task Cut_off_and_malformed_lines_are_skipped()
    {
        // Arrange
        string file = Transcript(IdA,
            Record("not json at all") + Record("[1,2]") + Record("""{"type":"ai-title","aiTitle":"Cut""") +
            UserLine("/w", T0, "q") + Record("""{"type":"ai-title","aiTitle":42}""") + AiTitle("Good"));

        // Act
        var s = Read(file);

        // Assert
        await Assert.That(s!.Title).IsEqualTo("Good");
        await Assert.That(s.Directory).IsEqualTo("/w");
    }

    [Test]
    public async Task A_transcript_without_a_folder_or_with_an_unusable_name_is_not_a_session()
    {
        // Arrange
        string noCwd = Transcript(IdA, AiTitle("No folder"));
        string badName = Transcript("-rf", UserLine("/w", T0, "q"));

        // Act
        var a = Read(noCwd);
        var b = Read(badName);

        // Assert
        await Assert.That(a).IsNull();
        await Assert.That(b).IsNull();
    }

    [Test]
    public async Task A_chunk_cut_from_the_middle_drops_its_first_piece()
    {
        // Arrange
        var facts = new PastSessionFiles.ClaudeFacts();
        byte[] chunk = Encoding.UTF8.GetBytes("""le":"Piece"}""" + "\n" + AiTitle("Whole"));

        // Act
        PastSessionFiles.ReadClaudeChunk(chunk, startsMidLine: true, facts);
        var single = new PastSessionFiles.ClaudeFacts();
        PastSessionFiles.ReadClaudeChunk(Encoding.UTF8.GetBytes("no newline"), startsMidLine: true, single);

        // Assert
        await Assert.That(facts.Title).IsEqualTo("Whole");
        await Assert.That(single.Title).IsNull();
    }

    [Test]
    [Arguments(null, null)]
    [Arguments("   ", null)]
    [Arguments(" a\u0007b  c ", "a b c")]
    public async Task Titles_are_cleaned_to_one_line(string? raw, string? expected)
    {
        // Arrange

        // Act
        string? clean = PastSessionFiles.CleanTitle(raw);

        // Assert
        await Assert.That(clean).IsEqualTo(expected);
    }

    [Test]
    public async Task A_long_title_is_cut()
    {
        // Arrange
        string raw = new('t', 500);

        // Act
        string? clean = PastSessionFiles.CleanTitle(raw);

        // Assert
        await Assert.That(clean!.Length).IsEqualTo(PastSessionFiles.MaxTitleChars);
    }

    // ---- Copilot CLI ------------------------------------------------------------------------------

    [Test]
    public async Task A_copilot_workspace_gives_its_folder_name_and_times()
    {
        // Arrange: the fields Copilot CLI 1.0.107 writes, with made-up values.
        string yaml = Workspace("cwd: /w/app", "name: 'Add the ''login'' page'", "user_named: false");

        // Act
        var s = PastSessionFiles.ReadCopilot(IdA, yaml, "/x/workspace.yaml", T0.AddHours(1));

        // Assert
        await Assert.That(s).IsNotNull();
        await Assert.That(s!.Agent).IsEqualTo("copilot-cli");
        await Assert.That(s.Id).IsEqualTo(IdA);
        await Assert.That(s.Directory).IsEqualTo("/w/app");
        await Assert.That(s.Title).IsEqualTo("Add the 'login' page");
        await Assert.That(s.StartedUtc).IsEqualTo(T0);
        await Assert.That(s.UpdatedUtc).IsEqualTo(T0.AddHours(2));
        await Assert.That(s.Model).IsNull();
    }

    [Test]
    public async Task A_copilot_workspace_without_a_cwd_uses_its_git_root_and_without_either_is_skipped()
    {
        // Arrange
        const string rootOnly = "git_root: /w/repo\n";
        string neither = Workspace("name: x");

        // Act
        var a = PastSessionFiles.ReadCopilot(IdA, rootOnly, "f", T0);
        var b = PastSessionFiles.ReadCopilot(IdA, neither, "f", T0);
        var c = PastSessionFiles.ReadCopilot("--flag", "cwd: /w\n", "f", T0);

        // Assert
        await Assert.That(a!.Directory).IsEqualTo("/w/repo");
        await Assert.That(a.StartedUtc).IsEqualTo(T0);
        await Assert.That(b).IsNull();
        await Assert.That(c).IsNull();
    }

    [Test]
    public async Task Top_level_yaml_reads_quoted_block_and_plain_values()
    {
        // Arrange
        const string yaml = "# comment\r\nplain: value # note\r\ndouble: \"a \\\"b\\\"\"\nbad: \"\\q\"\nblock: |\n  line one\n\n  line two\nnested:\n  child: no\n- item\nnocolon\n";

        // Act
        var f = PastSessionFiles.TopLevelYaml(yaml);

        // Assert
        await Assert.That(f["plain"]).IsEqualTo("value");
        await Assert.That(f["double"]).IsEqualTo("a \"b\"");
        await Assert.That(f["bad"]).IsEqualTo("\\q");
        await Assert.That(f["block"]).IsEqualTo("line one line two");
        await Assert.That(f.ContainsKey("child")).IsFalse();
        await Assert.That(f["nested"]).IsEqualTo("");
    }

    [Test]
    public async Task A_copilot_session_without_a_name_falls_back_to_a_summary_then_to_none()
    {
        // Arrange
        string unnamed = Workspace("cwd: /w/app", "user_named: false");
        string summarised = Workspace("cwd: /w/app", "summary: Older field");
        string renamed = Workspace("cwd: /w/app", "name: \"Mine\"", "user_named: true", "summary: Older field");

        // Act
        var a = PastSessionFiles.ReadCopilot(IdA, unnamed, "f", T0);
        var b = PastSessionFiles.ReadCopilot(IdA, summarised, "f", T0);
        var c = PastSessionFiles.ReadCopilot(IdA, renamed, "f", T0);

        // Assert
        await Assert.That(a!.Title).IsNull();
        await Assert.That(b!.Title).IsEqualTo("Older field");
        await Assert.That(c!.Title).IsEqualTo("Mine");
    }

    /// <summary>A workspace.yaml with Copilot CLI 1.0.107's other fields (made-up values) around <paramref name="lines"/>.</summary>
    private static string Workspace(params string[] lines) =>
        "id: 00000000-0000-4000-8000-00000000abcd\n" + string.Join("\n", lines) +
        "\nclient_name: cli\nlast_client_name: cli\nsummary_count: 0\nfork_count: 0\ncreated_at: 2026-12-01T09:00:00.000Z\nupdated_at: 2026-12-01T11:00:00.000Z\n";

    // ---- Repositories -----------------------------------------------------------------------------

    [Test]
    public async Task A_repository_and_its_worktree_share_one_key()
    {
        // Arrange
        string repo = Work("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git", "worktrees", "wt"));
        string sub = Path.Combine(repo, "src");
        Directory.CreateDirectory(sub);
        string worktree = Work("wt");
        File.WriteAllText(Path.Combine(worktree, ".git"), $"gitdir: {Path.Combine(repo, ".git", "worktrees", "wt")}\n");
        string submodule = Work("sub");
        File.WriteAllText(Path.Combine(submodule, ".git"), "gitdir: ../repo/.git/modules/sub\n");
        string odd = Work("odd");
        File.WriteAllText(Path.Combine(odd, ".git"), "nothing useful\n");

        // Act
        string? a = PastSessionFiles.RepoKey(sub);
        string? b = PastSessionFiles.RepoKey(worktree);
        string? c = PastSessionFiles.RepoKey(submodule);
        string? d = PastSessionFiles.RepoKey(odd);

        // Assert
        await Assert.That(a).IsEqualTo(Path.Combine(repo, ".git"));
        await Assert.That(b).IsEqualTo(Path.Combine(repo, ".git"));
        await Assert.That(c).IsEqualTo(Path.Combine(repo, ".git", "modules", "sub"));
        await Assert.That(d).IsNull();
    }

    // ---- The catalog ------------------------------------------------------------------------------

    [Test]
    public async Task A_scan_lists_both_agents_newest_first_and_skips_subagent_transcripts()
    {
        // Arrange
        string app = Work("app");
        Transcript(IdA, UserLine(app, T0, "q"), written: T0.AddHours(1));
        Transcript(IdB, UserLine(app, T0, "q"), written: T0.AddHours(3));
        CopilotSession(IdC, $"cwd: {app}\n", written: T0, events: T0.AddHours(2));
        string nested = Path.Combine(Claude, "projects", "-work-app", IdA, "subagents");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "agent-1.jsonl"), UserLine(app, T0, "q"));
        var catalog = new AgentSessionCatalog(Claude, Copilot);

        // Act
        var sessions = catalog.Scan();

        // Assert
        await Assert.That(string.Join(",", sessions.Select(s => s.Id))).IsEqualTo($"{IdB},{IdC},{IdA}");
        await Assert.That(sessions[1].UpdatedUtc).IsEqualTo(T0.AddHours(2));
        await Assert.That(catalog.Last).IsEqualTo(sessions);
        await Assert.That(catalog.FilesRead).IsEqualTo(3);
    }

    [Test]
    public async Task A_second_scan_reads_only_the_files_that_changed_and_forgets_deleted_ones()
    {
        // Arrange
        string app = Work("app");
        Transcript(IdA, UserLine(app, T0, "q"), written: T0.AddHours(1));
        string b = Transcript(IdB, UserLine(app, T0, "q"), written: T0.AddHours(1));
        string c = CopilotSession(IdC, $"cwd: {app}\n");
        var catalog = new AgentSessionCatalog(Claude, Copilot);
        catalog.Scan();

        // Act
        var unchanged = catalog.Scan();
        int readUnchanged = catalog.FilesRead;
        File.AppendAllText(b, AiTitle("Now titled"));
        File.SetLastWriteTimeUtc(b, T0.AddHours(5));
        File.Delete(c);
        var changed = catalog.Scan();

        // Assert
        await Assert.That(unchanged.Count).IsEqualTo(3);
        await Assert.That(readUnchanged).IsEqualTo(0);
        await Assert.That(catalog.FilesRead).IsEqualTo(1);
        await Assert.That(changed.Count).IsEqualTo(2);
        await Assert.That(changed[0].Title).IsEqualTo("Now titled");
    }

    [Test]
    public async Task A_scan_marks_each_session_with_its_repository_and_a_folder_that_is_gone()
    {
        // Arrange
        string repo = Work("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        string gone = Path.Combine(_root.FullName, "work", "removed");
        Transcript(IdA, UserLine(repo, T0, "q"));
        Transcript(IdB, UserLine(gone, T0, "q"));
        var catalog = new AgentSessionCatalog(Claude, Copilot);

        // Act
        var sessions = catalog.Scan();

        // Assert
        var inRepo = sessions.Single(s => s.Id == IdA);
        var removed = sessions.Single(s => s.Id == IdB);
        await Assert.That(inRepo.RepoKey).IsEqualTo(Path.Combine(repo, ".git"));
        await Assert.That(inRepo.DirectoryGone).IsFalse();
        await Assert.That(removed.DirectoryGone).IsTrue();
    }

    [Test]
    public async Task A_scan_without_the_agents_folders_finds_nothing_and_skips_oversized_workspaces()
    {
        // Arrange
        var empty = new AgentSessionCatalog(Path.Combine(_root.FullName, "none"), Path.Combine(_root.FullName, "none2"));
        CopilotSession(IdC, "cwd: /w\n" + new string('#', PastSessionFiles.MaxWorkspaceBytes));
        var big = new AgentSessionCatalog(Claude, Copilot);

        // Act
        var none = empty.Scan();
        var skipped = big.Scan();

        // Assert
        await Assert.That(none).IsEmpty();
        await Assert.That(skipped).IsEmpty();
    }

    [Test]
    public async Task A_running_background_scan_is_shared()
    {
        // Arrange
        Transcript(IdA, UserLine(Work("app"), T0, "q"));
        var catalog = new AgentSessionCatalog(Claude, Copilot);

        // Act
        var first = catalog.ScanAsync();
        var second = catalog.ScanAsync();
        var result = await first;
        var third = catalog.ScanAsync();
        await third;

        // Assert
        await Assert.That(ReferenceEquals(first, second) || first.IsCompleted).IsTrue();
        await Assert.That(result.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(first, third)).IsFalse();
    }

    [Test]
    public async Task Thousands_of_sessions_are_listed_quickly_once_cached()
    {
        // Arrange
        string app = Work("app");
        for (int i = 0; i < 2000; i++)
            Transcript($"{i:x8}-0000-4000-8000-000000000000", UserLine(app, T0, "q") + AiTitle($"Session {i}"), written: T0.AddMinutes(i));
        var catalog = new AgentSessionCatalog(Claude, Copilot);
        catalog.Scan();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        // Act
        var again = catalog.Scan();
        clock.Stop();

        // Assert
        await Assert.That(again.Count).IsEqualTo(2000);
        await Assert.That(catalog.FilesRead).IsEqualTo(0);
        await Assert.That(again[0].Title).IsEqualTo("Session 1999");
        await Assert.That(clock.ElapsedMilliseconds).IsLessThan(5000);
    }

    // ---- The cost erikterm recorded ---------------------------------------------------------------

    [Test]
    public async Task The_ledger_tells_what_a_session_spent()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record(IdA, new AgentCostReport(1.25, 1000, 500), new DateOnly(2026, 12, 1), 1, 1);
        ledger.Record(IdB, new AgentCostReport(null, 1000, 500), new DateOnly(2026, 12, 1), 1, 1);

        // Act
        var a = ledger.Session(IdA);
        var b = ledger.Session(IdB);
        var c = ledger.Session(IdC);

        // Assert
        await Assert.That(AgentSessionText.Cost(a)).IsEqualTo("$1.25");
        await Assert.That(AgentSessionText.Cost(a, estimated: true)).IsEqualTo("~$1.25"); // Copilot's, from its AI credits
        await Assert.That(AgentSessionText.Cost(b)).IsNull(); // reported, but nothing spent
        await Assert.That(AgentSessionText.Cost(c)).IsNull();
    }
}
