using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The prompt cache of an agent session, from the end of its transcript (the status line's <c>transcript_path</c>):
/// the last answer's usage gives how much of its input came from the cache and when the cache was last used; the last
/// cache write tells its lifetime (<c>ephemeral_1h_input_tokens</c>: an hour, <c>ephemeral_5m_input_tokens</c>: five
/// minutes). Only the last 256 KB are read.
/// </summary>
internal static class TranscriptCache
{
    public const int TailBytes = 256 * 1024;

    public readonly record struct Info(double? HitPercent, int? TtlSeconds, long? At);

    public static Info? Read(string? path)
    {
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, f.Length - TailBytes);
            f.Seek(start, SeekOrigin.Begin);
            var bytes = new byte[f.Length - start];
            f.ReadExactly(bytes);
            return Parse(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The figures from transcript lines, newest last.</summary>
    internal static Info? Parse(string tail)
    {
        double? hit = null;
        long? at = null;
        int? ttl = null;
        var lines = tail.Split('\n');
        for (int i = lines.Length - 1; i >= 0 && (hit is null || ttl is null); i--)
        {
            if (!MayHaveUse(lines[i]) || ReadUse(lines[i]) is not { } u) continue;
            if (hit is null)
            {
                hit = ShareFromCache(u);
                at = u.At;
            }
            ttl ??= Lifetime(u);
        }
        return hit is null && ttl is null ? null : new Info(hit, ttl, at);
    }

    private static bool MayHaveUse(string line) =>
        line.Contains("\"usage\"", StringComparison.Ordinal) && line.Contains("cache_", StringComparison.Ordinal);

    /// <summary>The share of the input read from the cache; null without input.</summary>
    private static double? ShareFromCache(CacheUse u)
    {
        long total = u.Input + u.Write + u.CacheRead;
        return total > 0 ? 100.0 * u.CacheRead / total : null;
    }

    /// <summary>The cache's lifetime from what was written to it: an hour, five minutes, or unknown.</summary>
    private static int? Lifetime(CacheUse u) => u switch
    {
        { Write1h: > 0 } => 3600,
        { Write5m: > 0 } => 300,
        _ => null,
    };

    private readonly record struct CacheUse(long Input, long Write, long CacheRead, long Write5m, long Write1h, long? At);

    private static CacheUse? ReadUse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object
                || !m.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return null;
            long? at = root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(ts.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) ? when.ToUnixTimeSeconds() : null;
            long w5 = 0, w1 = 0;
            if (u.TryGetProperty("cache_creation", out var cc) && cc.ValueKind == JsonValueKind.Object)
            {
                w5 = Long(cc, "ephemeral_5m_input_tokens");
                w1 = Long(cc, "ephemeral_1h_input_tokens");
            }
            return new CacheUse(Long(u, "input_tokens"), Long(u, "cache_creation_input_tokens"), Long(u, "cache_read_input_tokens"), w5, w1, at);
        }
        catch (JsonException) { return null; }
    }

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n >= 0 ? n : 0;
}
