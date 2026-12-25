using System.Text;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Integrations;

/// <summary>
/// Reads a small file that a folder supplies (global.json, package.json, .nvmrc, the files in .git), for code that runs
/// on its own in whatever folder a shell is in. A repository can make such a name a link to <c>/dev/zero</c>, which
/// never ends, or a FIFO, which never answers. So only a regular file is opened (a link counts when what it finally
/// points at is one), and at most <see cref="MaxBytes"/> are read.
/// </summary>
internal static class SmallFile
{
    /// <summary>More than any of these files holds by hand; a bigger one is treated as unreadable.</summary>
    public const int MaxBytes = 1 << 20;

    /// <summary>The file's bytes; null when there is none, it isn't a regular file, it is bigger than <paramref name="maxBytes"/> or it can't be read.</summary>
    public static byte[]? ReadBytes(string path, int maxBytes = MaxBytes)
    {
        try
        {
            if (!IsRegular(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            long length = stream.Length;
            if (length > maxBytes) return null;
            // One byte more than it says it has: a file that reports no size (as those in /proc do) is read to its end, up to the limit.
            var buffer = new byte[(int)Math.Max(length, 0) + 1];
            int total = 0;
            while (true)
            {
                if (total == buffer.Length)
                {
                    if (total > maxBytes) return null;
                    Array.Resize(ref buffer, Math.Min(Math.Max(buffer.Length * 2, 4096), maxBytes + 1));
                }
                int n = stream.Read(buffer, total, buffer.Length - total);
                if (n == 0) break;
                total += n;
            }
            return total > maxBytes ? null : buffer.AsSpan(0, total).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The file as text (UTF-8 unless a byte order mark says otherwise, as File.ReadAllText reads it); null as <see cref="ReadBytes"/>.</summary>
    public static string? ReadText(string path, int maxBytes = MaxBytes)
    {
        if (ReadBytes(path, maxBytes) is not { } bytes) return null;
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// True for a regular file, also through links; false for a directory, device, FIFO, socket, a link to one of those
    /// or to nothing, and for what can't be examined.
    /// </summary>
    public static bool IsRegular(string path)
    {
        try
        {
            if (!UnixFiles.Supported)
            {
                var info = new FileInfo(path);
                return info.Exists && (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0;
            }
            var stat = UnixFiles.LStat(path);
            if (stat is { Type: UnixFiles.S_IFLNK })
                stat = File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target ? UnixFiles.LStat(target.FullName) : null;
            return stat is { Type: UnixFiles.S_IFREG };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
