using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.Config;

namespace ErikTerm.App.Notifications;

/// <summary>
/// The process's output alerts ([[alert]] in the config) and whether they are paused (palette: Pause Output Alerts).
/// Shared by every pane's <see cref="OutputAlertMatcher"/>, which reads it from the pane's reader thread; the main
/// thread swaps <see cref="Rules"/> when the config is reloaded.
/// </summary>
internal sealed class OutputAlertSet
{
    private volatile IReadOnlyList<OutputAlertRule> _rules = [];
    private volatile bool _paused;

    public IReadOnlyList<OutputAlertRule> Rules { get => _rules; set => _rules = value; }

    /// <summary>Pause Output Alerts: nothing is matched (temporary pane rules included) until resumed. Not saved.</summary>
    public bool Paused { get => _paused; set => _paused = value; }

    /// <summary>The time limit for the temporary pane rules (Alert When This Pane Prints…): tests give their own.</summary>
    public TimeSpan MatchTimeout { get; init; } = OutputAlerts.MatchTimeout;
}

/// <summary>A line that matched a rule, found on the reader thread and handled on the main thread (WindowOutputAlerts.cs).</summary>
/// <param name="Once">The pane's temporary rule (Alert When This Pane Prints…), used up by this match.</param>
internal readonly record struct AlertHit(OutputAlertRule Rule, string Line, bool Once);

/// <summary>
/// One pane's output alerts, fed every chunk the pane's program prints, on the reader thread, after the terminal has
/// it and outside the terminal lock. It keeps the text of the line being printed (escape sequences dropped, a carriage
/// return starting the line over the way the screen shows it) and matches it against the rules only once a newline
/// completes it, so a line split across reads matches once, whole. Redraws, scrollback reflow and session restore
/// never come through here: only what the program writes.
/// <para>It must never slow output down, so:</para>
/// <list type="bullet">
/// <item>no rules (and no temporary rule), or paused: nothing is looked at;</item>
/// <item>a budget per pane per second: <see cref="MaxBytesPerSecond"/> scanned and <see cref="MaxLinesPerSecond"/>
///   matched; past it, output is skipped until the next second (a flood is checked only at its start);</item>
/// <item>only the first <see cref="MaxLineBytes"/> bytes of a line are kept and matched; no allocation unless a line matches;</item>
/// <item>a rule that matched waits <see cref="RepeatMs"/> before it can match again in this pane, so a burst of errors is one alert;</item>
/// <item>while a full-screen program has the alternate screen, lines aren't matched (it repaints, it doesn't print lines).</item>
/// </list>
/// Hits queue up in <see cref="Hits"/> (at most <see cref="MaxQueued"/>) for the main thread.
/// </summary>
internal sealed class OutputAlertMatcher(OutputAlertSet set)
{
    public const int MaxLineBytes = 1024;
    public const int MaxBytesPerSecond = 2 << 20;
    public const int MaxLinesPerSecond = 2000;
    public const int RepeatMs = 10_000;
    public const int MaxQueued = 32;

    private enum State : byte { Ground, Escape, EscapeIntermediate, Csi, Osc, Text, TextEscape }

    private readonly Lock _gate = new(); // a respawned pane's old reader can overlap the new one for a moment
    private readonly byte[] _line = new byte[MaxLineBytes];
    private readonly char[] _chars = new char[MaxLineBytes];
    private int _length;
    private bool _carriageReturn, _broken;
    private State _state;
    private long _second = long.MinValue / 2;
    private int _bytes, _lines;
    private IReadOnlyList<OutputAlertRule>? _cooldownRules;
    private long[] _cooldownUntil = [];
    private OutputAlertRule? _once;

    /// <summary>Lines that matched, oldest first: drained by the main thread.</summary>
    public ConcurrentQueue<AlertHit> Hits { get; } = new();

    /// <summary>The pane's temporary rule (Alert When This Pane Prints…): fires once, then is gone. Null: none.</summary>
    public OutputAlertRule? Once
    {
        get => Volatile.Read(ref _once);
        set => Volatile.Write(ref _once, value);
    }

    /// <summary>
    /// Reader thread: <paramref name="data"/> as the program wrote it. <paramref name="alternateScreen"/>: a full-screen
    /// program is on (its lines are skipped).
    /// </summary>
    public void Feed(ReadOnlySpan<byte> data, long now, bool alternateScreen = false)
    {
        var rules = set.Rules;
        var once = Once;
        if ((rules.Count == 0 && once is null) || set.Paused)
        {
            Skip(data);
            return;
        }
        lock (_gate)
        {
            if (now - _second >= 1000) { _second = now; _bytes = 0; _lines = 0; }
            int room = Math.Max(0, MaxBytesPerSecond - _bytes);
            int scanned = _lines >= MaxLinesPerSecond ? 0 : Math.Min(room, data.Length);
            _bytes += scanned;
            if (scanned > 0) scanned = Scan(data[..scanned], now, rules, alternateScreen);
            if (scanned < data.Length) Skip(data[scanned..]); // over this second's budget
        }
    }

