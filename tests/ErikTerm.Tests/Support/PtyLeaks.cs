using System.Collections.Concurrent;
using System.Reflection;

namespace ErikTerm.Tests;

/// <summary>
/// Fails a test that leaves a pty open. Each leaked pty keeps a pseudo-terminal and its child (a sleep) until the test
/// process ends, and macOS has only about 511 of them for the whole machine: a few hundred leaks make later tests fail
/// to open one. Ptys made through <see cref="Track"/> (<see cref="TestPanes"/>, so every <see cref="FakeFeatureWindow"/>
/// pane, and the pty tests' own helpers) are recorded with the test that made them; after each test, any of its ptys
/// still open fail it, by name. Tests run in parallel, so each test only answers for its own ptys. A test class that
/// cleans up in Dispose is disposed after this check runs, so its ptys, and any made outside a test (a class-level hook),
/// are checked once at the end of the run instead, which then fails naming the tests.
/// </summary>
internal static class PtyLeaks
{
    private static readonly FieldInfo DisposedField = typeof(Pty.Pty).GetField("_disposed", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("Pty has no _disposed field any more: update PtyLeaks.");

    private sealed record Owner(TestContext? Test, string Name);

    private static readonly ConcurrentDictionary<Pty.Pty, Owner> Open = new(ReferenceEqualityComparer.Instance);
    private static int s_peak, s_peakDevices, s_total;

    /// <summary>
    /// Opens a pty with <paramref name="spawn"/> and records it as opened by the running test. When no pty can be opened,
    /// the failure is thrown again with what the tests and the system have open (<see cref="PtyOpenFailure"/>).
    /// </summary>
    public static Pty.Pty Track(Func<Pty.Pty> spawn)
    {
        Pty.Pty pty;
        try { pty = spawn(); }
        catch (Exception ex) when (PtyOpenFailure.Is(ex)) { throw PtyOpenFailure.Explain(ex, OpenNow(), Volatile.Read(ref s_total)); }
        return Track(pty);
    }

    /// <summary>The tracked ptys still open.</summary>
    private static int OpenNow()
    {
        try { return Open.Keys.Count(p => !IsDisposed(p)); }
        catch (Exception) { return -1; } // diagnostics only: never the reason a test fails
    }

    private static Pty.Pty Track(Pty.Pty pty)
    {
        var test = TestContext.Current;
        Open[pty] = new Owner(test, test is null ? "(outside a test)" : Name(test));
        Interlocked.Increment(ref s_total);
        int live = Open.Keys.Count(p => !IsDisposed(p));
        InterlockedMax(ref s_peak, live);
        InterlockedMax(ref s_peakDevices, OpenPtyDevices());
        return pty;
    }

    private static bool IsDisposed(Pty.Pty pty) => (bool)DisposedField.GetValue(pty)!;

    private static string Name(TestContext test) => $"{test.Metadata.TestDetails.ClassType.Name}.{test.Metadata.TestDetails.TestName}";

    [AfterEvery(Test)]
    public static void CheckTest(TestContext context)
    {
        if (context.Metadata.TestDetails.ClassInstance is IDisposable or IAsyncDisposable) return; // disposed after this: the run's check
        var left = new List<Pty.Pty>();
        foreach (var (pty, owner) in Open)
        {
            if (!ReferenceEquals(owner.Test, context)) continue;
            Open.TryRemove(pty, out _);
            if (!IsDisposed(pty)) left.Add(pty);
        }
        if (left.Count == 0) return;
        foreach (var pty in left) pty.Dispose(); // free them, so one leaking test doesn't starve the rest
        throw new InvalidOperationException(
            $"{Name(context)} left {left.Count} pty(s) open: dispose every pane, window and pty a test makes (using var, or the class's cleanup).");
    }

    [After(TestSession)]
    public static void CheckSession(TestSessionContext context)
    {
        var left = Open.Where(kv => !IsDisposed(kv.Key)).Select(kv => kv.Value.Name).ToList();
        Report();
        if (left.Count > 0)
            throw new InvalidOperationException($"{left.Count} pty(s) left open at the end of the run by: {string.Join(", ", left.Distinct())}");
    }

    /// <summary>The run's ptys: how many were made, and the most open at once (tracked ones, and /dev/ptmx handles).</summary>
    private static void Report()
    {
        string line = $"ptys: {s_total} made, at most {s_peak} tracked open at once, at most {s_peakDevices} /dev/ptmx handles in the process";
        Console.WriteLine(line);
        if (Environment.GetEnvironmentVariable("ERIKTERM_PTY_REPORT") is { Length: > 0 } file) File.WriteAllText(file, line + "\n");
    }

    /// <summary>Open /dev/ptmx handles in this process (Linux; 0 elsewhere), for the peak.</summary>
    private static int OpenPtyDevices()
    {
        if (!OperatingSystem.IsLinux()) return 0;
        int n = 0;
        try
        {
            foreach (string fd in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
            {
                try { if (new FileInfo(fd).LinkTarget is "/dev/ptmx" or "/dev/pts/ptmx") n++; }
                catch (IOException) { /* closed meanwhile */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        return n;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen = Volatile.Read(ref target);
        while (value > seen)
        {
            int was = Interlocked.CompareExchange(ref target, value, seen);
            if (was == seen) return;
            seen = was;
        }
    }
}
