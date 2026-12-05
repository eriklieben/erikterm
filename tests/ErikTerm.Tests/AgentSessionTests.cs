using System.Text;
using ErikTerm.App.Agents;
using ErikTerm.App.Panes;
using ErikTerm.Pty;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// Finding a running Claude Code / Copilot CLI session id on disk (AgentSessionFiles, AgentSessionLookup) and keeping
/// a pane's id current (AgentSessionTracker). Every test builds its own fake ~/.claude and ~/.copilot and fake processes.
/// </summary>
public class AgentSessionTests : IDisposable
{
    private const string IdA = "1f2e3d4c-5b6a-4788-9900-aabbccddeeff";
    private const string IdB = "2a3b4c5d-6e7f-4801-9234-56789abcdef0";
    private const string IdC = "3c4d5e6f-7081-4923-a456-789abcdef012";
    private const string HostNamespace = "pid:[4026531836]";

    private static readonly DateTime Started = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("erikterm-agent-session-");
    private readonly FakeProcesses _processes = new();

    public void Dispose()
    {
        try { _home.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>Processes by pid: parent, start, /proc start ticks and pid namespace.</summary>
    private sealed class FakeProcesses : IAgentProcesses
    {
        public readonly Dictionary<int, (int Parent, DateTime Start, string Ticks, string Namespace)> All = [];

        public void Add(int pid, int parent = 1, DateTime? start = null, string? ticks = null, string ns = HostNamespace) =>
            All[pid] = (parent, start ?? Started, ticks ?? $"{pid}00", ns);

        public bool IsRunning(int pid) => All.ContainsKey(pid);
        public int ParentOf(int pid) => All.TryGetValue(pid, out var p) ? p.Parent : -1;
        public AgentSessionFiles.LiveProcess Describe(int pid) =>
            All.TryGetValue(pid, out var p) ? new(p.Start, p.Ticks, p.Namespace) : new(null, null, null);
    }

    private string Claude => Path.Combine(_home.FullName, ".claude");
    private string Copilot => Path.Combine(_home.FullName, ".copilot");

    private AgentSessionLookup Lookup() => new(Claude, Copilot, _processes);

    private static long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();

    /// <summary>A sessions/&lt;pid&gt;.json as Claude Code 2.1.337 writes it (procStart = the process's start ticks unless given).</summary>
    private void ClaudeSession(int pid, string id, DateTime? startedAt = null, string? procStart = null, string ns = HostNamespace, string cwd = "/work/app")
    {
        Directory.CreateDirectory(Path.Combine(Claude, "sessions"));
        File.WriteAllText(Path.Combine(Claude, "sessions", $"{pid}.json"),
            $$"""{"pid":{{pid}},"sessionId":"{{id}}","cwd":"{{cwd}}","startedAt":{{Ms(startedAt ?? Started.AddMilliseconds(400))}},"procStart":"{{procStart ?? pid + "00"}}","pidDomain":"linux:27e8487d:{{ns}}","kind":"interactive"}""");
    }

    private void CopilotLock(string id, int pid, DateTime? locked = null)
    {
        string dir = Path.Combine(Copilot, "session-state", id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "workspace.yaml"), $"id: {id}\ncwd: /work/app\n");
        string lockFile = Path.Combine(dir, AgentSessionFiles.CopilotLockName(pid));
        File.WriteAllText(lockFile, "");
        File.SetLastWriteTimeUtc(lockFile, locked ?? Started.AddSeconds(1));
    }

    // ---- Names and formats ----------------------------------------------------------------------

    [Test]
    [Arguments("")]
    [Arguments("{")]
    [Arguments("[1,2]")]
    [Arguments("""{"pid":"x","sessionId":"1f2e3d4c-5b6a-4788-9900-aabbccddeeff"}""")]
    [Arguments("""{"pid":12,"sessionId":"--dangerously-skip-permissions"}""")]
    [Arguments("""{"pid":12}""")]
    public async Task AMalformedSessionRecordIsNotRead(string json)
    {
        // Act
        var session = AgentSessionFiles.ParseClaudeSession(Encoding.UTF8.GetBytes(json));

        // Assert
        await Assert.That(session).IsNull();
    }

    [Test]
    [Arguments("inuse.1234.lock", 1234)]
    [Arguments("inuse.1234.hold", -1)]
    [Arguments("inuse..lock", -1)]
    [Arguments("inuse.-5.lock", -1)]
    [Arguments(".workspace-fork.lock", -1)]
    public async Task ACopilotLockNameGivesItsPid(string name, int expected)
    {
        // Act
        int pid = AgentSessionFiles.CopilotLockPid(name);

        // Assert
        await Assert.That(pid).IsEqualTo(expected);
    }

    [Test]
    public async Task StatFieldsAreCountedPastANameWithSpacesAndParentheses()
    {
        // Arrange
        const string stat = "4242 (node (copilot) x) S 4100 4200 4100 34817 4200 4194560 1 2 3 4 5 6 7 8 20 0 12 0 45392145 99";

        // Act
        string? parent = ProcessInfo.StatField(stat, 4);
        string? startTicks = ProcessInfo.StatField(stat, 22);

        // Assert
        await Assert.That(parent).IsEqualTo("4100");
        await Assert.That(startTicks).IsEqualTo("45392145");
    }

    [Test]
    public async Task TheRealParentOfThisProcessIsKnown()
    {
        // Act
        int parent = ProcessInfo.ParentId(Environment.ProcessId);

        // Assert
        await Assert.That(parent).IsGreaterThan(0);
    }

    // ---- Claude Code ----------------------------------------------------------------------------

    [Test]
    public async Task ClaudeCodesOwnRecordGivesItsSession()
    {
        // Arrange
        _processes.Add(100);
        ClaudeSession(100, IdA);

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsEqualTo(IdA);
    }

    [Test]
    public async Task SeveralClaudeCodesInOneFolderEachGetTheirOwnSession()
    {
        // Arrange (three panes, same cwd; pane 300's agent started last and wrote last)
        _processes.Add(100);
        _processes.Add(200);
        _processes.Add(300, start: Started.AddMinutes(5));
        ClaudeSession(100, IdA);
        ClaudeSession(200, IdB);
        ClaudeSession(300, IdC, startedAt: Started.AddMinutes(5).AddSeconds(1));

        // Act
        string? first = Lookup().Find("claude-code", 100, null);
        string? second = Lookup().Find("claude-code", 200, null);
        string? third = Lookup().Find("claude-code", 300, null);

        // Assert
        await Assert.That(first).IsEqualTo(IdA);
        await Assert.That(second).IsEqualTo(IdB);
        await Assert.That(third).IsEqualTo(IdC);
    }

    [Test]
    public async Task ANewSessionAfterClearIsFollowed()
    {
        // Arrange
        _processes.Add(100);
        ClaudeSession(100, IdA);
        var lookup = Lookup();
        string? before = lookup.Find("claude-code", 100, null);

        // Act (/clear: Claude Code rewrites its record with the new session)
        ClaudeSession(100, IdB);
        string? after = lookup.Find("claude-code", 100, before);

        // Assert
        await Assert.That(before).IsEqualTo(IdA);
        await Assert.That(after).IsEqualTo(IdB);
    }

    [Test]
    public async Task ARecordFromAnEarlierProcessWithTheSamePidIsIgnored()
    {
        // Arrange (the record's procStart is another process's; it was left by a crash)
        _processes.Add(100, ticks: "777");
        ClaudeSession(100, IdA, procStart: "555");

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task ARecordWrittenBeforeTheProcessStartedIsIgnored()
    {
        // Arrange (no start ticks to compare, as on macOS and Windows: the time decides)
        _processes.Add(100, start: Started, ticks: "");
        ClaudeSession(100, IdA, startedAt: Started.AddDays(-1), procStart: "");

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task ARecordFromAnotherPidNamespaceIsIgnored()
    {
        // Arrange (a container sharing ~/.claude: its pid 100 isn't ours)
        _processes.Add(100);
        ClaudeSession(100, IdA, ns: "pid:[4026532999]");

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task ARecordOfAProcessThatIsGoneIsIgnored()
    {
        // Arrange (pid 100 isn't running)
        ClaudeSession(100, IdA);

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task AClaudeCodeStartedByAWrapperIsFoundBelowIt()
    {
        // Arrange (the pane runs npx 100 → node 101 → claude 102)
        _processes.Add(100);
        _processes.Add(101, parent: 100);
        _processes.Add(102, parent: 101);
        ClaudeSession(102, IdA);

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsEqualTo(IdA);
    }

    [Test]
    public async Task AnotherPanesClaudeCodeIsNeverTaken()
    {
        // Arrange (pane A's agent 100 has no record yet; pane B's agent 200 in the same folder has one)
        _processes.Add(100);
        _processes.Add(200, parent: 50);
        ClaudeSession(200, IdB);

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task AMalformedRecordGivesNoSession()
    {
        // Arrange
        _processes.Add(100);
        Directory.CreateDirectory(Path.Combine(Claude, "sessions"));
        File.WriteAllText(Path.Combine(Claude, "sessions", "100.json"), "{\"pid\":100,\"sessionId\":");

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task ARecordForAnotherPidInTheFileIsNotTrusted()
    {
        // Arrange (100.json claims pid 300)
        _processes.Add(100);
        _processes.Add(300, parent: 100);
        ClaudeSession(300, IdA);
        File.Move(Path.Combine(Claude, "sessions", "300.json"), Path.Combine(Claude, "sessions", "100.json"));

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task ATranscriptAloneGivesNoSession()
    {
        // Arrange (no sessions folder, as before Claude Code kept one: folder and newest file can't tell agents apart)
        _processes.Add(100);
        string folder = Path.Combine(Claude, "projects", "-work-app");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, IdA + ".jsonl"), "{\"cwd\":\"/work/app\"}\n");

        // Act
        string? id = Lookup().Find("claude-code", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task NothingOnDiskGivesNoSession()
    {
        // Arrange
        _processes.Add(100);

        // Act
        string? claude = Lookup().Find("claude-code", 100, null);
        string? copilot = Lookup().Find("copilot-cli", 100, null);
        string? other = Lookup().Find("codex", 100, null);

        // Assert
        await Assert.That(claude).IsNull();
        await Assert.That(copilot).IsNull();
        await Assert.That(other).IsNull();
    }

    // ---- Copilot CLI ----------------------------------------------------------------------------

    [Test]
    public async Task CopilotsLockGivesItsSession()
    {
        // Arrange
        _processes.Add(100);
        CopilotLock(IdA, 100);

        // Act
        string? id = Lookup().Find("copilot-cli", 100, null);

        // Assert
        await Assert.That(id).IsEqualTo(IdA);
    }

    [Test]
    public async Task SeveralCopilotsInOneFolderEachGetTheirOwnSession()
    {
        // Arrange (pane 200's lock is the newest)
        _processes.Add(100);
        _processes.Add(200);
        CopilotLock(IdA, 100, Started.AddSeconds(1));
        CopilotLock(IdB, 200, Started.AddMinutes(3));

        // Act
        string? first = Lookup().Find("copilot-cli", 100, null);
        string? second = Lookup().Find("copilot-cli", 200, null);

        // Assert
        await Assert.That(first).IsEqualTo(IdA);
        await Assert.That(second).IsEqualTo(IdB);
    }

    [Test]
    public async Task ASwitchedCopilotSessionIsFollowed()
    {
        // Arrange
        _processes.Add(100);
        CopilotLock(IdA, 100);
        var lookup = Lookup();
        string? before = lookup.Find("copilot-cli", 100, null);

        // Act (/resume another session: the lock moves)
        File.Delete(Path.Combine(Copilot, "session-state", IdA, "inuse.100.lock"));
        CopilotLock(IdB, 100, Started.AddMinutes(1));
        string? after = lookup.Find("copilot-cli", 100, before);

        // Assert
        await Assert.That(before).IsEqualTo(IdA);
        await Assert.That(after).IsEqualTo(IdB);
    }

    [Test]
    public async Task ALockLeftByAnEarlierProcessWithTheSamePidIsIgnored()
    {
        // Arrange (the lock is older than the process now holding pid 100)
        _processes.Add(100, start: Started);
        CopilotLock(IdA, 100, Started.AddDays(-1));

        // Act
        string? fresh = Lookup().Find("copilot-cli", 100, null);
        string? known = Lookup().Find("copilot-cli", 100, IdA);

        // Assert
        await Assert.That(fresh).IsNull();
        await Assert.That(known).IsNull();
    }

    [Test]
    public async Task OfTwoLocksOfTheSameProcessTheNewestWins()
    {
        // Arrange
        _processes.Add(100);
        CopilotLock(IdA, 100, Started.AddSeconds(1));
        CopilotLock(IdB, 100, Started.AddMinutes(1));

        // Act
        string? id = Lookup().Find("copilot-cli", 100, null);

        // Assert
        await Assert.That(id).IsEqualTo(IdB);
    }

    [Test]
    public async Task ACopilotStartedByAWrapperIsFoundBelowIt()
    {
        // Arrange (pane runs the npm loader 100; the CLI is its child 101)
        _processes.Add(100);
        _processes.Add(101, parent: 100);
        CopilotLock(IdC, 101);

        // Act
        string? id = Lookup().Find("copilot-cli", 100, null);

        // Assert
        await Assert.That(id).IsEqualTo(IdC);
    }

    [Test]
    public async Task ALockOfADeadOrUnrelatedProcessIsIgnored()
    {
        // Arrange (999 isn't running; 555 runs in another pane)
        _processes.Add(100);
        _processes.Add(555, parent: 50);
        CopilotLock(IdA, 999);
        CopilotLock(IdB, 555);

        // Act
        string? id = Lookup().Find("copilot-cli", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    [Test]
    public async Task ACopilotFolderThatIsNoSessionIdIsIgnored()
    {
        // Arrange
        _processes.Add(100);
        CopilotLock("-oops", 100);

        // Act
        string? id = Lookup().Find("copilot-cli", 100, null);

        // Assert
        await Assert.That(id).IsNull();
    }

    // ---- Tracker --------------------------------------------------------------------------------

    private static AgentPane ClaudePane(int pid = 100) => new() { Definition = AgentCatalog.Claude, Pgid = pid, AgentInFront = true };

    private sealed class FakeFind
    {
        public readonly List<(string Agent, int Pid, string? Previous)> Calls = [];
        public string? Answer = IdA;

        public string? Find(string agent, int pid, string? previous)
        {
            Calls.Add((agent, pid, previous));
            return Answer;
        }
    }

    private static AgentSessionTracker Tracker(FakeFind find) => new(find.Find, work => Task.FromResult(work()));

    [Test]
    public async Task TheTrackerFindsTheSessionShortlyAfterTheAgentAppears()
    {
        // Arrange
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = ClaudePane();

        // Act
        tracker.Poll(a, false, 1000);
        int callsAtOnce = find.Calls.Count;
        tracker.Poll(a, false, 1000 + AgentSessionTracker.FirstCheckMs);
        tracker.Poll(a, false, 1000 + AgentSessionTracker.FirstCheckMs + 400); // picks up the answer

        // Assert
        await Assert.That(callsAtOnce).IsEqualTo(0);
        await Assert.That(find.Calls.Count).IsEqualTo(1);
        await Assert.That(a.SessionId).IsEqualTo(IdA);
    }

    [Test]
    public async Task TheStatusLinesSessionIdWins()
    {
        // Arrange
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = ClaudePane();
        a.Usage = new AgentUsage("Opus", null, null, null, null, IdB);

        // Act
        for (long t = 0; t < 120_000; t += 400) tracker.Poll(a, false, t);

        // Assert
        await Assert.That(find.Calls.Count).IsEqualTo(0);
        await Assert.That(a.SessionId).IsEqualTo(IdB);
    }

    [Test]
    public async Task AnAgentSeenOnlyThroughItsStatusRecordsIsNotLookedUp()
    {
        // Arrange (Claude Code inside ssh: OSC 7501 says so, but the pane's process is ssh)
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = ClaudePane();
        a.AgentInFront = false;

        // Act
        for (long t = 0; t < 60_000; t += 400) tracker.Poll(a, false, t);

        // Assert
        await Assert.That(find.Calls.Count).IsEqualTo(0);
        await Assert.That(a.SessionId).IsNull();
    }

    [Test]
    public async Task TheTrackerChecksRarely()
    {
        // Arrange
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = ClaudePane();

        // Act (two minutes of polls every 400 ms)
        for (long t = 0; t < 120_000; t += 400) tracker.Poll(a, false, t);

        // Assert (the first check, then one every 30 s)
        await Assert.That(find.Calls.Count).IsLessThanOrEqualTo(5);
        await Assert.That(find.Calls.Count).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task AStateChangeChecksAgainSoonAndTheNewestAnswerWins()
    {
        // Arrange
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = ClaudePane();
        tracker.Poll(a, false, 0);
        tracker.Poll(a, false, AgentSessionTracker.FirstCheckMs);
        tracker.Poll(a, false, AgentSessionTracker.FirstCheckMs + 400);
        find.Answer = IdB; // /clear

        // Act
        long later = AgentSessionTracker.FirstCheckMs + AgentSessionTracker.StateCheckMs + 400;
        tracker.Poll(a, true, later);
        tracker.Poll(a, false, later + 400);

        // Assert
        await Assert.That(find.Calls[^1].Previous).IsEqualTo(IdA);
        await Assert.That(a.SessionId).IsEqualTo(IdB);
    }

    [Test]
    public async Task ANewProcessForgetsTheOldSession()
    {
        // Arrange
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = ClaudePane(100);
        tracker.Poll(a, false, 0);
        tracker.Poll(a, false, AgentSessionTracker.FirstCheckMs);
        tracker.Poll(a, false, AgentSessionTracker.FirstCheckMs + 400);

        // Act (another claude in the same pane)
        a.Pgid = 200;
        string? meanwhile = a.SessionId;
        tracker.Poll(a, false, 10_000);

        // Assert
        await Assert.That(meanwhile).IsNull();
        await Assert.That(a.FoundSessionId).IsNull();
    }

    [Test]
    public async Task OtherAgentsAreNotLookedFor()
    {
        // Arrange
        var find = new FakeFind();
        var tracker = Tracker(find);
        var a = new AgentPane { Definition = AgentCatalog.Codex, Pgid = 100, AgentInFront = true };

        // Act
        for (long t = 0; t < 60_000; t += 400) tracker.Poll(a, false, t);

        // Assert
        await Assert.That(find.Calls.Count).IsEqualTo(0);
    }

    [Test]
    public async Task NothingFoundLeavesNoId()
    {
        // Arrange
        var find = new FakeFind { Answer = null };
        var tracker = Tracker(find);
        var a = ClaudePane();

        // Act
        for (long t = 0; t < 30_000; t += 400) tracker.Poll(a, false, t);

        // Assert
        await Assert.That(find.Calls.Count).IsGreaterThan(0);
        await Assert.That(a.SessionId).IsNull();
    }
}