    /// <summary>
    /// Output that isn't looked at. Unless it ends a line, the line it ends in can't be matched (only part of it
    /// would be seen); an escape sequence it cut into is taken as finished.
    /// </summary>
    private void Skip(ReadOnlySpan<byte> skipped)
    {
        if (skipped.IsEmpty) return;
        _length = 0;
        _carriageReturn = false;
        _broken = skipped[^1] != (byte)'\n';
        _state = State.Ground;
    }

    /// <summary>The bytes looked at: all of them, or up to the line that used up this second's budget.</summary>
    private int Scan(ReadOnlySpan<byte> data, long now, IReadOnlyList<OutputAlertRule> rules, bool alternateScreen)
    {
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (_state == State.Ground) Ground(b, now, rules, alternateScreen);
            else InSequence(b);
            if (_lines >= MaxLinesPerSecond) return i + 1; // the rest of this read waits for the next second
        }
        return data.Length;
    }

    /// <summary>A byte inside an escape sequence or string: where it ends, and an escape inside it.</summary>
    private void InSequence(byte b)
    {
        switch (_state)
        {
            case State.Escape: AfterEscape(b); break;
            case State.EscapeIntermediate:
                if (b >= 0x30 && b <= 0x7E) _state = State.Ground;
                else if (b == 0x1B) _state = State.Escape;
                break;
            case State.Csi:
                if (b >= 0x40 && b <= 0x7E) _state = State.Ground;
                else if (b == 0x1B) _state = State.Escape;
                break;
            case State.Osc:
                if (b is 0x07 or 0x18 or 0x1A) _state = State.Ground; // BEL ends it; CAN / SUB cancel it
                else if (b == 0x1B) _state = State.TextEscape;
                break;
            case State.Text:
                if (b is 0x18 or 0x1A) _state = State.Ground;
                else if (b == 0x1B) _state = State.TextEscape;
                break;
            case State.TextEscape: // ESC \ ends the string; any other escape starts over
                if (b == '\\') _state = State.Ground;
                else AfterEscape(b);
                break;
        }
    }

    private void AfterEscape(byte b)
    {
        _state = b switch
        {
            (byte)'[' => State.Csi,
            (byte)']' => State.Osc,
            (byte)'P' or (byte)'X' or (byte)'^' or (byte)'_' => State.Text,
            0x1B => State.Escape,
            >= 0x20 and <= 0x2F => State.EscapeIntermediate,
            _ => State.Ground,
        };
    }

    private void Ground(byte b, long now, IReadOnlyList<OutputAlertRule> rules, bool alternateScreen)
    {
        switch (b)
        {
            case 0x1B: _state = State.Escape; return;
            case (byte)'\n' or 0x0B or 0x0C: EndLine(now, rules, alternateScreen); return;
            case (byte)'\r': _carriageReturn = true; return;
            case (byte)'\t': b = (byte)' '; break;
            case < 0x20 or 0x7F: return;
        }
        if (_carriageReturn)
        {
            // A carriage return without a newline: the program writes the line again (progress, spinners).
            _carriageReturn = false;
            _length = 0;
            _broken = false;
        }
        if (_length < MaxLineBytes) _line[_length++] = b;
    }

    private void EndLine(long now, IReadOnlyList<OutputAlertRule> rules, bool alternateScreen)
    {
        int length = _length;
        bool broken = _broken;
        _length = 0;
        _broken = false;
        _carriageReturn = false;
        if (broken || length == 0 || alternateScreen) return;
        _lines++;
        Match(length, now, rules);
    }

    private void Match(int length, long now, IReadOnlyList<OutputAlertRule> rules)
    {
        if (!ReferenceEquals(rules, _cooldownRules))
        {
            _cooldownRules = rules;
            _cooldownUntil = new long[rules.Count];
        }
        int chars = Encoding.UTF8.GetChars(_line.AsSpan(0, length), _chars);
        ReadOnlySpan<char> text = _chars.AsSpan(0, chars);
        string? line = null;
        for (int i = 0; i < rules.Count; i++)
        {
            if (now < _cooldownUntil[i] || !IsMatch(rules[i].Pattern, text)) continue;
            _cooldownUntil[i] = now + RepeatMs;
            Enqueue(new AlertHit(rules[i], line ??= text.Trim().ToString(), Once: false));
        }
        if (Once is { } once && IsMatch(once.Pattern, text) && Interlocked.CompareExchange(ref _once, null, once) == once)
            Enqueue(new AlertHit(once, line ?? text.Trim().ToString(), Once: true));
    }

    private static bool IsMatch(Regex pattern, ReadOnlySpan<char> text)
    {
        try { return pattern.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return false; } // a pathological pattern on this line: no match
    }

    private void Enqueue(AlertHit hit)
    {
        if (Hits.Count < MaxQueued) Hits.Enqueue(hit);
    }
}
