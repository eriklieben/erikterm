using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// The records a terminal keeps for OSC 7501 (Program Status rev 0.4): their ids and hierarchy, clearing, the limits of a
/// report and what makes one be ignored.
/// </summary>
public class ProgramStatusTests
{
    private readonly Terminal _sut = new(40, 5, 10);

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    private void Report(string pairs) => _sut.Feed(Encoding.UTF8.GetBytes($"\e]7501;{pairs}\e\\"));

    /// <summary>The ids of the records, sorted; the main record's is "".</summary>
    private string Ids() => string.Join(' ', _sut.ProgramStatus.Select(r => r.Id.Length == 0 ? "main" : r.Id).Order(StringComparer.Ordinal));

    private ProgramStatusRecord Record(string id) => _sut.ProgramStatus.Single(r => r.Id == id);

    // ---- Ids and clearing ---------------------------------------------------------------------

    [Test]
    public async Task ClearingARecordTakesTheOnesBelowItAlong()
    {
        // Arrange
        foreach (string id in new[] { "build", "build/test", "build/test/unit", "build-2", "deploy" }) Report("state=working:id=" + id);

        // Act
        Report("state=clear:id=build");

        // Assert
        await Assert.That(Ids()).IsEqualTo("build-2 deploy");
    }

    [Test]
    public async Task ClearingAParentThatWasNeverReportedClearsItsChildren()
    {
        // Arrange
        Report("state=working:id=build/test");

        // Act
        Report("state=clear:id=build");

        // Assert
        await Assert.That(_sut.ProgramStatus).IsEmpty();
    }

    public static IEnumerable<string> InvalidIds() =>
    [
        "", "/", "a//b", "/a", "a/", "a b", "a!", "a,b", "a=b", "é",
        new string('a', 33),                                       // a segment over 32 bytes
        "a/b/c/d/e/f/g/h/i",                                       // nine levels
        string.Join('/', Enumerable.Repeat(new string('a', 32), 4)), // 131 bytes
    ];

    [Test]
    [MethodDataSource(nameof(InvalidIds))]
    public async Task ClearingAnInvalidIdChangesNothing(string id)
    {
        // Arrange
        Report("state=working:app=make");
        Report("state=working:id=build");

        // Act
        Report("state=clear:id=" + id);

        // Assert
        await Assert.That(Ids()).IsEqualTo("build main");
    }

    [Test]
    [MethodDataSource(nameof(InvalidIds))]
    public async Task AReportWithAnInvalidIdDoesNotReplaceTheMainRecord(string id)
    {
        // Arrange
        Report("state=working:app=make");

        // Act
        Report("state=error:id=" + id);

        // Assert
        await Assert.That(_sut.ProgramStatus.Single().State).IsEqualTo(ProgramState.Working);
    }

    [Test]
    public async Task AnIdMayBe128BytesLong()
    {
        // Arrange
        string id = $"{new string('a', 32)}/{new string('b', 32)}/{new string('c', 32)}/{new string('d', 29)}";

        // Act
        Report("state=working:id=" + id);

        // Assert
        await Assert.That(id.Length).IsEqualTo(128);
        await Assert.That(Ids()).IsEqualTo(id);
    }

    [Test]
    public async Task AnIdMayBeEightLevelsDeep()
    {
        // Act
        Report("state=working:id=a/b/c/d/e/f/g/h");

        // Assert
        await Assert.That(Ids()).IsEqualTo("a/b/c/d/e/f/g/h");
    }

    // ---- One record per id, and the app it belongs to -------------------------------------------

    [Test]
    public async Task AReportReplacesTheRecordWithItsIdWhateverTheApp()
    {
        // Arrange
        Report($"state=working:app=make:progress=40:msg={B64("Compiling")}");

        // Act
        Report("state=working:app=cargo");

        // Assert
        await Assert.That(_sut.ProgramStatus.Single()).IsEqualTo(new ProgramStatusRecord("cargo", "", ProgramState.Working, null, null, null, null));
    }

