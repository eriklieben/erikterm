using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;

namespace ErikTerm.Pty;

/// <summary>
/// Linux's part of <see cref="ListeningPorts"/>: the listening sockets of <c>/proc/net/tcp</c> and <c>tcp6</c>, matched
/// by inode to the <c>socket:[N]</c> links in the panes' processes' <c>/proc/PID/fd</c>. The tables are those of
/// erikterm's own network namespace, so a server in a container's namespace has no match.
/// </summary>
internal static class LinuxListeners
{
    private const string ListenState = "0A"; // TCP_LISTEN (net/tcp_states.h)

    public static List<HeldSocket>? Read(IReadOnlyList<PaneProcess> panes)
    {
        var sockets = new Dictionary<long, ListeningSocket>();
        if (!AddTable("/proc/net/tcp", sockets)) return null;
        AddTable("/proc/net/tcp6", sockets); // not there with IPv6 turned off
        var held = new List<HeldSocket>();
        if (sockets.Count == 0) return held;

        var links = ProcessLinks();
        foreach (var (pid, link) in links)
        {
            if (ListeningPorts.PaneOf(pid, panes, p => links.TryGetValue(p, out var l) ? l : null) is not { } pane) continue;
            foreach (long inode in SocketInodes(pid))
                if (sockets.TryGetValue(inode, out var socket)) held.Add(new HeldSocket(pane, pid, link.Parent, socket));
        }
        return held;
    }

    private static bool AddTable(string path, Dictionary<long, ListeningSocket> into)
    {
        try
        {
            foreach (string line in File.ReadLines(path))
                if (ParseLine(line) is var (inode, socket)) into[inode] = socket;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// A line of <c>/proc/net/tcp</c> or <c>tcp6</c> (proc_pid_net(5)): <c>sl local_address rem_address st tx:rx tr:when
    /// retrnsmt uid timeout inode …</c>. Null for the heading, a socket that doesn't listen and anything malformed.
    /// </summary>
    internal static (long Inode, ListeningSocket Socket)? ParseLine(string line)
    {
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 10 || fields[3] != ListenState) return null;
        int colon = fields[1].IndexOf(':');
        if (colon < 0 || ParseAddress(fields[1].AsSpan(0, colon)) is not { } address) return null;
        if (!ushort.TryParse(fields[1].AsSpan(colon + 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort port) || port == 0) return null;
        if (!long.TryParse(fields[9], NumberStyles.None, CultureInfo.InvariantCulture, out long inode) || inode == 0) return null;
        return (inode, new ListeningSocket(port, address));
    }

    /// <summary>An address as the kernel prints it: each 32-bit word of it (network order in memory) as a number in hex, one for IPv4 and four for IPv6.</summary>
    private static IPAddress? ParseAddress(ReadOnlySpan<char> hex)
    {
        if (hex.Length is not (8 or 32)) return null;
        Span<uint> words = stackalloc uint[hex.Length / 8];
        for (int i = 0; i < words.Length; i++)
            if (!uint.TryParse(hex.Slice(i * 8, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out words[i])) return null;
        return new IPAddress(MemoryMarshal.AsBytes(words));
    }

    /// <summary>Every process's parent and session, from <c>/proc/PID/stat</c>.</summary>
    private static Dictionary<int, ProcessLink> ProcessLinks()
    {
        var links = new Dictionary<int, ProcessLink>();
        foreach (string dir in Entries("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir.AsSpan()), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) continue;
            try
            {
                if (ParseLink(File.ReadAllText(dir + "/stat")) is { } link) links[pid] = link;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* it ended */ }
        }
        return links;
    }

    /// <summary>The parent (field 4) and session (field 6) of a <c>/proc/PID/stat</c> line, or null.</summary>
    internal static ProcessLink? ParseLink(string stat) =>
        int.TryParse(ProcessInfo.StatField(stat, 4), out int parent) && int.TryParse(ProcessInfo.StatField(stat, 6), out int session)
            ? new ProcessLink(parent, session) : null;

    private static IEnumerable<long> SocketInodes(int pid)
    {
        foreach (string fd in Entries($"/proc/{pid}/fd"))
        {
            string? target;
            try { target = new FileInfo(fd).LinkTarget; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (ParseSocketLink(target) is { } inode) yield return inode;
        }
    }

    /// <summary>N of a <c>socket:[N]</c> link, or null for any other file.</summary>
    internal static long? ParseSocketLink(string? target) =>
        target is ['s', 'o', 'c', 'k', 'e', 't', ':', '[', .. var number, ']']
        && long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long inode) ? inode : null;

    /// <summary>A directory's entries; none when it is gone or another user's.</summary>
    private static string[] Entries(string dir)
    {
        try { return Directory.GetFileSystemEntries(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
