using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ErikTerm.App.Native;

/// <summary>Keeps the computer from going to sleep by itself while it is held.</summary>
internal interface ISleepBlock
{
    bool Held { get; }
    /// <summary>False when the system has no way to, or refused.</summary>
    bool Take();
    void Release();
}

/// <summary>
/// The system's own way: Linux systemd-inhibit (blocks sleep, not the screen's lock; closing the lid still suspends unless
/// logind is set up otherwise), macOS caffeinate -i, Windows SetThreadExecutionState (of the calling thread, the main one).
/// On Linux and macOS the tool runs <c>cat</c> on a pipe from this process: the pipe closes when erikterm ends, however it
/// ends, or becomes a new version, and the block goes with it.
/// </summary>
internal sealed partial class SleepBlock : ISleepBlock
{
    private Process? _holder;
    private bool _windowsHeld;

    public bool Held => _windowsHeld || _holder is { HasExited: false };

    public bool Take()
    {
        if (Held) return true;
        if (OperatingSystem.IsWindows()) return _windowsHeld = SetThreadExecutionState(EsContinuous | EsSystemRequired) != 0;
        Release(); // a holder that ended by itself
        return Command(OperatingSystem.IsMacOS()) is [var tool, .. var args] && Start(tool, args);
    }

    internal static string[] Command(bool macOS) => macOS
        ? ["/usr/bin/caffeinate", "-i", "/bin/cat"]
        : ["systemd-inhibit", "--what=sleep", "--mode=block", "--who=erikterm", "--why=A coding agent is working", "cat"];

    private bool Start(string tool, string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            _holder = Process.Start(info);
            return _holder is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false; // not installed: the computer sleeps as it is set up to
        }
    }

    public void Release()
    {
        if (OperatingSystem.IsWindows())
        {
            if (_windowsHeld) _ = SetThreadExecutionState(EsContinuous);
            _windowsHeld = false;
            return;
        }
        if (_holder is not { } holder) return;
        _holder = null;
        try { holder.StandardInput.Close(); } // cat ends, and the block with it
        catch (IOException) { /* it had ended already */ }
        holder.Dispose();
    }

    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32")]
    private static partial uint SetThreadExecutionState(uint flags);
}
