namespace ErikTerm.App;

/// <summary>
/// Whether a file is something to read in an editor. Its content decides, not its name: a zero byte near the start means it
/// isn't text (what git goes by), and so does a PDF's signature. An SVG image is text, but is taken for the picture it is
/// unless the link names a line.
/// </summary>
internal static class TextFile
{
    private const int Probe = 8000;

    public static bool OpensInEditor(string path, int line) =>
        (line > 0 || !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) && IsText(path);

    /// <summary>True as well for a file that can't be read: the editor says why.</summary>
    public static bool IsText(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            Span<byte> start = stackalloc byte[Probe];
            return IsText(start[..file.ReadAtLeast(start, Probe, throwOnEndOfStream: false)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    internal static bool IsText(ReadOnlySpan<byte> start)
    {
        if (start.StartsWith("%PDF-"u8)) return false;
        bool utf16 = start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || start.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]);
        return utf16 || !start.Contains((byte)0);
    }
}
