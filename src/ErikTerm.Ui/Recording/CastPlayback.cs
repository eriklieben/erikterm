using System.Globalization;
using System.Text;

namespace ErikTerm.Ui.Recording;

/// <summary>
/// What to write after a playback step: when <see cref="Reset"/>, the terminal is reset first; then the output of the
/// events <see cref="From"/> up to (not including) <see cref="To"/>.
/// </summary>
public readonly record struct PlaybackStep(bool Reset, int From, int To)
{
    public bool IsEmpty => !Reset && From >= To;
}

/// <summary>
/// Playing a recording back, as pure logic: the position in the recording, the speed, pause, and seeking. The player
/// (App/Recording/PlayTool.cs) feeds it wall-clock time and writes the output events it hands back. A pause longer than
/// the recording's idle_time_limit plays as that limit, as asciinema's player does. Seeking forward writes the
/// skipped output at once; seeking backward can't undo output, so the terminal is reset and everything up to the new
/// position is written again, at once.
/// </summary>
public sealed class CastPlayback
{
    /// <summary>The speeds + and - step through.</summary>
    public static readonly double[] Speeds = [0.25, 0.5, 1, 1.5, 2, 3, 4, 8, 16];

    private readonly double[] _times;
    private readonly string[] _output;
    private int _next;
    private int _speedIndex = 2;

    /// <summary>Seconds into the recording.</summary>
    public double Position { get; private set; }
    /// <summary>When the last output event plays.</summary>
    public double Duration { get; }
    public bool Paused { get; private set; }
    public double Speed => Speeds[_speedIndex];
    /// <summary>Every event has been written.</summary>
    public bool Ended => _next >= _times.Length;
    /// <summary>How many output events there are.</summary>
    public int Count => _times.Length;

    public CastPlayback(IReadOnlyList<CastEvent> events, double? idleTimeLimit)
    {
        var times = new List<double>();
        var output = new List<string>();
        double raw = 0, at = 0;
        foreach (var e in events)
        {
            double gap = Math.Max(0, e.Time - raw);
            raw = Math.Max(raw, e.Time);
            at += idleTimeLimit is > 0 and var limit ? Math.Min(gap, limit) : gap;
            if (e.Code != "o") continue;
            times.Add(at);
            output.Add(e.Data);
        }
        _times = [.. times];
        _output = [.. output];
        Duration = _times.Length > 0 ? _times[^1] : 0;
    }

    /// <summary>Event <paramref name="i"/>'s output text.</summary>
    public string Output(int i) => _output[i];

    /// <summary>Event <paramref name="i"/>'s time in the playback (after the idle cap).</summary>
    public double TimeOf(int i) => _times[i];

    /// <summary>Wall-clock time passed: the position moves at the speed; returns the events now due.</summary>
    public PlaybackStep Advance(double wallSeconds)
    {
        if (Paused || Ended) return new PlaybackStep(false, _next, _next);
        Position = Math.Min(Duration, Position + Math.Max(0, wallSeconds) * Speed);
        return TakeUpTo(Position);
    }

    /// <summary>Moves by <paramref name="seconds"/> (negative: back), within the recording.</summary>
    public PlaybackStep Seek(double seconds) => SeekTo(Position + seconds);

    /// <summary>Goes to <paramref name="target"/> seconds (clamped to the recording).</summary>
    public PlaybackStep SeekTo(double target)
    {
        target = Math.Clamp(target, 0, Duration);
        if (target < Position || target == 0)
        {
            // Back: start over and write everything up to the new position at once.
            Position = target;
            _next = 0;
            var step = TakeUpTo(target);
            return step with { Reset = true };
        }
        Position = target;
        return TakeUpTo(target);
    }

    private PlaybackStep TakeUpTo(double position)
    {
        int from = _next;
        while (_next < _times.Length && _times[_next] <= position) _next++;
        return new PlaybackStep(false, from, _next);
    }

    public void TogglePause() => Paused = !Paused;

    public void Faster() => _speedIndex = Math.Min(Speeds.Length - 1, _speedIndex + 1);

    public void Slower() => _speedIndex = Math.Max(0, _speedIndex - 1);

    /// <summary>Wall-clock seconds until the next event is due; null while paused or at the end.</summary>
    public double? SecondsUntilNext => Paused || Ended ? null : Math.Max(0, (_times[_next] - Position) / Speed);
}

/// <summary>A key the player acts on.</summary>
public enum PlayerKey { None, PauseResume, Back, Forward, Faster, Slower, Quit }

/// <summary>
/// Reads the player's keys from what the terminal sends. The recording plays into the same terminal, so it may have
/// switched on application cursor keys or the kitty keyboard protocol: arrows come as CSI or SS3, and letters may come
/// as CSI u.
/// </summary>
public static class PlayerKeys
{
    public static List<PlayerKey> Parse(ReadOnlySpan<byte> input)
    {
        var keys = new List<PlayerKey>();
        int i = 0;
        while (i < input.Length)
        {
            byte b = input[i];
            if (b == 0x1B && i + 1 < input.Length && input[i + 1] is (byte)']' or (byte)'P' or (byte)'_' or (byte)'^')
            {
                i = SkipString(input, i + 2); // a reply to a query the recording made (OSC 11 colours, DCS): not keys
                continue;
            }
            if (b == 0x1B && i + 1 < input.Length && (input[i + 1] == (byte)'[' || input[i + 1] == (byte)'O'))
            {
                int next = ReadSequence(input, i, keys);
                if (next < 0) break;
                i = next;
                continue;
            }
            keys.Add(Plain(b));
            i++;
        }
        keys.RemoveAll(k => k == PlayerKey.None);
        return keys;
    }