    [Test]
    public async Task ARecordWithoutAnAppHasTheNearestOneAboveIt()
    {
        // Arrange
        Report("state=working:app=make");
        Report("state=working:app=cargo:id=build");

        // Act
        Report("state=working:id=build/test/unit");
        Report("state=working:id=deploy");

        // Assert
        await Assert.That(Record("build/test/unit").App).IsEqualTo("cargo");
        await Assert.That(Record("deploy").App).IsEqualTo("make");
    }

    [Test]
    public async Task AnInheritedAppFollowsTheRecordItComesFrom()
    {
        // Arrange
        Report("state=working:id=build");
        string before = Record("build").App;

        // Act
        Report("state=working:app=make");
        string during = Record("build").App;
        Report("state=working:app=cargo");

        // Assert
        await Assert.That((before, during, Record("build").App)).IsEqualTo(("", "make", "cargo"));
    }

    [Test]
    public async Task ASnapshotKeepsAnInheritedAppInherited()
    {
        // Arrange
        Report("state=working:app=make");
        Report("state=working:id=build");
        var restored = new Terminal(40, 5, 10);
        restored.RestoreSnapshot(_sut.CaptureSnapshot());

        // Act
        restored.Feed("\e]7501;state=working:app=cargo\e\\"u8);

        // Assert
        await Assert.That(restored.ProgramStatus.Select(r => r.App)).IsEquivalentTo(["cargo", "cargo"]);
    }

    [Test]
    [Arguments("a/b")]
    [Arguments("a,b")]
    [Arguments("a b")]
    public async Task AnInvalidAppCountsAsNone(string app)
    {
        // Act
        Report("state=working:app=" + app);

        // Assert
        await Assert.That(_sut.ProgramStatus.Single().App).IsEqualTo("");
    }

    // ---- Limits -------------------------------------------------------------------------------

    [Test]
    public async Task AFullTableDropsTheRecordUpdatedLongestAgo()
    {
        // Arrange
        for (int i = 0; i < 64; i++) Report($"state=working:id=r{i}");
        Report("state=done:id=r0"); // r1 is now the oldest

        // Act
        Report("state=blocked:id=new");

        // Assert
        await Assert.That(_sut.ProgramStatus.Count).IsEqualTo(64);
        await Assert.That(_sut.ProgramStatus.Select(r => r.Id)).Contains("new").And.Contains("r0").And.DoesNotContain("r1");
    }

    private static string ReportOverTheLimitOf(string item) => item switch
    {
        "app" => "state=done:app=" + new string('a', 33),
        "key" => "state=done:" + new string('k', 17) + "=1",
        "title" => "state=done:title=" + B64(new string('t', 193)),
        "encoded message" => "state=done:msg=" + B64(new string('m', 2050)),
        "decoded message" => "state=done:msg=" + B64(new string('m', 2049)), // 2732 bytes encoded, which is allowed
        "sequence" => "state=done:x=" + new string('x', 4080),
        _ => "state=clear:app=" + new string('a', 33),
    };

    [Test]
    [Arguments("app")]
    [Arguments("key")]
    [Arguments("title")]
    [Arguments("encoded message")]
    [Arguments("decoded message")]
    [Arguments("sequence")]
    [Arguments("app of a clear")]
    public async Task AReportOverALimitIsIgnored(string item)
    {
        // Arrange
        Report("state=working:app=make");

        // Act
        Report(ReportOverTheLimitOf(item));

        // Assert
        await Assert.That(_sut.ProgramStatus.Single().State).IsEqualTo(ProgramState.Working);
    }

    [Test]
    public async Task TextUpToTheLimitIsKeptWhole()
    {
        // Arrange
        string title = new('t', 192), message = new('m', 2048);

        // Act
        Report($"state=done:title={B64(title)}:msg={B64(message)}");

        // Assert
        var record = _sut.ProgramStatus.Single();
        await Assert.That((record.Title, record.Message)).IsEqualTo((title, message));
    }

