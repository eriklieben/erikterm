using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ErikTerm.Pty;

/// <summary>
/// Windows' part of <see cref="ListeningPorts"/>: GetExtendedTcpTable lists the listening sockets with their process;
/// a process is in a pane when it, or one of its parents, is on the pane's console host. Asking a process for that
/// needs only PROCESS_QUERY_LIMITED_INFORMATION, which another user's refuses.
/// </summary>
internal static class WindowsListeners
{
    /// <summary>
    /// MIB_TCPROW_OWNER_PID (tcpmib.h): dwState, dwLocalAddr, dwLocalPort, dwRemoteAddr, dwRemotePort, dwOwningPid.
    /// MIB_TCP6ROW_OWNER_PID: ucLocalAddr[16], dwLocalScopeId, dwLocalPort, ucRemoteAddr[16], dwRemoteScopeId,
    /// dwRemotePort, dwState, dwOwningPid. The table is a DWORD count and then the rows; both are 4-byte aligned.
    /// </summary>
    internal const int RowSize4 = 24, RowSize6 = 56;

    [SupportedOSPlatform("windows")]
    public static List<HeldSocket>? Read(IReadOnlyList<PaneProcess> panes)
    {
        if (IpHelper.ListenerTable(IpHelper.AF_INET) is not { } v4) return null;
        var sockets = ParseTable(v4, v6: false);
        if (IpHelper.ListenerTable(IpHelper.AF_INET6) is { } v6) sockets.AddRange(ParseTable(v6, v6: true)); // none without IPv6

        var links = new Dictionary<int, ProcessLink?>();
        ProcessLink? Link(int pid)
        {
            if (!links.TryGetValue(pid, out var link))
                links[pid] = link = WindowsProcesses.Origin(pid) is { } origin ? new ProcessLink(origin.Parent, ProcessInfo.SessionOf(pid), origin.Created) : null;
            return link;
        }

        var held = new List<HeldSocket>();
        foreach (var (pid, socket) in sockets)
            if (ListeningPorts.PaneOf(pid, panes, Link) is { } pane) held.Add(new HeldSocket(pane, pid, Link(pid)?.Parent ?? 0, socket));
        return held;
    }

    /// <summary>The rows of a TCP_TABLE_OWNER_PID_LISTENER table; a count larger than the table is cut to what is there.</summary>
    internal static List<(int ProcessId, ListeningSocket Socket)> ParseTable(ReadOnlySpan<byte> table, bool v6)
    {
        var rows = new List<(int, ListeningSocket)>();
        if (table.Length < 4) return rows;
        int size = v6 ? RowSize6 : RowSize4;
        long count = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(table), (table.Length - 4) / size);
        for (int i = 0; i < count; i++)
        {
            var row = table.Slice(4 + i * size, size);
            var address = v6 ? row[..16] : row.Slice(4, 4);
            int port = BinaryPrimitives.ReadUInt16BigEndian(row[(v6 ? 20 : 8)..]); // network order, in the DWORD's first half
            int pid = BinaryPrimitives.ReadInt32LittleEndian(row[(size - 4)..]);
            if (port > 0 && pid > 0) rows.Add((pid, new ListeningSocket(port, new IPAddress(address))));
        }
        return rows;
    }
}

/// <summary>iphlpapi: the TCP table with each socket's process.</summary>
[SupportedOSPlatform("windows")]
#pragma warning disable S6640 // the signature takes raw pointers
internal static unsafe partial class IpHelper
#pragma warning restore S6640
{
    public const uint AF_INET = 2, AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_LISTENER = 3;
    private const uint NO_ERROR = 0;

    // DWORD GetExtendedTcpTable(PVOID pTcpTable, PDWORD pdwSize, BOOL bOrder, ULONG ulAf, TCP_TABLE_CLASS TableClass, ULONG Reserved)
    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(void* table, uint* size, int order, uint family, int tableClass, uint reserved);

    /// <summary>The listening sockets of an address family as the system writes them, or null when it won't say.</summary>
    public static byte[]? ListenerTable(uint family)
    {
        uint size = 0;
        uint error = GetExtendedTcpTable(null, &size, 0, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
        for (int attempt = 0; attempt < 5 && error == Kernel32.ERROR_INSUFFICIENT_BUFFER; attempt++)
        {
            var table = new byte[size + 1024]; // the table may grow before the next call
            size = (uint)table.Length;
            fixed (byte* p = table) error = GetExtendedTcpTable(p, &size, 0, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
            if (error == NO_ERROR) return table;
        }
        return null;
    }
}
