using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ErikTerm.App.Cli;

namespace ErikTerm.Tests;

/// <summary>Where a page's diagrams get Mermaid from: kept once downloaded, renewed carefully, and never anything npm doesn't list.</summary>
public sealed class AskMermaidTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 20, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("et-mermaid-").FullName;
    private readonly List<string> _asked = [];

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At { get; set; } = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    private static byte[] Package(string script, string name = "package/dist/mermaid.min.js")
    {
        var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(script)) });
        return bytes.ToArray();
    }

    private static string Sum(byte[] package) => "sha512-" + Convert.ToBase64String(SHA512.HashData(package));

    private static string Listed(params (string Version, string Published, string Sum, bool Deprecated)[] all) =>
        "{\"versions\":{" + string.Join(',', all.Select(v => $"\"{v.Version}\":{{\"dist\":{{\"integrity\":\"{v.Sum}\"}}{(v.Deprecated ? ",\"deprecated\":\"no\"" : "")}}}"))
        + "},\"time\":{" + string.Join(',', all.Select(v => $"\"{v.Version}\":\"{v.Published}\"")) + "}}";

    /// <summary>A registry with these addresses; any other one "isn't there".</summary>
    private AskMermaid From(TimeProvider clock, params (string Url, byte[] Body)[] there) => new(_dir, (url, path) =>
    {
        _asked.Add(url);
        foreach (var (address, body) in there)
            if (address == url)
            {
                File.WriteAllBytes(path, body);
                return null;
            }
        return "it isn't there";
    }, clock);

    private void Keep(string version, string script) => File.WriteAllText(Path.Combine(_dir, $"mermaid-{version}.js"), script);
    private string[] Files() => [.. Directory.GetFiles(_dir).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    [Test]
    public async Task TheKeptScriptNeedsNoNetwork()
    {
        // Arrange
        Keep("13.0.0", "old");
        Keep("13.2.0", "new");
        Keep("14.0.0", "another major");

        // Act
        byte[] script = From(new Clock()).Script();

        // Assert
        await Assert.That(Encoding.UTF8.GetString(script)).IsEqualTo("new");
        await Assert.That(_asked).IsEmpty();
    }

    [Test]
    public async Task AFirstDownloadThatIsNotTheRightOneIsRefused()
    {
        // Arrange
        var mermaid = From(new Clock(), ("https://registry.npmjs.org/mermaid/-/mermaid-13.0.0.tgz", Package("something else")));

        // Act
        var refused = Assert.Throws<MermaidMissingException>(() => mermaid.Allow(true));

        // Assert
        await Assert.That(refused.Message).Contains("isn't what npm lists");
        await Assert.That(Files()).IsEmpty();
    }

    [Test]
    public async Task WithoutANetworkItSaysWhy()
    {
        // Act
        var missing = Assert.Throws<MermaidMissingException>(() => From(new Clock()).Allow(true));

        // Assert
        await Assert.That(missing.Message).IsEqualTo("Mermaid couldn't be downloaded: it isn't there");
    }

    [Test]
    public async Task NothingIsDownloadedBeforeTheUserAllowsIt()
    {
        // Arrange
        var mermaid = From(new Clock());

        // Act
        var first = Assert.Throws<MermaidMissingException>(() => mermaid.Script());
        mermaid.Update();
        mermaid.Allow(false);
        var later = Assert.Throws<MermaidMissingException>(() => mermaid.Script());

        // Assert
        await Assert.That((first.Message, first.Asks)).IsEqualTo((AskMermaid.Ask, true));
        await Assert.That((later.Message, later.Asks)).IsEqualTo((AskMermaid.Declined, true));
        await Assert.That(_asked).IsEmpty();
    }

    [Test]
    public async Task AWeekLaterANewerVersionReplacesTheKeptOne()
    {
        // Arrange
        Keep("13.0.0", "old");
        byte[] package = Package("new");
        var clock = new Clock();
        var mermaid = From(clock, ("https://registry.npmjs.org/mermaid", Encoding.UTF8.GetBytes(Listed(("13.1.0", "2027-01-05T00:00:00Z", Sum(package), false)))),
            ("https://registry.npmjs.org/mermaid/-/mermaid-13.1.0.tgz", package));

        // Act
        mermaid.Update();
        string script = Encoding.UTF8.GetString(mermaid.Script());
        int asked = _asked.Count;
        clock.At = Now.AddDays(6);
        mermaid.Update();
        int soon = _asked.Count;
        clock.At = Now.AddDays(8);
        mermaid.Update();

        // Assert
        await Assert.That(script).IsEqualTo("new");
        await Assert.That(Files()).IsEquivalentTo(["mermaid-13.1.0.js", "mermaid-checked"]);
        await Assert.That((asked, soon, _asked.Count)).IsEqualTo((2, 2, 3));
    }

    [Test]
    [Arguments("the wrong sum")]
    [Arguments("no script")]
    [Arguments("no list")]
    public async Task AnUpdateThatGoesWrongLeavesTheKeptOne(string what)
    {
        // Arrange
        Keep("13.0.0", "old");
        byte[] package = Package("new", what == "no script" ? "package/README.md" : "package/dist/mermaid.min.js");
        string sum = what == "the wrong sum" ? "sha512-AAAA" : Sum(package);
        var mermaid = From(new Clock(), ("https://registry.npmjs.org/mermaid", Encoding.UTF8.GetBytes(what == "no list" ? "<html>" : Listed(("13.1.0", "2027-01-05T00:00:00Z", sum, false)))),
            ("https://registry.npmjs.org/mermaid/-/mermaid-13.1.0.tgz", package));

        // Act
        mermaid.Update();

        // Assert
        await Assert.That(Files()).IsEquivalentTo(["mermaid-13.0.0.js", "mermaid-checked"]);
        await Assert.That(Encoding.UTF8.GetString(mermaid.Script())).IsEqualTo("old");
    }

    [Test]
    public async Task OnlyASettledReleaseOfTheSameMajorVersionIsTaken()
    {
        // Arrange
        byte[] registry = Encoding.UTF8.GetBytes(Listed(
            ("13.0.0", "2026-12-16T00:00:00Z", "a", false), ("13.0.9", "2027-01-02T00:00:00Z", "b", false), ("13.0.10", "2027-01-03T00:00:00Z", "c", false),
            ("13.1.0", "2027-01-04T00:00:00Z", "d", true), ("13.1.1-beta.1", "2027-01-04T00:00:00Z", "e", false),
            ("13.2.0", "2027-01-19T00:00:00Z", "f", false), ("14.0.0", "2027-01-05T00:00:00Z", "g", false)));

        // Act
        var newest = AskMermaid.Newest(registry, new Version(13, 0, 0), Now);
        var none = AskMermaid.Newest(registry, new Version(13, 0, 10), Now);

        // Assert
        await Assert.That(newest).IsEqualTo(new AskMermaid.Release(new Version(13, 0, 10), "https://registry.npmjs.org/mermaid/-/mermaid-13.0.10.tgz", "c"));
        await Assert.That(none).IsNull();
    }
}
