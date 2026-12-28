using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ErikTerm.App.Native;

/// <summary>
/// Linux: room for more than 64 open files, made while SDL starts. A process begins with a table for 64; opening one
/// more makes the kernel grow it, and with several threads that waits for every processor to pass through the scheduler
/// (some 10 ms). A window drawn with Vulkan gets there halfway through opening. Growing the table on another thread
/// doesn't hold up the opens that still fit.
/// </summary>
internal static partial class FileTableRoom
{
    /// <summary>The table's size after <see cref="Reserve"/>: more than a window with a few panes opens.</summary>
    internal const int Files = 256;

    private const int DupFdCloexec = 1030; // F_DUPFD_CLOEXEC, linux/fcntl.h

    /// <summary>Hook from Run before SDL starts.</summary>
    public static void ReserveInBackground()
    {
        if (OperatingSystem.IsLinux()) _ = Task.Run(Reserve);
    }

    /// <summary>Opens a file at the table's last place and closes it again; the table keeps its size. False when that isn't allowed (ulimit -n).</summary>
    internal static bool Reserve()
    {
        try
        {
            using var file = File.OpenHandle("/dev/null");
            using var last = new SafeFileHandle(Duplicate(file, DupFdCloexec, Files - 1), ownsHandle: true);
            return !last.IsInvalid;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    [LibraryImport("libc", EntryPoint = "fcntl")]
    private static partial int Duplicate(SafeFileHandle file, int command, int from);
}
