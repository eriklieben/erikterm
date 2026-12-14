using System.Text;
using System.Text.Json;

namespace ErikTerm.App.Cli;

/// <summary>
/// Which session a Claude Code session was forked from, out of its transcript (the status line's <c>transcript_path</c>):
/// a <c>derived-from</c> record near the top lists the sessions it came from and how (<c>via</c>). A fork carries on its
/// parent's cost and durations under a new id; <c>compact</c> entries are a session's own history and <c>subprocess</c>
/// ones start at 0, so neither counts. Only the first 256 KB are read.
/// </summary>
internal static class TranscriptFork
{
    public const int HeadBytes = 256 * 1024;

    public static string? ParentOf(string? path, string? sessionId)
    {
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[(int)Math.Min(f.Length, HeadBytes)];
            f.ReadExactly(bytes);
            return Parse(Encoding.UTF8.GetString(bytes), sessionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The parent from transcript lines: the last record's forked or resumed session other than itself.</summary>
    internal static string? Parse(string head, string? sessionId)
    {
        string? parent = null;
        foreach (var line in head.Split('\n').Where(l => l.Contains("\"derived-from\"", StringComparison.Ordinal)))
            parent = ReadRecord(line, sessionId) ?? parent;
        return parent;
    }

    private static string? ReadRecord(string line, string? sessionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "derived-from"
                || !root.TryGetProperty("sessions", out var sessions) || sessions.ValueKind != JsonValueKind.Array) return null;
            return sessions.EnumerateArray()
                .Where(s => s.ValueKind == JsonValueKind.Object && Text(s, "via") is "fork" or "resume" && Text(s, "id") != sessionId)
                .Select(s => Text(s, "id"))
                .LastOrDefault();
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
