using System.Text;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The lines of a file in <c>.git</c> that can be long by rights (packed-refs, a reflog), read one at a time, for code
/// that runs on its own in whatever folder a shell is in. Such a file comes with the repository, so it can be anything:
/// only a regular file is read (<see cref="SmallFile.IsRegular"/>), a file bigger than <see cref="MaxBytes"/> is not
/// read at all, and the reading stops at a line longer than <see cref="MaxLineBytes"/>. Memory stays at one buffer
/// whatever the file holds. The small files of <c>.git</c> (HEAD, config, a ref) go through <see cref="SmallFile"/>.
/// </summary>
internal static class GitLines
{
    /// <summary>
    /// The longest line read: an object name, a ref name (git keeps them under a path's length) and a reflog's message
    /// fit several times over.
    /// </summary>
    public const int MaxLineBytes = 16 * 1024;

    /// <summary>The biggest file read: packed-refs of a repository with several hundred thousand refs.</summary>
    public const long MaxBytes = 64L << 20;

    /// <summary>
    /// The file's lines, without their line ends. Nothing for a file that isn't there, isn't a regular file, is bigger
    /// than <paramref name="maxBytes"/> or can't be read; the lines up to the first one longer than
    /// <paramref name="maxLineBytes"/> otherwise.
    /// </summary>
    public static IEnumerable<string> Read(string path, int maxLineBytes = MaxLineBytes, long maxBytes = MaxBytes)
    {
        FileStream? stream = Open(path, maxBytes);
        if (stream is null) yield break;
        using (stream)
        {
            byte[] buffer = new byte[Math.Max(maxLineBytes + 1, 64 * 1024)]; // at least a whole line and its end
            int have = 0;
            long total = 0;
            while (true)
            {
                int n = Fill(stream, buffer, have);
                total += n;
                if (total > maxBytes) yield break; // it grew, or never said how big it is
                have += n;
                int start = 0, end;
                while ((end = LineEnd(buffer, start, have, maxLineBytes)) >= 0)
                {
                    yield return Line(buffer, start, end);
                    start = end + 1;
                }
                if (end == TooLong) yield break; // a line longer than any of git's: not read further
                if (n == 0)
                {
                    if (have > start) yield return Line(buffer, start, have); // the last line, without a line end
                    yield break;
                }
                have -= start;
                Buffer.BlockCopy(buffer, start, buffer, 0, have);
            }
        }
    }

    private const int NoneYet = -1, TooLong = -2;

    /// <summary>
    /// Where the line that starts at <paramref name="start"/> ends (its line feed), among the <paramref name="have"/>
    /// bytes read so far; <see cref="NoneYet"/> when its end hasn't been read, <see cref="TooLong"/> when it is longer
    /// than <paramref name="maxLineBytes"/> either way.
    /// </summary>
    private static int LineEnd(byte[] buffer, int start, int have, int maxLineBytes)
    {
        int nl = Array.IndexOf(buffer, (byte)'\n', start, have - start);
        int length = (nl < 0 ? have : nl) - start;
        if (length > maxLineBytes) return TooLong;
        return nl < 0 ? NoneYet : nl;
    }

    private static FileStream? Open(string path, long maxBytes)
    {
        FileStream? stream = null;
        try
        {
            if (!SmallFile.IsRegular(path)) return null;
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            if (stream.Length <= maxBytes) return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // unreadable: no lines
        }
        stream?.Dispose();
        return null;
    }

    /// <summary>Reads into the buffer's free part; 0 at the end of the file, and when it can no longer be read.</summary>
    private static int Fill(FileStream stream, byte[] buffer, int have)
    {
        try { return stream.Read(buffer, have, buffer.Length - have); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static string Line(byte[] buffer, int start, int end)
    {
        if (end > start && buffer[end - 1] == (byte)'\r') end--;
        return Encoding.UTF8.GetString(buffer, start, end - start);
    }
}
