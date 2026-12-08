namespace ErikTerm.App;

/// <summary>The verbs an <c>erikterm:</c> link may name. Each one only opens UI.</summary>
internal enum InternalVerb { Worktrees }

/// <summary>
/// An <c>erikterm:&lt;verb&gt;[?query]</c> link (OSC 8), handled inside erikterm and never handed to the system opener
/// (<see cref="LinkOpener"/> doesn't allow the scheme). The prompt puts them on its segments, but any program, file
/// or remote host can print one, so:
/// <list type="bullet">
/// <item>A verb may only open UI. It never runs a command, types into a pane (no SendString), writes files, changes
/// settings, or creates or removes anything. Never map verbs to keybinding action names: add each one to
/// <see cref="InternalVerb"/> and to the fixed switch that runs it (WindowLinks.RunInternal).</item>
/// <item>Query values are data. The only parameter is <c>worktrees?path=</c> (percent-encoded, absolute), and the
/// list opens for it only when it is the clicked pane's directory or one above it.</item>
/// <item>Anything else (another verb, another parameter, a fragment, <c>erikterm://</c>) is not a link erikterm
/// runs.</item>
/// </list>
/// </summary>
internal sealed record InternalLink(InternalVerb Verb, string? Path)
{
    public const string Scheme = "erikterm";

    /// <summary>What the hover hint shows instead of the raw URL.</summary>
    public string Label => Verb switch
    {
        InternalVerb.Worktrees => "Open worktrees",
        _ => "Open in erikterm",
    };

    /// <summary>The context-menu entry (Title Case, like the menu's other items).</summary>
    public string MenuLabel => Verb switch
    {
        InternalVerb.Worktrees => "Open Worktrees",
        _ => "Open in erikterm",
    };

    /// <summary>Whether <paramref name="uri"/> uses the <c>erikterm:</c> scheme (valid or not).</summary>
    public static bool IsInternal(string uri) =>
        uri.Length > Scheme.Length && uri[Scheme.Length] == ':' && uri.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>The link, or null when it isn't an <c>erikterm:</c> link with an allowed verb and parameters.</summary>
    public static InternalLink? Parse(string uri)
    {
        if (!IsInternal(uri) || uri.AsSpan().ContainsAny('\0', '\n', '\r') || uri.Contains('#')) return null;
        string rest = uri[(Scheme.Length + 1)..];
        string verb = rest, query = "";
        if (rest.IndexOf('?') is >= 0 and var q)
        {
            verb = rest[..q];
            query = rest[(q + 1)..];
            if (query.Length == 0) return null;
        }
        return verb switch
        {
            "worktrees" => ParseWorktrees(query),
            _ => null,
        };
    }

    /// <summary>A link's <paramref name="path"/> when it is <paramref name="cwd"/> or a directory above it; else null.</summary>
    public static string? DirectoryFor(string? path, string cwd, bool windows)
    {
        if (path is not { Length: > 0 } || !System.IO.Path.IsPathFullyQualified(path)) return null;
        string full;
        try { full = System.IO.Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        return Agents.SessionPaths.IsUnder(cwd, full, windows) ? full : null;
    }

    private static InternalLink? ParseWorktrees(string query)
    {
        if (query.Length == 0) return new InternalLink(InternalVerb.Worktrees, null);
        string? path = null;
        foreach (string pair in query.Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0 || pair[..eq] != "path" || path is not null) return null;
            path = Decode(pair[(eq + 1)..]);
            if (path is null) return null;
        }
        return new InternalLink(InternalVerb.Worktrees, path);
    }

    private static string? Decode(string value)
    {
        string path;
        try { path = Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return null; }
        if (path.Length == 0 || path.AsSpan().ContainsAny('\0', '\n', '\r') || !System.IO.Path.IsPathFullyQualified(path)) return null;
        return path;
    }
}
