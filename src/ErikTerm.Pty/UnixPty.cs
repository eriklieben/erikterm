using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static ErikTerm.Pty.Native;

namespace ErikTerm.Pty;

/// <summary>
/// A Unix98 pseudo-terminal with a child process attached to its slave side.
/// .NET can't safely fork(), so the child is started with posix_spawn: POSIX_SPAWN_SETSID makes it a
/// session leader, then opening the slave (without O_NOCTTY) makes that tty its controlling terminal.
/// glibc runs setsid() before the file actions, which is what makes this work. macOS runs them the other way
/// round (xnu kern_exec.c: file actions, then setsid), so there the child starts as a small helper that takes the
/// tty as its controlling terminal and then becomes the program (UnixPty.Mac.cs).
/// </summary>
[UnsupportedOSPlatform("windows")]
#pragma warning disable S6640 // read, write and ptsname_r take pointers to pinned or stackalloc buffers
internal sealed unsafe partial class UnixPty : IPtyBackend
#pragma warning restore S6640
{
    private int _master;
    private int _exitCode = int.MinValue;
    private readonly Lock _exitLock = new(); // the reader, the main thread and ChildReaper all ask for the exit status

    public int MasterFd => _master;
    public int ProcessId { get; }
    /// <summary>The shell leads a session of its own (setsid), so its pid is the session's id.</summary>
    public int SessionId => ProcessId;
    public string? SlavePath { get; }

    private UnixPty(int master, int pid, string slavePath)
    {
        _master = master;
        ProcessId = pid;
        SlavePath = slavePath;
    }

    public static UnixPty Spawn(PtyOptions options)
    {
        if (OperatingSystem.IsMacOS()) return SpawnMac(options);
        // Non-blocking: writes go through PtyWriter's thread, which must be able to give up on a child that never reads
        // (a blocked write(2) on a pty master isn't even woken when the child dies). Read polls first.
        int master = OpenMaster();
        try
        {
            if (grantpt(master) != 0) throw Error("grantpt");
            if (unlockpt(master) != 0) throw Error("unlockpt");

            byte* nameBuf = stackalloc byte[256];
            int rc = ptsname_r(master, nameBuf, 256);
            if (rc != 0) throw new IOException($"ptsname_r failed: errno {rc}");
            string slavePath = Marshal.PtrToStringUTF8((nint)nameBuf)!;

            SetSize(master, options.Columns, options.Rows);

            var argv = options.Arguments ?? [options.Program];
            var env = options.Environment ?? Pty.DefaultEnvironment();
            int pid = SpawnChild(options.Program, argv, env, slavePath, options.WorkingDirectory);
            return new UnixPty(master, pid, slavePath);
        }
        catch
        {
            close(master);
            throw;
        }
    }

    /// <summary>How often <see cref="OpenMaster"/> tries again after a transient failure (5, 10, 20, 40, 80 ms apart).</summary>
    private const int MasterOpenRetries = 5;

    /// <summary>
    /// posix_openpt, non-blocking and close-on-exec, tried again a few times when the kernel fails it transiently. xnu
    /// hands out pty slots through a clone hook that picks a free slot (or the next one) before the open allocates it,
    /// without a lock in between: when another pty closes at that moment, the open finds its slot out of range and fails
    /// with ENXIO, though few ptys are in use (tty_ptmx.c, ptmx_clone and ptmx_get_ioctl). Opening panes while others
    /// close hits it; the next try gets the freed slot. EAGAIN and EINTR are retried too. A real shortage (the limit
    /// reached) still fails, after about 155 ms.
    /// </summary>
    internal static int OpenMaster()
    {
        int errno = 0;
        for (int attempt = 0; attempt <= MasterOpenRetries; attempt++)
        {
            if (attempt > 0) Thread.Sleep(5 << (attempt - 1));
            int master = posix_openpt(O_RDWR | O_NOCTTY | O_CLOEXEC | O_NONBLOCK);
            if (master >= 0) return master;
            errno = Marshal.GetLastPInvokeError();
            if (!IsTransientOpenError(errno)) break;
        }
        throw new IOException($"posix_openpt failed: errno {errno}");
    }

    internal static bool IsTransientOpenError(int errno) => errno == ENXIO || errno == EAGAIN || errno == EINTR;

    /// <summary>
    /// Takes over a pty master and its child that this process inherited (the upgrade restart: the previous erikterm
    /// exec'd into this one, App/Upgrade/). Checks that <paramref name="fd"/> is a pty master and <paramref name="pid"/>
    /// a child of this process, then makes the descriptor close-on-exec and non-blocking like a spawned one.
    /// </summary>
    public static UnixPty Adopt(int fd, int pid)
    {
        if (fd < 0 || fcntl(fd, F_GETFD, 0) < 0) throw new IOException($"descriptor {fd} isn't open");
        byte* nameBuf = stackalloc byte[256];
        int rc = ptsname_r(fd, nameBuf, 256);
        if (rc != 0) throw new IOException($"descriptor {fd} isn't a pseudo-terminal (ptsname_r: errno {rc})");
        string slavePath = Marshal.PtrToStringUTF8((nint)nameBuf)!;
        var pty = new UnixPty(fd, pid, slavePath);
        int status;
        int waited = waitpid(pid, &status, WNOHANG);
        if (waited < 0) throw new IOException($"process {pid} isn't a child of this process (waitpid: errno {Marshal.GetLastPInvokeError()})");
        if (waited == pid) pty._exitCode = DecodeStatus(status); // it exited during the handoff: the pane reports that
        if (fcntl(fd, F_SETFD, FD_CLOEXEC) < 0) throw Error("fcntl(F_SETFD)");
        int flags = fcntl(fd, F_GETFL, 0);
        if (flags < 0 || fcntl(fd, F_SETFL, flags | O_NONBLOCK) < 0) throw Error("fcntl(F_SETFL)");
        return pty;
    }

    /// <summary>
    /// The upgrade restart: a copy of the master descriptor that survives exec (no close-on-exec), for the next process
    /// to <see cref="Adopt"/>. -1 when the pty is already closed.
    /// </summary>
    public int DuplicateMaster()
    {
        int fd = Volatile.Read(ref _master);
        if (fd < 0) return -1;
        int copy = fcntl(fd, F_DUPFD, 3);
        if (copy < 0) throw Error("fcntl(F_DUPFD)");
        return copy;
    }

    private static int SpawnChild(string program, IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> env,
        string slavePath, string? cwd)
    {
        var strings = new NativeUtf8Strings();

        byte* actions = (byte*)NativeMemory.AllocZeroed(FileActionsSize);
        byte* attr = (byte*)NativeMemory.AllocZeroed(SpawnAttrSize);
        byte* sigs = (byte*)NativeMemory.AllocZeroed(SigSetSize);
        byte** argvPtr = (byte**)NativeMemory.AllocZeroed((nuint)(argv.Count + 1), (nuint)sizeof(nint));
        byte** envPtr = (byte**)NativeMemory.AllocZeroed((nuint)(env.Count + 1), (nuint)sizeof(nint));
        try
        {
            for (int i = 0; i < argv.Count; i++) argvPtr[i] = strings.Add(argv[i]);
            int k = 0;
            foreach (var (key, value) in env) envPtr[k++] = strings.Add($"{key}={value}");

            Check(posix_spawn_file_actions_init(actions), "posix_spawn_file_actions_init");
            Check(posix_spawn_file_actions_addopen(actions, 0, strings.Add(slavePath), O_RDWR, 0), "addopen");
            Check(posix_spawn_file_actions_adddup2(actions, 0, 1), "adddup2");
            Check(posix_spawn_file_actions_adddup2(actions, 0, 2), "adddup2");
            if (cwd is not null) Check(posix_spawn_file_actions_addchdir_np(actions, strings.Add(cwd)), "addchdir");

            Check(posix_spawnattr_init(attr), "posix_spawnattr_init");
            // The .NET runtime blocks/handles signals; give the shell a clean slate.
            sigemptyset(sigs);
            Check(posix_spawnattr_setsigmask(attr, sigs), "setsigmask");
            sigfillset(sigs);
            Check(posix_spawnattr_setsigdefault(attr, sigs), "setsigdefault");
            Check(posix_spawnattr_setflags(attr, (short)(POSIX_SPAWN_SETSID | POSIX_SPAWN_SETSIGMASK | POSIX_SPAWN_SETSIGDEF)), "setflags");

            int pid;
            int rc = posix_spawnp(&pid, strings.Add(program), actions, attr, argvPtr, envPtr);
            if (rc != 0) throw new IOException($"posix_spawnp('{program}') failed: errno {rc}");
            return pid;
        }
        finally
        {
            posix_spawn_file_actions_destroy(actions);
            posix_spawnattr_destroy(attr);
            NativeMemory.Free(actions);
            NativeMemory.Free(attr);
            NativeMemory.Free(sigs);
            NativeMemory.Free(argvPtr);
            NativeMemory.Free(envPtr);
            strings.Dispose();
        }
    }

    public int ForegroundProcessId
    {
        get
        {
            int fd = Volatile.Read(ref _master);
            if (fd < 0) return -1;
            // On Linux, TIOCGPGRP on the master reports the slave's foreground process group (macOS too: tty_dev.c).
            int pgid = tcgetpgrp(fd);
            return pgid > 0 ? pgid : -1;
        }
    }

    public string? ForegroundProcessName
    {
        get
        {
            int pgid = ForegroundProcessId;
            if (pgid <= 0) return null;
            if (OperatingSystem.IsMacOS()) return ProcessInfo.MacProcessName(pgid);
            try
            {
                string comm = File.ReadAllText($"/proc/{pgid}/comm").Trim();
                return comm.Length > 0 ? comm : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>How often a read with nothing to do checks whether the child is still there: often at first, then rarely.</summary>
    private const int ChildCheckMs = 1000, SlowChildCheckMs = 5000, ChecksBeforeSlowing = 5;

    internal static int ChildCheckDelay(int checks) => checks < ChecksBeforeSlowing ? ChildCheckMs : SlowChildCheckMs;

    /// <summary>Blocking read from the master. Returns 0 once the child side is gone (EOF / EIO) or the pty was disposed.</summary>
    public int Read(Span<byte> buffer, Func<bool>? idle)
    {
        bool quiet = false; // no output for Pty.IdleAfterMs: idle steps may run
        int checks = 0; // times this read has looked at the child
        fixed (byte* p = buffer)
        {
            while (true)
            {
                int fd = Volatile.Read(ref _master);
                if (fd < 0) return 0;
                nint n = read(fd, p, buffer.Length);
                if (n >= 0) return (int)n;
                if (AfterFailedRead(fd, idle, ref quiet, ref checks) is { } result) return result;
            }
        }
    }

    /// <summary>Handles a read that returned an error: the value to return from <see cref="Read"/>, or null to read again.</summary>
    private int? AfterFailedRead(int fd, Func<bool>? idle, ref bool quiet, ref int checks)
    {
        int errno = Marshal.GetLastPInvokeError();
        if (errno == EINTR) return null;
        if (errno == EIO) return 0;
        if (errno != EAGAIN) throw new IOException($"read failed: errno {errno}");
        return WaitForOutput(fd, idle, ref quiet, ref checks) ? null : 0;
    }

    /// <summary>Nothing to read: runs idle work or waits. False once the child is gone, true to look for output again.</summary>
    private bool WaitForOutput(int fd, Func<bool>? idle, ref bool quiet, ref int checks)
    {
        if (idle is not null)
        {
            if (!quiet)
            {
                int ready = Wait(fd, POLLIN, Pty.IdleAfterMs, out short r);
                if (WaitFailed(ready, r)) return false;
                if (ready != 0) return true; // output (or EINTR): read it
                quiet = true;
            }
            if (idle()) return true; // one step of idle work, then look for output again
        }
        if (WaitForOutputOrExit(fd)) return true;
        int waited = Wait(fd, POLLIN, ChildCheckDelay(checks++), out short revents);
        if (WaitFailed(waited, revents)) return false;
        // Normally the child's exit shows up as EIO; not while something it left behind still holds the terminal open.
        return waited != 0 || !TryGetExitCode(out _);
    }

    /// <summary>
    /// How long one wait for output or the child's exit takes at most. A pty disposed meanwhile is noticed then, and only
    /// then really closed: the wait keeps it open for a child that ignores SIGHUP.
    /// </summary>
    private const int LongWaitMs = 15_000;

    /// <summary>
    /// Linux: sleeps until there is output (true: look for it) or the child has exited, without waking up now and then
    /// to check on it. False when the child is gone or can't be watched: the checks with a timeout take over, which give
    /// what it left behind a moment to write its last output.
    /// </summary>
    private bool WaitForOutputOrExit(int fd)
    {
        if (!OperatingSystem.IsLinux()) return false;
        int child;
        lock (_exitLock)
        {
            if (_exitCode != int.MinValue) return false; // collected: its process id may be another's
            child = (int)syscall(SYS_pidfd_open, ProcessId, 0);
        }
        if (child < 0) return false; // a kernel before 5.3
        try
        {
            PollFd* fds = stackalloc PollFd[2];
            fds[0] = new PollFd { Fd = fd, Events = POLLIN };
            fds[1] = new PollFd { Fd = child, Events = POLLIN };
            int ready = poll(fds, 2, LongWaitMs);
            return ready == 0 || (ready > 0 && fds[0].Revents != 0 && (fds[0].Revents & POLLNVAL) == 0);
        }
        finally
        {
            _ = close(child);
        }
    }

    private static bool WaitFailed(int ready, short revents) =>
        (ready < 0 && Marshal.GetLastPInvokeError() != EINTR) || (revents & POLLNVAL) != 0;

    /// <summary>
    /// Writes all of <paramref name="data"/>, waiting for the child to read as long as it takes. Only for callers that
    /// accept that (tests); <see cref="Pty.Write"/> queues instead (<see cref="PtyWriter"/>).
    /// </summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            int n = WriteSome(data, -1);
            if (n < 0) return; // child gone
            data = data[n..];
        }
    }

    /// <summary>One non-blocking write, after waiting up to <paramref name="timeoutMs"/> for room (IPtySink).</summary>
    public int WriteSome(ReadOnlySpan<byte> data, int timeoutMs)
    {
        if (data.IsEmpty) return 0;
        fixed (byte* p = data)
        {
            while (true)
            {
                int fd = Volatile.Read(ref _master);
                if (fd < 0) return -1;
                nint n = write(fd, p, data.Length);
                if (n >= 0) return (int)n;
                if (AfterFailedWrite(fd, timeoutMs) is { } result) return result;
            }
        }
    }

    /// <summary>Handles a write that returned an error: the value to return from <see cref="WriteSome"/>, or null to write again.</summary>
    private static int? AfterFailedWrite(int fd, int timeoutMs)
    {
        int errno = Marshal.GetLastPInvokeError();
        if (errno == EINTR) return null;
        if (errno != EAGAIN) return -1; // EIO: the child side is gone
        int ready = Wait(fd, POLLOUT, timeoutMs, out short revents);
        if (ready < 0 && Marshal.GetLastPInvokeError() == EINTR) return null;
        if (ready < 0 || (revents & POLLNVAL) != 0) return -1;
        if (ready == 0) return 0; // still no room: the caller checks whether to give up
        return null; // POLLOUT, or POLLHUP/POLLERR: the write says which (EIO once the child is gone)
    }

    /// <summary>
    /// Waits for <paramref name="fd"/> to be readable (POLLIN) or writable (POLLOUT): poll(2), except on macOS, where
    /// select(2) is used for the pty master (poll there goes through kqueue, which has long been unreliable for
    /// devices; select uses the tty driver's own d_select).
    /// </summary>
    private static int Wait(int fd, short events, int timeoutMs, out short revents)
    {
        if (OperatingSystem.IsMacOS() && fd is >= 0 and < 1024) return SelectWait(fd, events, timeoutMs, out revents);
        var pfd = new PollFd { Fd = fd, Events = events };
        int ready = poll(&pfd, 1, timeoutMs);
        revents = pfd.Revents;
        return ready;
    }

    public bool ReadsThroughMsys => false;

    public void Resize(int columns, int rows, int pixelWidth, int pixelHeight) =>
        SetSize(_master, columns, rows, pixelWidth, pixelHeight);

    private static void SetSize(int fd, int columns, int rows, int pixelWidth = 0, int pixelHeight = 0)
    {
        var ws = new WinSize
        {
            Cols = (ushort)Math.Clamp(columns, 1, ushort.MaxValue),
            Rows = (ushort)Math.Clamp(rows, 1, ushort.MaxValue),
            XPixel = (ushort)Math.Clamp(pixelWidth, 0, ushort.MaxValue),
            YPixel = (ushort)Math.Clamp(pixelHeight, 0, ushort.MaxValue),
        };
        if (ioctl(fd, TIOCSWINSZ, &ws) != 0) throw Error("ioctl(TIOCSWINSZ)");
    }

    /// <summary>Waits for the child and returns its exit status (128+signal if killed).</summary>
    public int WaitForExit()
    {
        if (_exitCode != int.MinValue) return _exitCode;
        int status;
        while (waitpid(ProcessId, &status, 0) < 0)
        {
            if (Marshal.GetLastPInvokeError() == EINTR) continue;
            lock (_exitLock)
            {
                if (_exitCode == int.MinValue) _exitCode = -1; // else another thread collected it meanwhile
                return _exitCode;
            }
        }
        lock (_exitLock)
        {
            _exitCode = DecodeStatus(status);
            return _exitCode;
        }
    }

    public bool TryGetExitCode(out int exitCode)
    {
        bool gone = Collect();
        exitCode = _exitCode;
        return gone && exitCode != int.MinValue;
    }

    /// <summary>Takes the child's exit status if it has exited. False while it still runs; true also when it isn't our child.</summary>
    private bool Collect()
    {
        lock (_exitLock)
        {
            if (_exitCode != int.MinValue) return true;
            int status;
            int waited = waitpid(ProcessId, &status, WNOHANG);
            if (waited == ProcessId) _exitCode = DecodeStatus(status);
            return waited != 0;
        }
    }

    private static int DecodeStatus(int status) =>
        (status & 0x7F) == 0 ? (status >> 8) & 0xFF : 128 + (status & 0x7F);

    /// <summary>
    /// SIGHUP, and from then on <see cref="ChildReaper"/> sees to it that the child is collected, however long it takes to
    /// go and whoever has stopped waiting for it. A child already collected gets nothing: its process id may be another's.
    /// </summary>
    public void Hangup()
    {
        lock (_exitLock)
        {
            if (_exitCode != int.MinValue) return;
            kill(ProcessId, SIGHUP);
        }
        ChildReaper.Add(Collect);
    }

    public void Dispose()
    {
        int fd = Interlocked.Exchange(ref _master, -1);
        if (fd >= 0) close(fd);
    }

    private static void Check(int rc, string what)
    {
        if (rc != 0) throw new IOException($"{what} failed: errno {rc}");
    }

    private static IOException Error(string what) =>
        new($"{what} failed: errno {Marshal.GetLastPInvokeError()}");
}
