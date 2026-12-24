using System.Globalization;

namespace ErikTerm.App.Host;

/// <summary>
/// One of the config's problems (ProcessConfig.Problems), taken apart: the file and line it is about, when it names
/// them, and what is wrong. The loader writes "path:3: font_size: expected a number", or "path: line 3: …" for a
/// syntax error; a font warning or a --set mistake names no file, and stays whole in <see cref="Message"/>.
/// </summary>
internal readonly record struct ConfigProblem(string? File, int Line, string Message)
{
    public static ConfigProblem Parse(string text, string configPath)
    {
        if (Numbered(text, ":", out var problem) || Numbered(text, ": line ", out problem)) return problem;
        // "path: message": the file could not be read.
        return text.StartsWith(configPath + ": ", StringComparison.Ordinal)
            ? new ConfigProblem(configPath, 0, text[(configPath.Length + 2)..])
            : new ConfigProblem(null, 0, text);
    }

    /// <summary>
    /// "file‹separator›3: message". A path has colons of its own (C:\…), so the line is the first number that stands
    /// between the separator and a colon.
    /// </summary>
    private static bool Numbered(string text, string separator, out ConfigProblem problem)
    {
        for (int at = text.IndexOf(separator, StringComparison.Ordinal); at > 0; at = text.IndexOf(separator, at + 1, StringComparison.Ordinal))
        {
            int digits = at + separator.Length, end = digits;
            while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
            if (end > digits && text.AsSpan(end).StartsWith(": ")
                && int.TryParse(text.AsSpan(digits, end - digits), NumberStyles.None, CultureInfo.InvariantCulture, out int line))
            {
                problem = new ConfigProblem(text[..at], line, text[(end + 2)..]);
                return true;
            }
        }
        problem = default;
        return false;
    }

    /// <summary>
    /// What the list shows in front of the message: "Line 3" for the config file, "theme.toml:3" for another file (a
    /// color scheme), "Problem" when no file is named. Never a folder: the message has to fit after it.
    /// </summary>
    public string Label(string configPath)
    {
        if (File is null) return "Problem";
        // Either separator: the message may come from a file named the Windows way, whatever this system uses.
        string name = File[(File.LastIndexOfAny(['/', '\\']) + 1)..];
        if (File != configPath) return Line > 0 ? $"{name}:{Line}" : name;
        return Line > 0 ? $"Line {Line}" : name;
    }
}
