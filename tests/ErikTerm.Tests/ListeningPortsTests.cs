using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>
/// The ports programs in panes listen on (ListeningPorts): each system's tables from fixed input, which pane a process
/// belongs to, one entry per server, and real sockets of this process and of a child process.
/// </summary>
public class ListeningPortsTests
{
    private static readonly PaneProcess[] Panes = [new(1, 100, 100), new(2, 200, 200)];

    private static string? Text(ListeningSocket? socket) => socket is { } s ? $"{s.Address} {s.Port}" : null;

    // ---- Linux ------------------------------------------------------------------------------------

    [Test]
    [Arguments("   0: 0100007F:1435 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1 0000000000000000 100 0 0 10 0", "127.0.0.1 5173")]
    [Arguments("  12: 00000000:0BB8 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1 0000000000000000 100 0 0 10 0", "0.0.0.0 3000")]
    [Arguments("   1: 050200C0:1F90 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234", "192.0.2.5 8080")]
    [Arguments("   0: 00000000000000000000000001000000:1435 00000000000000000000000000000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1", "::1 5173")]
    [Arguments("   0: 00000000000000000000000000000000:1435 00000000000000000000000000000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1", ":: 5173")]
    public async Task A_listening_line_of_proc_net_tcp_gives_its_address_port_and_inode(string line, string expected)
    {
        // Act
        var parsed = LinuxListeners.ParseLine(line);

        // Assert
        await Assert.That(Text(parsed?.Socket)).IsEqualTo(expected);
        await Assert.That(parsed!.Value.Inode).IsEqualTo(91234);
    }

    [Test]
    [Arguments("  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode")]
    [Arguments("   0: 0100007F:1435 0100007F:9C40 01 00000000:00000000 00:00000000 00000000  1000        0 91234 1")] // established
    [Arguments("   0: 0100007F:1435 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 0 1")]     // no inode
    [Arguments("   0: 0100007F:0000 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1")] // no port
    [Arguments("   0: 0100007F 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1")]
    [Arguments("   0: 01zz007F:1435 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1")]
    [Arguments("   0: 0100:1435 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 91234 1")]
    [Arguments("   0: 0100007F:1435 00000000:0000 0A")]
    [Arguments("")]
    public async Task Other_lines_of_proc_net_tcp_are_passed_over(string line)
    {
        // Act
        var parsed = LinuxListeners.ParseLine(line);

        // Assert
        await Assert.That(parsed).IsNull();
    }

    [Test]
    [Arguments("socket:[91234]", 91234L)]
    [Arguments("socket:[]", null)]
    [Arguments("socket:[12x]", null)]
    [Arguments("pipe:[91234]", null)]
    [Arguments("/dev/pts/3", null)]
    [Arguments(null, null)]
    public async Task Only_a_socket_link_has_a_socket_inode(string? target, long? expected)
    {
        // Act
        long? inode = LinuxListeners.ParseSocketLink(target);

        // Assert
        await Assert.That(inode).IsEqualTo(expected);
    }

    [Test]
    public async Task A_stat_line_gives_the_parent_and_the_session_whatever_the_name()
    {
        // Act
        var link = LinuxListeners.ParseLink("4242 (a) S (b) S 4000 4242 3999 34816 4242 4194304 0");
        var broken = LinuxListeners.ParseLink("4242 (node");

        // Assert
        await Assert.That(link).IsEqualTo(new ProcessLink(4000, 3999));
        await Assert.That(broken).IsNull();
    }

    // ---- macOS ------------------------------------------------------------------------------------