    /// <summary>
    /// Reads the CSI or SS3 sequence at <paramref name="i"/> into <paramref name="keys"/>; returns the index after it, or
    /// -1 when it is cut off at the end of the input.
    /// </summary>
    private static int ReadSequence(ReadOnlySpan<byte> input, int i, List<PlayerKey> keys)
    {
        int end = i + 2;
        while (end < input.Length && (input[end] < 0x40 || input[end] > 0x7E)) end++; // parameters up to the final byte
        if (end >= input.Length) return -1;
        // X10 mouse (the recording turned mouse reporting on): CSI M and three raw bytes.
        if (input[end] == (byte)'M' && end == i + 2 && input[i + 1] == (byte)'[') return Math.Min(input.Length, end + 4);
        keys.Add(Sequence(input[(i + 2)..end], input[end]));
        return end + 1;
    }

    /// <summary>The index after a string sequence's BEL or string terminator (ESC backslash), or the end.</summary>
    private static int SkipString(ReadOnlySpan<byte> input, int i)
    {
        for (; i < input.Length; i++)
        {
            if (input[i] == 0x07) return i + 1;
            if (input[i] == 0x1B && i + 1 < input.Length && input[i + 1] == (byte)'\\') return i + 2;
        }
        return input.Length;
    }

    private static PlayerKey Sequence(ReadOnlySpan<byte> parameters, byte final)
    {
        switch (final)
        {
            case (byte)'C': return PlayerKey.Forward;
            case (byte)'D': return PlayerKey.Back;
            case (byte)'u': return KittyKey(parameters);
            default: return PlayerKey.None;
        }
    }

    /// <summary>kitty: CSI code[:alternates][;modifiers[:event]] u. Only presses without Ctrl/Alt count.</summary>
    private static PlayerKey KittyKey(ReadOnlySpan<byte> parameters)
    {
        string text = Encoding.ASCII.GetString(parameters);
        string[] parts = text.Split(';');
        if (!int.TryParse(parts[0].Split(':')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int code)) return PlayerKey.None;
        if (parts.Length > 1)
        {
            string[] mod = parts[1].Split(':');
            if (mod.Length > 1 && mod[1] == "3") return PlayerKey.None; // a release
            if (int.TryParse(mod[0], NumberStyles.None, CultureInfo.InvariantCulture, out int m) && ((m - 1) & ~1) != 0)
                return code == 'c' && ((m - 1) & 4) != 0 ? PlayerKey.Quit : PlayerKey.None; // Ctrl+C quits; other chords don't count
        }
        return code is >= 0 and < 128 ? Plain((byte)code) : PlayerKey.None;
    }

    private static PlayerKey Plain(byte b) => b switch
    {
        (byte)' ' => PlayerKey.PauseResume,
        (byte)'q' or (byte)'Q' or 0x03 => PlayerKey.Quit,
        (byte)'+' or (byte)'=' => PlayerKey.Faster,
        (byte)'-' or (byte)'_' => PlayerKey.Slower,
        _ => PlayerKey.None,
    };
}

/// <summary>The player's window title: where it is, how fast, and whether the recording's size matches the pane.</summary>
public static class PlayerTitle
{
    public static string Format(string name, CastPlayback playback, string? sizeNote)
    {
        var sb = new StringBuilder();
        sb.Append(StateMark(playback));
        sb.Append(name).Append(" · ").Append(Clock(playback.Position)).Append(" / ").Append(Clock(playback.Duration));
        if (Math.Abs(playback.Speed - 1) > 1e-9) sb.Append(" · ").Append(playback.Speed.ToString("0.##", CultureInfo.InvariantCulture)).Append('×');
        if (sizeNote is not null) sb.Append(" · ").Append(sizeNote);
        return sb.ToString();
    }

    private static string StateMark(CastPlayback playback)
    {
        if (playback.Ended) return "■ ";
        return playback.Paused ? "⏸ " : "▶ ";
    }

    /// <summary>"0:42", "12:05", "1:02:03".</summary>
    public static string Clock(double seconds)
    {
        long s = (long)Math.Floor(Math.Max(0, seconds));
        return s >= 3600
            ? string.Create(CultureInfo.InvariantCulture, $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
    }

    /// <summary>Null when the sizes match; otherwise what to say ("recorded at 120×40, pane is 80×24").</summary>
    public static string? SizeNote(int castCols, int castRows, int paneCols, int paneRows) =>
        castCols == paneCols && castRows == paneRows ? null
            : string.Create(CultureInfo.InvariantCulture, $"recorded at {castCols}×{castRows}, pane is {paneCols}×{paneRows}");
}
