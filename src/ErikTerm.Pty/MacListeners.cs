using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;

namespace ErikTerm.Pty;

/// <summary>
/// macOS's part of <see cref="ListeningPorts"/>, through libproc as lsof does it: every process id
/// (<c>proc_listpids</c>), the open files of those in a pane (PROC_PIDLISTFDS) and each socket among them
/// (<c>proc_pidfdinfo</c> PROC_PIDFDSOCKETINFO).
/// <para>
/// Offsets from bsd/sys/proc_info.h (apple-oss-distributions/xnu). socket_fdinfo is a proc_fileinfo (24 bytes) and a
/// socket_info: vinfo_stat (136), soi_so and soi_pcb (8 each), soi_type, soi_protocol and soi_family (4 each), eight
/// 16-bit fields, soi_oobmark (4), two sockbuf_info (24 each), soi_kind (4), rfu_1 (4), then the union soi_proto at 240,
/// whose largest member is un_sockinfo (528). For TCP the union is a tcp_sockinfo: an in_sockinfo (80 bytes: insi_fport
/// 0, insi_lport 4, insi_gencnt 8, insi_flags 16, insi_flow 20, insi_vflag 24, insi_faddr 32, insi_laddr 48, where an
/// IPv4 address is the last 4 of the 16 bytes), then tcpsi_state.
/// </para>
/// </summary>
#pragma warning disable S6640 // libproc fills buffers through pointers
internal static unsafe class MacListeners
#pragma warning restore S6640
{
    private const uint AllPids = 1;                              // PROC_ALL_PIDS
    private const int ListFds = 1, FdInfoSize = 8, SocketFd = 2; // PROC_PIDLISTFDS, struct proc_fdinfo { int32 fd; uint32 type }, PROX_FDTYPE_SOCKET
    private const int SocketInfo = 3;                            // PROC_PIDFDSOCKETINFO

    internal const int SocketInfoSize = InfoOffset + 240 + 528;
    internal const int InfoOffset = 24, KindOffset = InfoOffset + 232, TcpOffset = InfoOffset + 240;
    internal const int LocalPortOffset = TcpOffset + 4, VersionOffset = TcpOffset + 24, LocalAddressOffset = TcpOffset + 48, StateOffset = TcpOffset + 80;
    internal const int KindTcp = 2, StateListen = 1;             // SOCKINFO_TCP, TSI_S_LISTEN
    internal const byte VersionIPv4 = 1, VersionIPv6 = 2;        // INI_IPV4, INI_IPV6

    public static List<HeldSocket>? Read(IReadOnlyList<PaneProcess> panes)
    {
        if (AllProcesses() is not { } pids) return null;
        var links = new Dictionary<int, ProcessLink>();
        ProcessLink? Link(int pid)
        {
            if (!links.TryGetValue(pid, out var link)) links[pid] = link = new ProcessLink(ProcessInfo.ParentOf(pid), ProcessInfo.SessionOf(pid));
            return link;
        }

        var held = new List<HeldSocket>();
        foreach (int pid in pids)
        {
            if (ListeningPorts.PaneOf(pid, panes, Link) is not { } pane) continue;
            foreach (int fd in SocketFds(pid))
                if (ListeningSocketOf(pid, fd) is { } socket) held.Add(new HeldSocket(pane, pid, links[pid].Parent, socket));
        }
        return held;
    }

    private static int[]? AllProcesses()
    {
        int bytes = Native.proc_listpids(AllPids, 0, null, 0);
        if (bytes <= 0) return null;
        var pids = new int[bytes / sizeof(int) + 64]; // some may start before the second call
        fixed (int* p = pids) bytes = Native.proc_listpids(AllPids, 0, p, pids.Length * sizeof(int));
        return bytes <= 0 ? null : pids[..Math.Min(bytes / sizeof(int), pids.Length)];
    }

    private static List<int> SocketFds(int pid)
    {
        var fds = new List<int>();
        int bytes = Native.proc_pidinfo(pid, ListFds, 0, null, 0);
        if (bytes <= 0) return fds; // gone, or another user's
        var buffer = new byte[bytes + 32 * FdInfoSize];
        fixed (byte* p = buffer) bytes = Native.proc_pidinfo(pid, ListFds, 0, p, buffer.Length);
        for (int at = 0; at + FdInfoSize <= Math.Min(bytes, buffer.Length); at += FdInfoSize)
            if (MemoryMarshal.Read<int>(buffer.AsSpan(at + 4)) == SocketFd) fds.Add(MemoryMarshal.Read<int>(buffer.AsSpan(at)));
        return fds;
    }

    private static ListeningSocket? ListeningSocketOf(int pid, int fd)
    {
        byte* info = stackalloc byte[SocketInfoSize];
        int bytes = Native.proc_pidfdinfo(pid, fd, SocketInfo, info, SocketInfoSize);
        return bytes <= 0 ? null : ParseSocket(new ReadOnlySpan<byte>(info, Math.Min(bytes, SocketInfoSize)));
    }

    /// <summary>The listening TCP socket a socket_fdinfo describes, or null: another kind, another state, too short.</summary>
    internal static ListeningSocket? ParseSocket(ReadOnlySpan<byte> info)
    {
        if (info.Length < StateOffset + 4 || MemoryMarshal.Read<int>(info[KindOffset..]) != KindTcp || MemoryMarshal.Read<int>(info[StateOffset..]) != StateListen) return null;
        int port = BinaryPrimitives.ReadUInt16BigEndian(info[LocalPortOffset..]); // network order, in the first half of an int
        if (port == 0) return null;
        Span<byte> address = stackalloc byte[16];
        info.Slice(LocalAddressOffset, 16).CopyTo(address);
        bool v6 = (info[VersionOffset] & VersionIPv6) != 0;
        if (v6 && address[0] == 0xFE && (address[1] & 0xC0) == 0x80) address[2..4].Clear(); // link-local: the kernel keeps the interface's number here
        return new ListeningSocket(port, new IPAddress(v6 ? address : address[12..]));
    }
}