    // ---- Text and the other values --------------------------------------------------------------

    [Test]
    [Arguments("a")]
    [Arguments("ab")]
    [Arguments("abc")]
    [Arguments("naïve ✓")]
    public async Task Base64NeedsNoPadding(string text)
    {
        // Act
        Report($"state=done:title={B64(text).TrimEnd('=')}:msg={B64(text)}");

        // Assert
        var record = _sut.ProgramStatus.Single();
        await Assert.That((record.Title, record.Message)).IsEqualTo((text, text));
    }

    public static IEnumerable<string> TextThatCannotBeShown() =>
    [
        "QUJDR",                             // no base64 has this length
        "QUJD-_",                            // the URL alphabet
        Convert.ToBase64String([0xFF, 0xFE]), // not UTF-8
        B64("two\nlines"), B64("a\tb"), B64("evil\e[2J"), B64("a\u007f"), B64("a\u009b2J"),
    ];

    [Test]
    [MethodDataSource(nameof(TextThatCannotBeShown))]
    public async Task AReportWithTextThatCannotBeShownIsIgnored(string text)
    {
        // Arrange
        Report("state=working:app=make");

        // Act
        Report("state=done:msg=" + text);
        Report("state=clear:title=" + text);

        // Assert
        await Assert.That(_sut.ProgramStatus.Single().State).IsEqualTo(ProgramState.Working);
    }

    [Test]
    [Arguments("0", 0)]
    [Arguments("100", 100)]
    [Arguments("101", null)]
    [Arguments("-1", null)]
    [Arguments("+5", null)]
    [Arguments("4.5", null)]
    [Arguments("", null)]
    [Arguments("99999999999", null)]
    public async Task ProgressOutsideTheRangeIsUnknown(string progress, int? expected)
    {
        // Act
        Report("state=working:progress=" + progress);

        // Assert
        await Assert.That(_sut.ProgramStatus.Single().Progress).IsEqualTo(expected);
    }

    [Test]
    [Arguments("permission", "permission")]
    [Arguments("question", "question")]
    [Arguments("auth", "auth")]
    [Arguments("coffee", null)]
    public async Task OnlyTheProtocolsKindsAreKept(string kind, string? expected)
    {
        // Act
        Report("state=blocked:kind=" + kind);

        // Assert
        await Assert.That(_sut.ProgramStatus.Single().Kind).IsEqualTo(expected);
    }

    [Test]
    public async Task SpacesAroundKeysAndValuesDoNotCount()
    {
        // Act
        Report(" state = blocked : kind = auth : id = login : app = gh ");

        // Assert
        await Assert.That(_sut.ProgramStatus.Single()).IsEqualTo(new ProgramStatusRecord("gh", "login", ProgramState.Blocked, "auth", null, null, null));
    }

    [Test]
    public async Task TheLastOfARepeatedKeyWinsUnlessItIsMalformed()
    {
        // Act
        Report("state=working:state=done:app=make:app=cargo:app=no!");

        // Assert
        var record = _sut.ProgramStatus.Single();
        await Assert.That((record.State, record.App)).IsEqualTo((ProgramState.Done, "cargo"));
    }

    // ---- How long records last ------------------------------------------------------------------

    [Test]
    public async Task OnlyAFullResetDropsRecords()
    {
        // Arrange
        Report("state=done:app=make");

        // Act
        _sut.Feed("\e[?1049h\e[?1049l\e[!p"u8); // the alternate screen and back, a soft reset
        int before = _sut.ProgramStatus.Count;
        _sut.Feed("\ec"u8);

        // Assert
        await Assert.That((before, _sut.ProgramStatus.Count)).IsEqualTo((1, 0));
    }
}
