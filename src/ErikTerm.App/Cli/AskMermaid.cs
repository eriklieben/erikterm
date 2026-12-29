using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Cli;

/// <summary>Why a diagram can't be drawn, said on the page.</summary>
public sealed class MermaidMissingException(string message) : Exception(message)
{
    /// <summary>The user may allow the download: the page asks.</summary>
    public bool Asks { get; init; }
}

/// <summary>
/// Mermaid (MIT), which draws a page's diagrams. It isn't part of erikterm: the first page with a diagram asks
/// the user, and then it is downloaded from the npm registry and kept in erikterm's state folder, so later ones work offline. Once a week a newer
/// version is looked for, for the next page: one of the same major version (the one ask.js was tried with) that has been
/// out for a week, so that a bad release has been noticed. Every download must have the checksum npm lists for it; that
/// of the first version is here.
/// </summary>
/// <param name="folder">Where it is kept: "mermaid-13.0.0.js".</param>
/// <param name="download">Fetches an address to a file; null: done, else why not.</param>
internal sealed class AskMermaid(string folder, Func<string, string, string?> download, TimeProvider time)
{
    public const string FirstVersion = "13.0.0";
    private const string FirstIntegrity = "sha512-0Uk8PJOpT+swi1Pl+tuja0rpeBFNpC8KXNQwFqyBvggxR3ywmM6fA4JJDSJCTjFvPHSjlly7dsuedjHZR4GGIQ==";
    private const string Registry = "https://registry.npmjs.org/mermaid", InPackage = "package/dist/mermaid.min.js", Prefix = "mermaid-", Suffix = ".js", CheckedFile = "mermaid-checked", DeclinedFile = "mermaid-declined";
    /// <summary>What <see cref="MermaidMissingException"/> says when it <see cref="MermaidMissingException.Asks"/>: the user hasn't been asked yet, or said "not now" before.</summary>
    public const string Ask = "ask", Declined = "declined";
    private const int MaxScript = 16 * 1024 * 1024;
    private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(7), MinAge = TimeSpan.FromDays(7);
    private readonly Lock _gate = new();

    /// <summary>The script that is kept.</summary>
    /// <exception cref="MermaidMissingException">There is none: the user is to be asked first (<see cref="Allow"/>).</exception>
    public byte[] Script()
    {
        lock (_gate)
        {
            try
            {
                if (Kept() is { } kept) return File.ReadAllBytes(PathOf(kept));
                throw new MermaidMissingException(File.Exists(Path.Combine(folder, DeclinedFile)) ? Declined : Ask) { Asks = true };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MermaidMissingException($"Mermaid can't be read: {ex.Message}"); }
        }
    }

    /// <summary>The user's answer. Yes: it is downloaded now. No: later pages don't bring it up by themselves.</summary>
    /// <exception cref="MermaidMissingException">It can't be downloaded.</exception>
    public void Allow(bool allowed)
    {
        lock (_gate)
        {
            try
            {
                if (Kept() is not null) return;
                StateFolder.Ensure(folder);
                if (!allowed)
                {
                    File.WriteAllBytes(Path.Combine(folder, DeclinedFile), []);
                    return;
                }
                Fetch(new Release(Version.Parse(FirstVersion), Tarball(FirstVersion), FirstIntegrity));
                Remove(Path.Combine(folder, DeclinedFile));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new MermaidMissingException($"Mermaid couldn't be downloaded: {ex.Message}");
            }
        }
    }

