using System.Net;
using System.Net.Sockets;

namespace ErikTerm.Pty;

/// <summary>From where a listening socket can be reached: this computer only, any network, or one address of this computer.</summary>
public enum ListenScope { Loopback, AllInterfaces, OneAddress }

/// <summary>A pane as <see cref="ListeningPorts"/> looks for its programs: its own process and what those share (<see cref="Pty.SessionId"/>).</summary>
public readonly record struct PaneProcess(int PaneId, int ProcessId, int SessionId);

/// <summary>
/// A TCP port a program in a pane listens on. <paramref name="Address"/> is the numeric address of
/// <see cref="ListenScope.OneAddress"/>, else empty. <paramref name="Host"/> is where a client on this computer reaches
/// it: localhost, or a numeric address when the server isn't on localhost (IPv6 in brackets).
/// </summary>
public readonly record struct PanePort(int PaneId, int Port, int ProcessId, ListenScope Scope, string Address = "", string Host = PanePort.Localhost)
{
    public const string Localhost = "localhost";
}

/// <summary>Where a process belongs: its parent, its session (Windows: console host) and, on Windows, its creation time (else 0).</summary>
internal readonly record struct ProcessLink(int Parent, int Session, long Created = 0);

/// <summary>A listening TCP socket.</summary>
internal readonly record struct ListeningSocket(int Port, IPAddress Address);

/// <summary>A listening socket a process in a pane holds.</summary>
internal readonly record struct HeldSocket(int PaneId, int ProcessId, int Parent, ListeningSocket Socket);

/// <summary>
/// The TCP ports the programs in panes listen on. Reads the system's own tables, each time anew: Linux
/// <c>/proc/net/tcp</c> and <c>tcp6</c> with the panes' processes' <c>/proc/PID/fd</c> (<see cref="LinuxListeners"/>);
/// macOS libproc (<see cref="MacListeners"/>); Windows GetExtendedTcpTable (<see cref="WindowsListeners"/>). It can
/// take tens of milliseconds, so never on the main thread. A process that ends meanwhile, or that may not be read, is left out, and
/// so is one of another user.
/// <para>
/// A process is in a pane when it, or one of its parents, shares the pane's session or is the pane's own process
/// (<see cref="PaneOf"/>): a server that started a session of its own is found as long as its parents still lead to
/// the pane. One that cut both ties (a daemon: started with setsid, its parent gone) belongs to no pane any more.
/// </para>
/// </summary>
public static class ListeningPorts
{
    private const int MaxParents = 64;

    /// <summary>Whether this system can be asked.</summary>
    public static bool Supported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();

    /// <summary>The ports programs in <paramref name="panes"/> listen on, by pane in the order given, then by port; null when the system's list can't be read.</summary>
    public static List<PanePort>? Scan(IReadOnlyList<PaneProcess> panes)
    {
        if (panes.Count == 0) return [];
        List<HeldSocket>? held = null;
        if (OperatingSystem.IsLinux()) held = LinuxListeners.Read(panes);
        else if (OperatingSystem.IsMacOS()) held = MacListeners.Read(panes);
        else if (OperatingSystem.IsWindows()) held = WindowsListeners.Read(panes);
        if (held is null) return null;
        var own = new Dictionary<int, bool>();
        held.RemoveAll(h =>
        {
            if (!own.TryGetValue(h.ProcessId, out bool mine)) own[h.ProcessId] = mine = ProcessInfo.RunsAsCurrentUser(h.ProcessId);
            return !mine;
        });
        return Merge(held, panes);
    }

    /// <summary>
    /// The pane process <paramref name="pid"/> runs in, or null: the first of it and its parents that is a pane's own
    /// process or in a pane's session. <paramref name="link"/> describes a process (null: gone). A parent created after
    /// its child is another process that got the id later, which ends the search (Windows reuses ids quickly).
    /// </summary>
    internal static int? PaneOf(int pid, IReadOnlyList<PaneProcess> panes, Func<int, ProcessLink?> link)
    {
        long childCreated = long.MaxValue;
        for (int i = 0; i < MaxParents && pid > 1; i++)
        {
            if (link(pid) is not { } at || at.Created > childCreated) return null;
            foreach (var pane in panes)
                if (pane.ProcessId == pid || (pane.SessionId > 0 && pane.SessionId == at.Session)) return pane.PaneId;
            childCreated = at.Created;
            pid = at.Parent;
        }
        return null;
    }

    /// <summary>
    /// One entry per pane and port. IPv4 and IPv6 sockets of one port are one server, and so are workers sharing a
    /// socket: the entry has the process whose parent doesn't hold the port as well (the lowest id of several), and the
    /// widest scope.
    /// </summary>
    internal static List<PanePort> Merge(IReadOnlyList<HeldSocket> held, IReadOnlyList<PaneProcess> panes)
    {
        var order = new Dictionary<int, int>();
        for (int i = 0; i < panes.Count; i++) order.TryAdd(panes[i].PaneId, i);
        var ports = new List<PanePort>();
        foreach (var group in held.Where(h => order.ContainsKey(h.PaneId)).GroupBy(h => (h.PaneId, h.Socket.Port)))
        {
            var holders = group.Select(h => h.ProcessId).ToHashSet();
            int pid = group.Where(h => !holders.Contains(h.Parent)).Select(h => h.ProcessId).DefaultIfEmpty(holders.Min()).Min();
            var (scope, address, host) = ScopeOf(group.Select(h => h.Socket.Address));
            ports.Add(new PanePort(group.Key.PaneId, group.Key.Port, pid, scope, address, host));
        }
        return [.. ports.OrderBy(p => order[p.PaneId]).ThenBy(p => p.Port)];
    }

    /// <summary>
    /// The widest scope of a port's addresses (all interfaces, else an address other computers can reach, else this
    /// computer), that address, and the host to connect to: localhost when it answers, else the address the server is on.
    /// </summary>
    internal static (ListenScope Scope, string Address, string Host) ScopeOf(IEnumerable<IPAddress> addresses)
    {
        var ips = addresses.Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToList();
        if (ips.Exists(ip => ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))) return (ListenScope.AllInterfaces, "", PanePort.Localhost);
        var outside = ips.Where(ip => !IPAddress.IsLoopback(ip)).OrderBy(ip => ip.IsIPv6LinkLocal).FirstOrDefault(); // link-local last: a browser can't open it
        bool localhost = ips.Exists(ip => ip.Equals(IPAddress.Loopback) || ip.Equals(IPAddress.IPv6Loopback)); // not 127.0.0.2
        string host = localhost ? PanePort.Localhost : HostOf(outside ?? ips[0]);
        return outside is null ? (ListenScope.Loopback, "", host) : (ListenScope.OneAddress, outside.ToString(), host);
    }

    /// <summary>An address as a URL has it: IPv6 in brackets. The systems' tables give no scope id, and neither does this.</summary>
    private static string HostOf(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
}
