using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace ErikTerm.Ui.Recording;

/// <summary>What a recording does beyond the output: input, the pause cap, how much may wait for the disk.</summary>
public sealed record CastRecorderOptions
{
    /// <summary>Also keep what is typed ("i" events). Off by default: input holds passwords.</summary>
    public bool RecordInput { get; init; }
    /// <summary>Pauses longer than this many seconds are cut to it (and the header says so); null or ≤ 0: kept as they were.</summary>
    public double? IdleTimeLimit { get; init; }
    /// <summary>Bytes that may wait for the writer; past it, output is dropped (and the file says so) instead of stalling the pane.</summary>
    public long MaxQueuedBytes { get; init; } = 16L << 20;
}

/// <summary>How a recording ended: where it is, how long it ran (wall-clock, pauses uncut), and what the disk couldn't take.</summary>
public sealed record CastRecordingResult(string? Path, TimeSpan Duration, long Events, long DroppedBytes, string? Error);

/// <summary>
/// Records a pane to an asciicast v2 file. The pane's reader thread hands over each chunk of output with
/// <see cref="Output"/>: a copy into a pooled buffer and a queue, nothing else. A writer thread of its own decodes it
/// as UTF-8 (a character split between two chunks stays whole), turns it into JSON lines and writes them. The queue is
/// bounded: when the disk can't keep up, output is dropped and a marker ("m") event says so, rather than the terminal
/// waiting for the disk.
/// </summary>
public sealed class CastRecorder : IDisposable
{
    private enum Kind : byte { Output, Input, Resize, Dropped }

    private readonly record struct Chunk(long Ticks, Kind Kind, byte[]? Bytes, int Length, int Cols, int Rows);

    private const string DroppedMarker = "erikterm: output dropped here, the disk couldn't keep up";

    private readonly Stream _stream;
    private readonly CastRecorderOptions _options;
    private readonly Func<long> _clock;
    private readonly long _ticksPerSecond;
    private readonly long _startTicks;
    private readonly ConcurrentQueue<Chunk> _queue = new();
    private readonly AutoResetEvent _ready = new(false);
    private readonly TaskCompletionSource<CastRecordingResult> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _queuedBytes;
    private long _droppedBytes;
    private int _dropping; // 1 after a drop, until something fits again: one marker per gap
    private volatile bool _stopping;
    private long _events;
    private long _lastTicks;
    private long _stopTicks;

    // Writer thread only.
    private readonly Decoder _outputDecoder = new UTF8Encoding(false, false).GetDecoder();
    private readonly Decoder _inputDecoder = new UTF8Encoding(false, false).GetDecoder();
    private readonly ArrayBufferWriter<byte> _line = new(64 * 1024);
    private char[] _chars = new char[16 * 1024];
    private long _rawLast;
    private double _castTime;

    /// <summary>The file, or null for a recording to a stream.</summary>
    public string? Path { get; }

    /// <summary>Bytes of output dropped so far because the writer fell behind.</summary>
    public long DroppedBytes => Interlocked.Read(ref _droppedBytes);

    /// <summary>How long it has been recording.</summary>
    public TimeSpan Elapsed => TimeSpan.FromSeconds((double)(_clock() - _startTicks) / _ticksPerSecond);

    public bool Stopped => _stopping;

    /// <summary>
    /// Records to <paramref name="stream"/> (which it closes at the end). <paramref name="clock"/> and
    /// <paramref name="ticksPerSecond"/>: the time source (tests); default the Stopwatch.
    /// </summary>
    public CastRecorder(Stream stream, CastHeader header, CastRecorderOptions? options = null, string? path = null, Func<long>? clock = null, long ticksPerSecond = 0)
    {
        _stream = stream;
        _options = options ?? new CastRecorderOptions();
        _clock = clock ?? Stopwatch.GetTimestamp;
        _ticksPerSecond = ticksPerSecond > 0 ? ticksPerSecond : Stopwatch.Frequency;
        Path = path;
        if (_options.IdleTimeLimit is > 0 && header.IdleTimeLimit is null) header = header with { IdleTimeLimit = _options.IdleTimeLimit };
        _stream.Write(Asciicast.HeaderLine(header));
        _stream.Write("\n"u8);
        _stream.Flush();
        _startTicks = _rawLast = _lastTicks = _clock();
        var writer = new Thread(WriteLoop) { IsBackground = true, Name = "cast-writer" };
        writer.Start();
    }

