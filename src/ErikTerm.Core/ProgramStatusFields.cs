using System.Buffers;
using System.Text;

namespace ErikTerm.Core;

/// <summary>
/// The <c>key=value</c> pairs of one OSC 7501 report, checked against the protocol's limits (Program Status rev 0.4). A
/// report over a limit is refused whole; a malformed pair and an unknown key are skipped; the last of a repeated key wins.
/// </summary>
internal ref struct ProgramStatusFields
{
    private const int MaxSequenceBytes = 4096;
    private const int FramingBytes = 9; // ESC ] 7501 ; before the pairs and ESC \ after them
    private const int MaxKeyBytes = 16;
    private const int MaxAppBytes = 32;
    private const int MaxIdBytes = 128;
    private const int MaxIdSegmentBytes = 32;
    private const int MaxIdLevels = 8;
    private const int MaxTitleBytes = 192, MaxTitleEncodedBytes = 256;
    private const int MaxMessageBytes = 2048, MaxMessageEncodedBytes = 2732;

    private static readonly SearchValues<byte> ValueBytes = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.,+/=-"u8);
    private static readonly SearchValues<byte> NameBytes = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.+-"u8);

    private ReadOnlySpan<byte> _app, _id, _kind, _progress, _title, _message;
    private bool _hasId;

    public ReadOnlySpan<byte> State { get; private set; }

    /// <summary>Reads the pairs; false when the report exceeds a limit.</summary>
    public static bool TryRead(ReadOnlySpan<byte> arg, out ProgramStatusFields fields)
    {
        fields = default;
        if (arg.Length > MaxSequenceBytes - FramingBytes) return false;
        foreach (var range in arg.Split((byte)':'))
            if (!fields.TryAdd(arg[range])) return false;
        return true;
    }

    /// <summary>Takes one pair, or skips it when it is malformed; false when it exceeds a limit.</summary>
    private bool TryAdd(ReadOnlySpan<byte> pair)
    {
        int eq = pair.IndexOf((byte)'=');
        if (eq < 0) return true;
        var key = Trim(pair[..eq]);
        var value = Trim(pair[(eq + 1)..]);
        if (key.Length > MaxKeyBytes || value.Length > MaxValueBytes(key)) return false;
        // A malformed id is kept, for TryGetId to refuse: skipping it would make this a report about the main record.
        if (key.SequenceEqual("id"u8))
        {
            _id = value;
            _hasId = true;
        }
        else if (!value.ContainsAnyExcept(ValueBytes)) Set(key, value);
        return true;
    }

    private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> text) => text.Trim(" \t\r\n"u8);

    private static int MaxValueBytes(ReadOnlySpan<byte> key)
    {
        if (key.SequenceEqual("msg"u8)) return MaxMessageEncodedBytes;
        if (key.SequenceEqual("title"u8)) return MaxTitleEncodedBytes;
        if (key.SequenceEqual("id"u8)) return MaxIdBytes;
        return key.SequenceEqual("app"u8) ? MaxAppBytes : MaxSequenceBytes;
    }

    private void Set(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (key.SequenceEqual("state"u8)) State = value;
        else if (key.SequenceEqual("app"u8)) _app = value;
        else if (key.SequenceEqual("kind"u8)) _kind = value;
        else if (key.SequenceEqual("progress"u8)) _progress = value;
        else if (key.SequenceEqual("title"u8)) _title = value;
        else if (key.SequenceEqual("msg"u8)) _message = value;
    }

    /// <summary>The id, null when the report has none (the main record); false when it has one that isn't a valid path.</summary>
    public readonly bool TryGetId(out string? id)
    {
        id = null;
        if (!_hasId) return true;
        int levels = 0;
        foreach (var range in _id.Split((byte)'/'))
            if (++levels > MaxIdLevels || !IsName(_id[range], MaxIdSegmentBytes)) return false;
        id = Encoding.ASCII.GetString(_id);
        return true;
    }

    /// <summary>The decoded title and message, null when absent; false when either can't be decoded or shown.</summary>
    public readonly bool TryGetText(out string? title, out string? message)
    {
        message = null;
        return AgentSignals.TryDecodeStatusText(_title, MaxTitleBytes, out title)
            && AgentSignals.TryDecodeStatusText(_message, MaxMessageBytes, out message);
    }

    public readonly string AppOrEmpty() => IsName(_app, MaxAppBytes) ? Encoding.ASCII.GetString(_app) : "";

    /// <summary>What a blocked program waits for; null for one the protocol doesn't have.</summary>
    public readonly string? KindOrNull()
    {
        if (_kind.SequenceEqual("permission"u8)) return "permission";
        if (_kind.SequenceEqual("question"u8)) return "question";
        return _kind.SequenceEqual("auth"u8) ? "auth" : null;
    }

    /// <summary>0–100; null (busy, no percentage known) for anything else.</summary>
    public readonly int? ProgressOrNull() =>
        !_progress.ContainsAnyExceptInRange((byte)'0', (byte)'9') && int.TryParse(_progress, out int percent) && percent <= 100 ? percent : null;

    private static bool IsName(ReadOnlySpan<byte> text, int maxBytes) =>
        !text.IsEmpty && text.Length <= maxBytes && !text.ContainsAnyExcept(NameBytes);
}
