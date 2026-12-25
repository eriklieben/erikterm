namespace ErikTerm.App.Integrations.Ci;

/// <summary>
/// A repository's home for CI, from its remote URL: GitHub ("owner/repo", <see cref="Slug"/>) or Azure DevOps
/// (<see cref="Org"/>, <see cref="Project"/>, <see cref="Repo"/>). Nothing here is fetched: the parts come from the URL.
/// </summary>
internal sealed record CiRemote(CiHost Host, string? Slug, string Org = "", string Project = "", string Repo = "")
{
    /// <summary>The organization's URL az takes as --org.</summary>
    public string OrgUrl => "https://dev.azure.com/" + Uri.EscapeDataString(Org);

    /// <summary>The project's web address, for the browser (Azure DevOps).</summary>
    public string ProjectUrl => OrgUrl + "/" + Uri.EscapeDataString(Project);

    /// <summary>A GitHub repository.</summary>
    public static CiRemote GitHub(string slug) => new(CiHost.GitHub, slug);

    /// <summary>
    /// The host of a remote URL: github.com (any of the forms <see cref="GitStatusParser.GitHubSlug"/> knows), or Azure
    /// DevOps in its three forms, <c>https://[user@]dev.azure.com/org/project/_git/repo</c>,
    /// <c>git@ssh.dev.azure.com:v3/org/project/repo</c> and <c>https://org.visualstudio.com/[DefaultCollection/]project/_git/repo</c>
    /// (also its ssh form, <c>org@vs-ssh.visualstudio.com:v3/org/project/repo</c>); else null.
    /// </summary>
    public static CiRemote? Parse(string url)
    {
        url = url.Trim();
        if (GitStatusParser.GitHubSlug(url) is { } slug) return GitHub(slug);
        return AzureDevOps(url);
    }

    private static CiRemote? AzureDevOps(string url)
    {
        if (url.Length > 2048) return null;
        if (SshPath(url) is { } parts) return parts is [var org, var project, var repo] ? Make(org, project, repo) : null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return null;
        return FromHttps(uri);
    }

    /// <summary>The path after an Azure DevOps SSH host (ORG/PROJECT/REPO, split); null when it isn't one.</summary>
    private static string[]? SshPath(string url)
    {
        string lower = url.ToLowerInvariant();
        foreach (var ssh in (ReadOnlySpan<string>)["ssh.dev.azure.com:v3/", "vs-ssh.visualstudio.com:v3/"])
        {
            int at = lower.IndexOf(ssh, StringComparison.Ordinal);
            if (at >= 0) return Split(url[(at + ssh.Length)..]);
        }
        return null;
    }

    /// <summary>An https remote on dev.azure.com or ORG.visualstudio.com.</summary>
    private static CiRemote? FromHttps(Uri uri)
    {
        var path = Split(uri.AbsolutePath);
        string host = uri.Host.ToLowerInvariant();
        if (host == "dev.azure.com")
            return path is [var org, var project, "_git", var repo] ? Make(org, project, repo) : null;
        if (host.EndsWith(".visualstudio.com", StringComparison.Ordinal))
        {
            string org = host[..^".visualstudio.com".Length];
            if (path is ["DefaultCollection", .. var rest]) path = rest;
            return path is [var project, "_git", var repo] ? Make(org, project, repo) : null;
        }
        return null;
    }

    private static string[] Split(string path)
    {
        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        return path.Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static CiRemote? Make(string org, string project, string repo)
    {
        org = Uri.UnescapeDataString(org);
        project = Uri.UnescapeDataString(project);
        repo = Uri.UnescapeDataString(repo);
        return Ok(org) && Ok(project) && Ok(repo) ? new CiRemote(CiHost.AzureDevOps, null, org, project, repo) : null;

        // The URL is whatever the repository's config holds, and these parts become arguments of az: none may look like an
        // option (a leading '-') or hold a control character. Such a remote is not an Azure DevOps remote to erikterm.
        static bool Ok(string s) =>
            s.Length is > 0 and <= 256 && s[0] != '-' && s is not ("." or "..") && !s.AsSpan().ContainsAny("\"'<>`\\/") && !s.Any(char.IsControl);
    }

    /// <summary>
    /// The CI remote from <c>git config --get-regexp ^remote\..*\.url$</c> output: origin first, then upstream, then any
    /// other remote either host knows.
    /// </summary>
    public static CiRemote? FromRemotes(string configOutput)
    {
        CiRemote? origin = null, upstream = null, other = null;
        foreach (var raw in configOutput.Split('\n'))
        {
            var line = raw.Trim();
            int space = line.IndexOf(' ');
            if (space <= 0 || Parse(line[(space + 1)..]) is not { } remote) continue;
            string key = line[..space];
            if (key == "remote.origin.url") origin ??= remote;
            else if (key == "remote.upstream.url") upstream ??= remote;
            else other ??= remote;
        }
        return origin ?? upstream ?? other;
    }
}
