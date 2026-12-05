using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ErikTerm.Ui.Recording;

/// <summary>
/// The first line of an asciicast v2 file (https://docs.asciinema.org/manual/asciicast/v2/): the terminal's size when
/// the recording started, when that was, and what it was.
/// </summary>
public sealed record CastHeader
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Unix time in seconds; null: not given.</summary>
    public long? Timestamp { get; init; }
    /// <summary>Longest pause kept, in seconds (asciinema's idle_time_limit); null: every pause as it was.</summary>
    public double? IdleTimeLimit { get; init; }
    public string? Title { get; init; }
    /// <summary>TERM and SHELL, as asciinema records them.</summary>
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();
}

/// <summary>One line after the header: seconds since the start, the kind ("o" output, "i" input, "r" resize, "m" marker) and its text.</summary>
public readonly record struct CastEvent(double Time, string Code, string Data);

/// <summary>Writes asciicast v2 lines: JSON with control characters escaped, other text as UTF-8, one line each.</summary>
public static class Asciicast
{
    /// <summary>Plain UTF-8 for text, \u escapes for control characters and the JSON specials only.</summary>
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = false };

    /// <summary>The header line (without its newline).</summary>
    public static byte[] HeaderLine(CastHeader header)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            w.WriteStartObject();
            w.WriteNumber("version", 2);
            w.WriteNumber("width", header.Width);
            w.WriteNumber("height", header.Height);
            if (header.Timestamp is { } ts) w.WriteNumber("timestamp", ts);
            if (header.IdleTimeLimit is { } limit) w.WriteNumber("idle_time_limit", limit);
            if (header.Title is { Length: > 0 } title) w.WriteString("title", Valid(title));
            if (header.Env.Count > 0)
            {
                w.WriteStartObject("env");
                foreach (var (key, value) in header.Env) w.WriteString(Valid(key), Valid(value));
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Appends one event line and its newline to <paramref name="into"/>.</summary>
    public static void WriteEvent(IBufferWriter<byte> into, double time, string code, ReadOnlySpan<char> data)
    {
        using (var w = new Utf8JsonWriter(into, Options))
        {
            w.WriteStartArray();
            w.WriteRawValue(FormatTime(time), skipInputValidation: true);
            w.WriteStringValue(code);
            w.WriteStringValue(data);
            w.WriteEndArray();
        }
        into.Write("\n"u8);
    }

    /// <summary>Text with any unpaired surrogate replaced (U+FFFD): the JSON writer refuses invalid UTF-16.</summary>
    private static string Valid(string text) => System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>Seconds with microsecond precision, as asciinema writes them ("1.250000" → "1.25").</summary>
    public static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        return seconds.ToString("0.######", CultureInfo.InvariantCulture);
    }

    /// <summary>The text of a recording's resize event: "120x40".</summary>
    public static string ResizeData(int cols, int rows) => cols.ToString(CultureInfo.InvariantCulture) + "x" + rows.ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads "120x40"; false when it isn't a size.</summary>
    public static bool TryParseResize(string data, out int cols, out int rows)
    {
        cols = rows = 0;
        int x = data.IndexOf('x');
        return x > 0
            && int.TryParse(data.AsSpan(0, x), NumberStyles.None, CultureInfo.InvariantCulture, out cols)
            && int.TryParse(data.AsSpan(x + 1), NumberStyles.None, CultureInfo.InvariantCulture, out rows)
            && cols > 0 && rows > 0;
    }
}
