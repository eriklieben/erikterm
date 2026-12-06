using System.Globalization;
using System.Text.Json;

namespace ErikTerm.Ui.Recording;

/// <summary>A file that isn't an asciicast v2 recording erikterm can play, with what is wrong in plain words.</summary>
public sealed class CastFormatException(string message) : Exception(message);

/// <summary>
/// An asciicast v2 recording, read whole: erikterm's own and asciinema's. Version 1 (one JSON document) and version 3
/// (relative times, a "term" object) are refused with a message saying so. A last line cut off half way (a recording
/// that never finished) is left out; any other line that isn't an event is an error naming the line.
/// </summary>
public sealed class CastFile
{
    public required CastHeader Header { get; init; }
    public required IReadOnlyList<CastEvent> Events { get; init; }
    /// <summary>The last line was cut off and left out.</summary>
    public bool Truncated { get; init; }

    public static CastFile Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new CastFormatException("no such file");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CastFormatException($"can't read it: {ex.Message}");
        }
        return Parse(text);
    }

    public static CastFile Parse(string text)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var lines = text.Split('\n');
        int first = 0;
        while (first < lines.Length && lines[first].Trim().Length == 0) first++;
        if (first == lines.Length) throw new CastFormatException("the file is empty");

        var header = ReadHeader(lines[first].TrimEnd('\r'), text);
        var events = ReadEvents(lines, first + 1, text.EndsWith('\n'), out bool truncated);
        return new CastFile { Header = header, Events = events, Truncated = truncated };
    }

    /// <summary>The event lines from <paramref name="start"/> on; <paramref name="truncated"/> when the last one was cut off.</summary>
    private static List<CastEvent> ReadEvents(string[] lines, int start, bool endsWithNewline, out bool truncated)
    {
        var events = new List<CastEvent>();
        truncated = false;
        double last = 0;
        for (int i = start; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line.Trim().Length == 0) continue;
            if (!TryReadEvent(line, out var e, out string problem))
            {
                if (i == lines.Length - 1 && !endsWithNewline)
                {
                    truncated = true; // the recording stopped mid-line
                    break;
                }
                throw new CastFormatException($"line {i + 1}: {problem}");
            }
            if (e.Time < last) e = e with { Time = last }; // out of order: keep the order of the file
            last = e.Time;
            events.Add(e);
        }
        return events;
    }

    private static CastHeader ReadHeader(string line, string whole)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            // asciicast v1 is one JSON document over many lines.
            if (VersionOfWhole(whole) is { } v) throw Unsupported(v);
            throw new CastFormatException("not an asciicast recording: the first line isn't a JSON header");
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new CastFormatException("not an asciicast recording: the first line isn't a JSON object");
            if (!root.TryGetProperty("version", out var version) || !version.TryGetInt32(out int v))
                throw new CastFormatException("not an asciicast recording: the header has no version");
            if (v != 2) throw Unsupported(v);
            return HeaderOf(root);
        }
    }

    /// <summary>A v2 header's fields: the size it must have, and what else it says.</summary>
    private static CastHeader HeaderOf(JsonElement root)
    {
        int width = PositiveInt(root, "width"), height = PositiveInt(root, "height");
        long? timestamp = root.TryGetProperty("timestamp", out var ts) && ts.TryGetInt64(out long t) ? t : null;
        double? idle = root.TryGetProperty("idle_time_limit", out var il) && il.ValueKind == JsonValueKind.Number && il.GetDouble() > 0 ? il.GetDouble() : null;
        string? title = root.TryGetProperty("title", out var ti) && ti.ValueKind == JsonValueKind.String ? ti.GetString() : null;
        return new CastHeader { Width = width, Height = height, Timestamp = timestamp, IdleTimeLimit = idle, Title = title, Env = EnvOf(root) };
    }

    /// <summary>The header's env: its string values (others are skipped).</summary>
    private static Dictionary<string, string> EnvOf(JsonElement root)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("env", out var e) && e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String))
                env[p.Name] = p.Value.GetString()!;
        return env;
    }

    private static int PositiveInt(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var p) && p.TryGetInt32(out int n) && n > 0) return n;
        throw new CastFormatException($"the header's {name} is missing or not a positive number");
    }

    private static int? VersionOfWhole(string whole)
    {
        try
        {
            using var doc = JsonDocument.Parse(whole);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out int n) ? n : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CastFormatException Unsupported(int version) => version switch
    {
        1 => new CastFormatException("this is an asciicast v1 recording; erikterm plays v2. Convert it with asciinema 3: asciinema convert -f asciicast-v2 IN OUT"),
        3 => new CastFormatException("this is an asciicast v3 recording; erikterm plays v2. Convert it with: asciinema convert -f asciicast-v2 IN OUT"),
        _ => new CastFormatException($"asciicast version {version.ToString(CultureInfo.InvariantCulture)} isn't supported; erikterm plays v2"),
    };

    /// <summary>One event line: [time, "code", "data"].</summary>
    public static bool TryReadEvent(string line, out CastEvent e, out string problem)
    {
        e = default;
        problem = "";
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 3)
            {
                problem = "expected an event: [time, \"code\", \"data\"]";
                return false;
            }
            var time = root[0];
            var code = root[1];
            var data = root[2];
            if (time.ValueKind != JsonValueKind.Number || !time.TryGetDouble(out double t) || t < 0 || !double.IsFinite(t))
            {
                problem = "the event's time isn't a number of seconds";
                return false;
            }
            if (code.ValueKind != JsonValueKind.String || data.ValueKind != JsonValueKind.String)
            {
                problem = "the event's code and data must be strings";
                return false;
            }
            e = new CastEvent(t, code.GetString()!, data.GetString()!);
            return true;
        }
        catch (JsonException ex)
        {
            problem = "not valid JSON (" + ex.Message.Split('.')[0] + ")";
            return false;
        }
    }
}
