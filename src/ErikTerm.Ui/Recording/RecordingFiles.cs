using System.Globalization;
using System.Text;

namespace ErikTerm.Ui.Recording;

/// <summary>Where recordings go and what they are called: pure, so the rules can be tested.</summary>
public static class RecordingFiles
{
    /// <summary>
    /// The default folder: erikterm/ in the videos folder when there is one (<paramref name="videos"/>, from
    /// <see cref="VideosFolderFromUserDirs"/> or the platform), else ~/erikterm-recordings.
    /// </summary>
    public static string DefaultFolder(string home, string? videos, Func<string, bool> directoryExists) =>
        videos is { Length: > 0 } v && directoryExists(v) ? Path.Combine(v, "erikterm") : Path.Combine(home, "erikterm-recordings");

    /// <summary>
    /// Makes the recordings folder when it isn't there: for the user alone (0700 on Unix; on Windows it gets its
    /// parent's permissions). Folders above it are made the usual way, and a folder that exists keeps the permissions
    /// it has: it may be one the user shares on purpose.
    /// </summary>
    public static void CreateFolder(string folder)
    {
        if (Directory.Exists(folder)) return;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }
        if (Path.GetDirectoryName(Path.GetFullPath(folder)) is { Length: > 0 } parent) Directory.CreateDirectory(parent);
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>XDG_VIDEOS_DIR from the text of ~/.config/user-dirs.dirs (<c>XDG_VIDEOS_DIR="$HOME/Videos"</c>); null when it isn't set.</summary>
    public static string? VideosFolderFromUserDirs(string text, string home)
    {
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("XDG_VIDEOS_DIR=", StringComparison.Ordinal)) continue;
            string value = line["XDG_VIDEOS_DIR=".Length..].Trim().Trim('"');
            if (value.StartsWith("$HOME", StringComparison.Ordinal)) value = home + value["$HOME".Length..];
            value = value.TrimEnd('/');
            // xdg-user-dirs sets an unused folder to $HOME itself: no videos folder then.
            return value.Length == 0 || value == home.TrimEnd('/') || !Path.IsPathRooted(value) ? null : value;
        }
        return null;
    }

    /// <summary>"2026-12-05-143012-make-test.cast": the start time and the pane's title, safe as a file name everywhere.</summary>
    public static string FileName(DateTime started, string? title)
    {
        string stamp = started.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);
        string name = Slug(title);
        return name.Length > 0 ? $"{stamp}-{name}.cast" : $"{stamp}.cast";
    }

    /// <summary>Letters, digits, '.', '_' and '-' kept (any script), runs of anything else become one '-'; at most 60 characters.</summary>
    public static string Slug(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var sb = new StringBuilder();
        foreach (var rune in title.EnumerateRunes())
        {
            bool keep = Rune.IsLetterOrDigit(rune) || rune.Value is '.' or '_' or '-';
            if (keep) sb.Append(rune.ToString());
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            if (sb.Length >= 60) break;
        }
        return sb.ToString().Trim('-', '.');
    }

    /// <summary><paramref name="fileName"/> in <paramref name="folder"/>, with -2, -3 … when it is taken.</summary>
    public static string UniquePath(string folder, string fileName, Func<string, bool> exists)
    {
        string path = Path.Combine(folder, fileName);
        string stem = Path.GetFileNameWithoutExtension(fileName), ext = Path.GetExtension(fileName);
        int i = 2;
        while (exists(path))
        {
            path = Path.Combine(folder, $"{stem}-{i.ToString(CultureInfo.InvariantCulture)}{ext}");
            i++;
        }
        return path;
    }
}