    private static byte[] MacSocket(int kind, int state, byte version, ushort port, string address)
    {
        var info = new byte[MacListeners.SocketInfoSize];
        BitConverter.TryWriteBytes(info.AsSpan(MacListeners.KindOffset), kind);
        BitConverter.TryWriteBytes(info.AsSpan(MacListeners.StateOffset), state);
        info[MacListeners.VersionOffset] = version;
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(MacListeners.LocalPortOffset), port);
        byte[] ip = IPAddress.Parse(address).GetAddressBytes();
        ip.CopyTo(info, MacListeners.LocalAddressOffset + 16 - ip.Length);
        return info;
    }

    [Test]
    public async Task A_socket_fdinfo_of_a_listening_tcp_socket_gives_its_address_and_port()
    {
        // Act
        var v4 = MacListeners.ParseSocket(MacSocket(MacListeners.KindTcp, MacListeners.StateListen, MacListeners.VersionIPv4, 5173, "127.0.0.1"));
        var v6 = MacListeners.ParseSocket(MacSocket(MacListeners.KindTcp, MacListeners.StateListen, MacListeners.VersionIPv6, 3000, "::1"));
        var linkLocal = MacListeners.ParseSocket(MacSocket(MacListeners.KindTcp, MacListeners.StateListen, MacListeners.VersionIPv6, 3000, "fe80:4::1")); // on interface 4

        int size = MacListeners.SocketInfoSize;

        // Assert: the size is sizeof(struct socket_fdinfo) in the macOS SDK.
        await Assert.That(size).IsEqualTo(792);
        await Assert.That(Text(v4)).IsEqualTo("127.0.0.1 5173");
        await Assert.That(Text(v6)).IsEqualTo("::1 3000");
        await Assert.That(Text(linkLocal)).IsEqualTo("fe80::1 3000");
    }

    [Test]
    public async Task Another_kind_or_state_of_socket_and_a_short_answer_are_passed_over()
    {
        // Act
        var unix = MacListeners.ParseSocket(MacSocket(3, MacListeners.StateListen, MacListeners.VersionIPv4, 5173, "127.0.0.1"));
        var connected = MacListeners.ParseSocket(MacSocket(MacListeners.KindTcp, 4, MacListeners.VersionIPv4, 5173, "127.0.0.1"));
        var noPort = MacListeners.ParseSocket(MacSocket(MacListeners.KindTcp, MacListeners.StateListen, MacListeners.VersionIPv4, 0, "127.0.0.1"));
        var cut = MacListeners.ParseSocket(new byte[100]);

        // Assert
        await Assert.That(unix).IsNull();
        await Assert.That(connected).IsNull();
        await Assert.That(noPort).IsNull();
        await Assert.That(cut).IsNull();
    }

    // ---- Windows ----------------------------------------------------------------------------------

    private static byte[] WindowsRow(bool v6, string address, ushort port, int pid)
    {
        var row = new byte[v6 ? WindowsListeners.RowSize6 : WindowsListeners.RowSize4];
        IPAddress.Parse(address).GetAddressBytes().CopyTo(row, v6 ? 0 : 4);
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(v6 ? 20 : 8), port);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(row.Length - 4), pid);
        return row;
    }

    [Test]
    [Arguments(false, "127.0.0.1", "0.0.0.0")]
    [Arguments(true, "::1", "::")]
    public async Task A_windows_table_gives_each_listeners_process_address_and_port(bool v6, string first, string second)
    {
        // Arrange: two rows, a count that claims more, and spare room after them.
        byte[] table = [9, 0, 0, 0, .. WindowsRow(v6, first, 5173, 10), .. WindowsRow(v6, second, 3000, 11), 0, 0, 0];

        // Act
        var rows = WindowsListeners.ParseTable(table, v6);
        var empty = WindowsListeners.ParseTable([1, 0], v6);

        // Assert
        await Assert.That(rows.Select(r => $"{r.ProcessId} {Text(r.Socket)}")).IsEquivalentTo([$"10 {first} 5173", $"11 {second} 3000"]);
        await Assert.That(empty).IsEmpty();
    }

    // ---- Which pane -------------------------------------------------------------------------------

    private static int? PaneOf(int pid, Dictionary<int, ProcessLink> links) => ListeningPorts.PaneOf(pid, Panes, p => links.TryGetValue(p, out var l) ? l : null);

    [Test]
    public async Task A_process_belongs_to_the_pane_whose_session_it_or_a_parent_is_in()
    {
        // Arrange
        var links = new Dictionary<int, ProcessLink>
        {
            [50] = new(1, 50),      // erikterm
            [100] = new(50, 100),   // pane 1's shell
            [200] = new(50, 200),   // pane 2's shell
            [110] = new(100, 100),  // a job of pane 1
            [210] = new(200, 200),  // npm in pane 2
            [211] = new(210, 211),  // a server with its own session, npm still there
            [220] = new(1, 200),    // its parent is gone, the session is still pane 2's
            [221] = new(220, 221),  // a server with its own session below that
            [300] = new(1, 300),    // a daemon
            [310] = new(299, 310),  // its parent isn't in the list any more
        };

        // Act
        var found = new[] { 50, 100, 110, 211, 220, 221, 300, 310, 999 }.Select(p => PaneOf(p, links)).ToArray();

        // Assert
        await Assert.That(found).IsEquivalentTo(new int?[] { null, 1, 1, 2, 2, 2, null, null, null }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_parent_younger_than_its_child_is_another_process_and_a_circle_ends()
    {
        // Arrange: pid 100 (the pane's shell) was given out again after 400's parent had ended.
        var reused = new Dictionary<int, ProcessLink> { [100] = new(50, 100, Created: 900), [400] = new(100, 0, Created: 500) };
        var circle = new Dictionary<int, ProcessLink> { [500] = new(501, 0), [501] = new(500, 0) };

        // Act
        int? stranger = PaneOf(400, reused);
        int? round = PaneOf(500, circle);

        // Assert
        await Assert.That(stranger).IsNull();
        await Assert.That(round).IsNull();
    }

    // ---- One entry per server ---------------------------------------------------------------------

    private static HeldSocket Held(int pane, int pid, int parent, int port, string address) => new(pane, pid, parent, new ListeningSocket(port, IPAddress.Parse(address)));

    [Test]
    public async Task Ipv4_ipv6_and_workers_sharing_a_port_are_one_entry_of_the_topmost_process()
    {
        // Arrange: a master (30) whose workers have lower ids and hold its sockets too.
        HeldSocket[] held =
        [
            Held(2, 12, 30, 8000, "127.0.0.1"), Held(2, 13, 30, 8000, "127.0.0.1"),
            Held(2, 30, 200, 8000, "127.0.0.1"), Held(2, 30, 200, 8000, "::1"),
            Held(1, 40, 100, 9000, "::"), Held(1, 40, 100, 3000, "127.0.0.1"),
            Held(1, 41, 100, 8000, "198.51.100.5"),
            Held(7, 90, 1, 5000, "::"), // no such pane
        ];

        // Act
        var ports = ListeningPorts.Merge(held, Panes);

        // Assert: by pane, then by port.
        await Assert.That(ports).IsEquivalentTo(
        [
            new PanePort(1, 3000, 40, ListenScope.Loopback),
            new PanePort(1, 8000, 41, ListenScope.OneAddress, "198.51.100.5", "198.51.100.5"),
            new PanePort(1, 9000, 40, ListenScope.AllInterfaces),
            new PanePort(2, 8000, 30, ListenScope.Loopback),
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("127.0.0.1", ListenScope.Loopback, "", "localhost")]
    [Arguments("::1", ListenScope.Loopback, "", "localhost")]
    [Arguments("::ffff:127.0.0.1", ListenScope.Loopback, "", "localhost")]
    [Arguments("127.0.0.2", ListenScope.Loopback, "", "127.0.0.2")]
    [Arguments("127.0.0.2 127.0.0.1", ListenScope.Loopback, "", "localhost")]
    [Arguments("127.0.0.1 ::", ListenScope.AllInterfaces, "", "localhost")]
    [Arguments("0.0.0.0", ListenScope.AllInterfaces, "", "localhost")]
    [Arguments("::ffff:0.0.0.0", ListenScope.AllInterfaces, "", "localhost")]
    [Arguments("192.0.2.5", ListenScope.OneAddress, "192.0.2.5", "192.0.2.5")]
    [Arguments("::ffff:192.0.2.5", ListenScope.OneAddress, "192.0.2.5", "192.0.2.5")]
    [Arguments("127.0.0.1 192.0.2.5", ListenScope.OneAddress, "192.0.2.5", "localhost")]
    [Arguments("127.0.0.2 192.0.2.5", ListenScope.OneAddress, "192.0.2.5", "192.0.2.5")]
    [Arguments("fd00::5", ListenScope.OneAddress, "fd00::5", "[fd00::5]")]
    [Arguments("fe80::1 fd00::5", ListenScope.OneAddress, "fd00::5", "[fd00::5]")]
    [Arguments("fe80::1", ListenScope.OneAddress, "fe80::1", "[fe80::1]")]
    public async Task The_widest_address_counts_and_localhost_is_the_host_when_it_answers(string addresses, ListenScope scope, string address, string host)
    {
        // Act
        var found = ListeningPorts.ScopeOf(addresses.Split(' ').Select(IPAddress.Parse));

        // Assert
        await Assert.That(found).IsEqualTo((scope, address, host));
    }

    // ---- The real system --------------------------------------------------------------------------

    [Test]
    public async Task A_socket_of_this_process_is_found_while_it_listens()
    {
        // Arrange: this process as the pane's own.
        PaneProcess[] self = [new(5, Environment.ProcessId, 0)];
        using var loopback = new TcpListener(IPAddress.Loopback, 0);
        using var bound = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); // bound, but not listening
        loopback.Start();
        bound.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)loopback.LocalEndpoint).Port, quiet = ((IPEndPoint)bound.LocalEndPoint!).Port;

        // Act
        var during = ListeningPorts.Scan(self);
        loopback.Stop();
        var after = ListeningPorts.Scan(self);

        // Assert
        await Assert.That(during!).Contains(new PanePort(5, port, Environment.ProcessId, ListenScope.Loopback));
        await Assert.That(during!.Any(p => p.Port == quiet)).IsFalse();
        await Assert.That(after!.Any(p => p.Port == port)).IsFalse();
        await Assert.That(ListeningPorts.Scan([])!).IsEmpty();
    }

    [Test]
    public async Task A_child_process_that_listens_in_a_session_of_its_own_is_found_until_it_ends()
    {
        // Arrange: sh is the pane's process; python listens on every interface, in its own session, below it.
        if (!OperatingSystem.IsLinux()) Skip.Test("Linux's session and /proc");
        if (!File.Exists("/usr/bin/python3")) Skip.Test("no python3");
        const string Server = "import os, socket, sys\nif os.getpid() != os.getsid(0): os.setsid()\ns = socket.create_server(('0.0.0.0', 0))\nprint(s.getsockname()[1], flush=True)\nsys.stdin.read()";
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (string arg in new[] { "-c", "/usr/bin/python3 -c \"$1\"; exit 0", "sh", Server }) start.ArgumentList.Add(arg);
        using var shell = Process.Start(start)!;
        int port = int.Parse((await shell.StandardOutput.ReadLineAsync())!, System.Globalization.CultureInfo.InvariantCulture);
        PaneProcess[] panes = [new(3, shell.Id, shell.Id)];

        // Act
        var during = ListeningPorts.Scan(panes)!;
        shell.StandardInput.Close();
        await shell.WaitForExitAsync();
        var after = ListeningPorts.Scan(panes)!;

        // Assert
        await Assert.That(during.Count).IsEqualTo(1);
        await Assert.That(during[0]).IsEqualTo(new PanePort(3, port, during[0].ProcessId, ListenScope.AllInterfaces));
        await Assert.That(during[0].ProcessId).IsNotEqualTo(shell.Id);
        await Assert.That(after).IsEmpty();
    }
}