    /// <summary>Looks for a newer version when a week has passed. What goes wrong waits for the next week: the one that is kept works.</summary>
    public void Update()
    {
        lock (_gate)
        {
            string stamp = Path.Combine(folder, CheckedFile), list = Path.Combine(folder, "mermaid-versions.tmp");
            try
            {
                if (Kept() is not { } kept || (File.Exists(stamp) && time.GetUtcNow() - File.GetLastWriteTimeUtc(stamp) < CheckEvery)) return;
                File.WriteAllBytes(stamp, []);
                File.SetLastWriteTimeUtc(stamp, time.GetUtcNow().UtcDateTime);
                if (download(Registry, list) is not null || Newest(File.ReadAllBytes(list), kept, time.GetUtcNow()) is not { } newer) return;
                Fetch(newer);
                File.Delete(PathOf(kept));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { /* next week again */ }
            finally { Remove(list); }
        }
    }

    internal sealed record Release(Version Version, string Address, string Integrity);

    /// <summary>The newest version npm lists that may replace <paramref name="kept"/>; null for none.</summary>
    internal static Release? Newest(byte[] registry, Version kept, DateTimeOffset now)
    {
        using var json = JsonDocument.Parse(registry);
        if (!json.RootElement.TryGetProperty("versions", out var versions) || !json.RootElement.TryGetProperty("time", out var times)) return null;
        Release? newest = null;
        foreach (var entry in versions.EnumerateObject())
        {
            // "13.1.0-beta.2" is no Version.
            if (!Version.TryParse(entry.Name, out var version) || version.Major != kept.Major || version <= (newest?.Version ?? kept)) continue;
            if (entry.Value.TryGetProperty("deprecated", out _)) continue;
            if (!times.TryGetProperty(entry.Name, out var at) || !at.TryGetDateTimeOffset(out var published) || now - published < MinAge) continue;
            if (entry.Value.TryGetProperty("dist", out var dist) && dist.TryGetProperty("integrity", out var integrity) && integrity.GetString() is { } sum)
                newest = new Release(version, Tarball(entry.Name), sum);
        }
        return newest;
    }

    private static string Tarball(string version) => $"{Registry}/-/mermaid-{version}.tgz";

    private void Fetch(Release release)
    {
        string package = Path.Combine(folder, "mermaid-package.tmp"), script = Path.Combine(folder, "mermaid-script.tmp");
        try
        {
            if (download(release.Address, package) is { } problem) throw new IOException(problem);
            byte[] bytes = File.ReadAllBytes(package);
            if ("sha512-" + Convert.ToBase64String(SHA512.HashData(bytes)) != release.Integrity) throw new InvalidDataException("the download isn't what npm lists");
            File.WriteAllBytes(script, Unpacked(bytes));
            File.Move(script, PathOf(release.Version), overwrite: true); // whole or not at all
        }
        finally
        {
            Remove(package);
            Remove(script);
        }
    }

    private static byte[] Unpacked(byte[] package)
    {
        using var gzip = new GZipStream(new MemoryStream(package), CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.Name != InPackage || entry.DataStream is not { } data) continue;
            if (entry.Length > MaxScript) break;
            var script = new byte[entry.Length];
            data.ReadExactly(script);
            return script;
        }
        throw new InvalidDataException("its package has no script");
    }

    private Version? Kept()
    {
        if (!Directory.Exists(folder)) return null;
        return Directory.EnumerateFiles(folder, Prefix + "*" + Suffix)
            .Select(f => Version.TryParse(Path.GetFileName(f)[Prefix.Length..^Suffix.Length], out var v) && v.Major == Version.Parse(FirstVersion).Major ? v : null).Max();
    }

    private string PathOf(Version version) => Path.Combine(folder, Prefix + version + Suffix);

    private static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next download writes over it */ }
    }

    /// <summary>With curl, which Linux, macOS and Windows come with; it uses the user's proxy settings. HTTPS only, also after a redirect.</summary>
    public static string? Curl(string url, string path)
    {
        var result = ToolRunner.Run(["curl", "--silent", "--show-error", "--fail", "--location", "--proto", "=https", "--max-time", "25", "--max-filesize", "33554432", "--output", path, url], null, 27_000);
        if (result.Ok) return null;
        if (result.TimedOut) return "it took too long";
        return result.StartError ?? (result.Stderr.Trim() is { Length: > 0 } said ? said : $"curl ended with {result.ExitCode}");
    }

    public static AskMermaid Default() =>
        new(Path.Combine(Path.GetDirectoryName(SshCommand.DefaultCachePath(Environment.GetEnvironmentVariable))!, "mermaid"), Curl, TimeProvider.System);
}
