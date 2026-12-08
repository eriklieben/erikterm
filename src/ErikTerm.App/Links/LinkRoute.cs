namespace ErikTerm.App;

/// <summary>Where a clicked hyperlink goes (<see cref="LinkRoute.Of"/>).</summary>
internal enum LinkRouteKind
{
    /// <summary>An <c>erikterm:</c> link with an allowed verb: run inside erikterm.</summary>
    Internal,
    /// <summary>An <c>erikterm:</c> link erikterm doesn't know: ignored, with a dim toast.</summary>
    InternalUnknown,
    /// <summary>A <c>file:</c> URL on this machine: the editor (or the system opener for a directory).</summary>
    LocalFile,
    /// <summary>A <c>file:</c> URL naming another computer: refused.</summary>
    RemoteFile,
    /// <summary>A scheme the system opener handles (http, https, mailto, …).</summary>
    System,
    /// <summary>Anything else: not opened.</summary>
    Refused,
}

/// <summary>
/// The routing of a clicked link: <c>erikterm:</c> links stay inside erikterm, local <c>file:</c> links go to the
/// editor like detected paths, links to another computer's files are refused, and the rest goes to
/// <see cref="LinkOpener"/> (which also refuses files that would run as programs).
/// </summary>
internal sealed record LinkRoute(LinkRouteKind Kind, InternalLink? Internal = null, FileUrl? File = null)
{
    public static LinkRoute Of(string uri, Func<string, bool> isLocalHost, bool windows)
    {
        uri = uri.Trim();
        if (InternalLink.IsInternal(uri))
            return InternalLink.Parse(uri) is { } link ? new LinkRoute(LinkRouteKind.Internal, link) : new LinkRoute(LinkRouteKind.InternalUnknown);
        if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (FileUrl.Parse(uri, isLocalHost, windows) is not { } file) return new LinkRoute(LinkRouteKind.Refused);
            return new LinkRoute(file.Local ? LinkRouteKind.LocalFile : LinkRouteKind.RemoteFile, File: file);
        }
        return new LinkRoute(LinkOpener.Normalize(uri) is null ? LinkRouteKind.Refused : LinkRouteKind.System);
    }

    /// <summary>For this machine.</summary>
    public static LinkRoute Of(string uri) => Of(uri, Panes.PaneCwd.IsLocalHost, OperatingSystem.IsWindows());
}