    /// <summary>
    /// Creates <paramref name="path"/> (never over an existing file) and starts recording to it. The file is readable by
    /// the user alone (0600 on Unix; on Windows it gets its folder's permissions): a recording holds everything the
    /// pane printed, and what was typed when input is recorded.
    /// </summary>
    public static CastRecorder Create(string path, CastHeader header, CastRecorderOptions? options = null)
    {
        var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, BufferSize = 64 * 1024 };
        if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(path, how);
        try
        {
            return new CastRecorder(stream, header, options, path);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>The program's output, as read from the pty (any thread; never blocks on the disk).</summary>
    public void Output(ReadOnlySpan<byte> data) => Enqueue(Kind.Output, data);

    /// <summary>What was typed into the pane; ignored unless <see cref="CastRecorderOptions.RecordInput"/>.</summary>
    public void Input(ReadOnlySpan<byte> data)
    {
        if (_options.RecordInput) Enqueue(Kind.Input, data);
    }

    /// <summary>The pane's grid changed size.</summary>
    public void Resize(int cols, int rows)
    {
        if (_stopping) return;
        _queue.Enqueue(new Chunk(_clock(), Kind.Resize, null, 0, cols, rows));
        _ready.Set();
    }

    private void Enqueue(Kind kind, ReadOnlySpan<byte> data)
    {
        if (_stopping || data.IsEmpty) return;
        long ticks = _clock();
        if (Interlocked.Add(ref _queuedBytes, data.Length) > _options.MaxQueuedBytes)
        {
            Interlocked.Add(ref _queuedBytes, -data.Length);
            Interlocked.Add(ref _droppedBytes, data.Length);
            if (Interlocked.Exchange(ref _dropping, 1) == 0) _queue.Enqueue(new Chunk(ticks, Kind.Dropped, null, 0, 0, 0));
            _ready.Set();
            return;
        }
        Volatile.Write(ref _dropping, 0);
        var copy = ArrayPool<byte>.Shared.Rent(data.Length);
        data.CopyTo(copy);
        _queue.Enqueue(new Chunk(ticks, kind, copy, data.Length, 0, 0));
        _ready.Set();
    }

    /// <summary>Stops taking events; the task completes once everything queued is in the file and it is closed.</summary>
    public Task<CastRecordingResult> StopAsync()
    {
        if (!_stopping) Interlocked.CompareExchange(ref _stopTicks, _clock(), 0);
        _stopping = true;
        _ready.Set();
        return _done.Task;
    }

    /// <summary>Stops and waits (at most <paramref name="timeoutMs"/>) for the file to be complete.</summary>
    public CastRecordingResult? Stop(int timeoutMs = 5000)
    {
        var task = StopAsync();
        return task.Wait(timeoutMs) ? task.Result : null;
    }

    private void WriteLoop()
    {
        string? error = null;
        try
        {
            WriteUntilStopped();
            FlushDecoder(_outputDecoder, "o", _lastTicks);
            if (_options.RecordInput) FlushDecoder(_inputDecoder, "i", _lastTicks);
            _stream.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            error = ex.Message;
            _stopping = true;
        }
        finally
        {
            Finish(error);
        }
    }

    /// <summary>Writes what is queued as it comes, flushing a moment after each burst, until the recording stops.</summary>
    private void WriteUntilStopped()
    {
        long lastFlush = Environment.TickCount64;
        bool unflushed = false;
        while (true)
        {
            bool stopping = _stopping; // read before draining: what came before the stop is all written
            while (_queue.TryDequeue(out var chunk))
            {
                Write(chunk);
                unflushed = true;
            }
            if (stopping) break;
            if (unflushed && Environment.TickCount64 - lastFlush >= 250)
            {
                _stream.Flush(); // a crash loses at most a moment of the recording
                lastFlush = Environment.TickCount64;
                unflushed = false;
            }
            _ready.WaitOne(unflushed ? 250 : Timeout.Infinite);
        }
    }

    /// <summary>Drops what is left, closes the file and reports how it went.</summary>
    private void Finish(string? error)
    {
        while (_queue.TryDequeue(out var left)) Return(left);
        try { _stream.Dispose(); } catch (IOException ex) { error ??= ex.Message; }
        long end = Interlocked.Read(ref _stopTicks) is > 0 and var stop ? stop : _lastTicks;
        var duration = TimeSpan.FromSeconds((double)(Math.Max(end, _lastTicks) - _startTicks) / _ticksPerSecond);
        _done.TrySetResult(new CastRecordingResult(Path, duration, Interlocked.Read(ref _events), DroppedBytes, error));
    }

    private static void Return(Chunk chunk)
    {
        if (chunk.Bytes is { } bytes) ArrayPool<byte>.Shared.Return(bytes);
    }

    private void Write(Chunk chunk)
    {
        _lastTicks = Math.Max(_lastTicks, chunk.Ticks);
        try
        {
            switch (chunk.Kind)
            {
                case Kind.Output:
                    Interlocked.Add(ref _queuedBytes, -chunk.Length);
                    Decode(_outputDecoder, chunk.Bytes.AsSpan(0, chunk.Length), "o", chunk.Ticks, flush: false);
                    break;
                case Kind.Input:
                    Interlocked.Add(ref _queuedBytes, -chunk.Length);
                    Decode(_inputDecoder, chunk.Bytes.AsSpan(0, chunk.Length), "i", chunk.Ticks, flush: false);
                    break;
                case Kind.Resize:
                    Emit(chunk.Ticks, "r", Asciicast.ResizeData(chunk.Cols, chunk.Rows));
                    break;
                case Kind.Dropped:
                    Emit(chunk.Ticks, "m", DroppedMarker);
                    break;
            }
        }
        finally
        {
            Return(chunk);
        }
    }

    private void Decode(Decoder decoder, ReadOnlySpan<byte> bytes, string code, long ticks, bool flush)
    {
        int need = decoder.GetCharCount(bytes, flush);
        if (need > _chars.Length) _chars = new char[Math.Max(need, _chars.Length * 2)];
        int n = decoder.GetChars(bytes, _chars, flush);
        if (n > 0) Emit(ticks, code, _chars.AsSpan(0, n)); // only the start of a character: it comes with the next chunk
    }

    private void FlushDecoder(Decoder decoder, string code, long ticks) => Decode(decoder, [], code, ticks, flush: true);

    private void Emit(long ticks, string code, ReadOnlySpan<char> data)
    {
        _castTime += Gap(ticks);
        _line.ResetWrittenCount();
        Asciicast.WriteEvent(_line, _castTime, code, data);
        _stream.Write(_line.WrittenSpan);
        Interlocked.Increment(ref _events);
    }

    /// <summary>Seconds since the previous event, cut to the idle limit.</summary>
    private double Gap(long ticks)
    {
        double gap = Math.Max(0, (double)(ticks - _rawLast) / _ticksPerSecond);
        _rawLast = Math.Max(_rawLast, ticks);
        return _options.IdleTimeLimit is > 0 and var limit ? Math.Min(gap, limit) : gap;
    }

    /// <summary>Stops (waiting for the file). The wake-up event is left to the GC: a reader thread may still be handing over a last chunk.</summary>
    public void Dispose() => Stop();
}
