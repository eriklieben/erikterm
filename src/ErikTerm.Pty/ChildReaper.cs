using System.Globalization;
using System.Runtime.Versioning;
using static ErikTerm.Pty.Native;

namespace ErikTerm.Pty;

/// <summary>
/// Collects the exit status of programs nobody waits for anymore: a closed pane's, or the one another program took a
/// pane over from. Until its parent has done so, an exited process stays in the process table (a zombie), and some
/// programs take seconds to go after their terminal closed. Looks often at first and then less and less, up to every
/// <see cref="SlowestMs"/>; the timer stops when nothing is left to wait for.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class ChildReaper
{
    internal const int FirstMs = 100, SlowestMs = 30_000;

    private static readonly Lock Gate = new();
    private static readonly List<Func<bool>> Waiting = [];
    private static readonly Timer Clock = new(_ => Look());
    private static int _delay = FirstMs;

    internal static int NextDelay(int delay) => Math.Min(delay * 2, SlowestMs);

    /// <summary>Calls <paramref name="collect"/> now and then, until it says the process has been collected (or isn't ours).</summary>
    public static void Add(Func<bool> collect)
    {
        if (collect()) return;
        lock (Gate)
        {
            Waiting.Add(collect);
            _delay = FirstMs;
            Clock.Change(_delay, Timeout.Infinite);
        }
    }

    /// <summary>The same for a child known only by its process id.</summary>
    public static void Add(int pid) => Add(() => Collect(pid));

    private static void Look()
    {
        lock (Gate)
        {
            Waiting.RemoveAll(collect => collect());
            if (Waiting.Count == 0) return;
            _delay = NextDelay(_delay);
            Clock.Change(_delay, Timeout.Infinite);
        }
    }

#pragma warning disable S6640 // waitpid writes the status through a pointer
    private static unsafe bool Collect(int pid)
#pragma warning restore S6640
    {
        int status;
        return waitpid(pid, &status, WNOHANG) != 0; // the process: collected; an error: not a child of ours (anymore)
    }

    /// <summary>
    /// Linux: this process's children, exited ones included. The kernel lists them per thread. Empty where it doesn't
    /// (macOS, or a kernel built without the list).
    /// </summary>
    public static List<int> Children()
    {
        var pids = new List<int>();
        if (!OperatingSystem.IsLinux()) return pids;
        try
        {
            foreach (string task in Directory.EnumerateDirectories("/proc/self/task"))
                foreach (string pid in ReadChildren(task).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    pids.Add(int.Parse(pid, CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* no list: they stay until this process ends */ }
        return pids;
    }

    private static string ReadChildren(string task)
    {
        try { return File.ReadAllText(Path.Combine(task, "children")); }
        catch (IOException) { return ""; } // the thread ended meanwhile
    }
}
