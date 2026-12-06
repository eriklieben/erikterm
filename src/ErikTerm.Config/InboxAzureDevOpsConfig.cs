namespace ErikTerm.Config;

/// <summary>
/// One <c>[[inbox_azure_devops]]</c>: an Azure DevOps project whose pull requests and work items Issues &amp; PRs shows,
/// and optionally a team of it whose review requests and work items are listed too.
/// </summary>
public sealed record InboxAzureDevOpsSettings(string Organization, string Project, string? Team = null);

/// <summary>
/// The <c>inbox_azure_devops</c> setting: an array of tables.
/// <code>
/// [[inbox_azure_devops]]
/// organization = "contoso"     # dev.azure.com/contoso
/// project = "web"
/// team = "web Team"            # optional
/// </code>
/// </summary>
public static class InboxAzureDevOpsConfig
{
    public const string Key = "inbox_azure_devops";
    private const string OrganizationKey = "organization", ProjectKey = "project", TeamKey = "team";
    private static readonly string[] Fields = [OrganizationKey, ProjectKey, TeamKey];
    private static readonly string[] OrganizationPrefixes = ["https://dev.azure.com/", "http://dev.azure.com/", "dev.azure.com/"];

    /// <summary>Reads the setting's value; a bad entry is reported through <paramref name="warn"/> and skipped.</summary>
    public static List<InboxAzureDevOpsSettings> Read(object? value, Action<string> warn)
    {
        var result = new List<InboxAzureDevOpsSettings>();
        List<object> entries;
        switch (value)
        {
            case List<object> array: entries = array; break;
            case TomlTable single: entries = [single]; break; // [inbox_azure_devops] instead of [[inbox_azure_devops]]
            default:
                warn($"{Key}: expected [[{Key}]] tables with an organization and a project");
                return result;
        }
        var seen = new HashSet<InboxAzureDevOpsSettings>();
        for (int i = 0; i < entries.Count; i++)
        {
            string where = $"{Key}[{i + 1}]";
            if (entries[i] is not TomlTable table) { warn($"{where}: expected a table with an organization and a project"); continue; }
            if (ReadOne(table, where, warn) is not { } entry) continue;
            if (seen.Add(entry with { Organization = entry.Organization.ToLowerInvariant(), Project = entry.Project.ToLowerInvariant(), Team = entry.Team?.ToLowerInvariant() }))
                result.Add(entry);
        }
        return result;
    }

    private static InboxAzureDevOpsSettings? ReadOne(TomlTable t, string where, Action<string> warn)
    {
        foreach (string key in t.Keys.Where(k => !Fields.Contains(k)))
            warn($"{where}: unknown field '{key}' ({string.Join(", ", Fields)})" + SettingsLoader.DidYouMean(key, Fields));
        string? organization = Organization(Text(t, OrganizationKey, where, warn));
        string? project = Text(t, ProjectKey, where, warn);
        string? team = Text(t, TeamKey, where, warn);
        if (organization is null || !IsName(organization))
        {
            warn($"{where}: needs organization = \"name\" (as in dev.azure.com/name)");
            return null;
        }
        if (project is null || !IsName(project))
        {
            warn($"{where}: needs project = \"name\"");
            return null;
        }
        if (team is { Length: > 0 } && !IsName(team))
        {
            warn($"{where}: team \"{team}\" isn't a team name (left out)");
            team = null;
        }
        return new InboxAzureDevOpsSettings(organization, project, team is { Length: > 0 } ? team : null);
    }

    /// <summary>The organization's name, also from <c>https://dev.azure.com/name</c> or <c>https://name.visualstudio.com</c>.</summary>
    internal static string? Organization(string? text)
    {
        if (text is null) return null;
        text = text.Trim().TrimEnd('/');
        foreach (string prefix in OrganizationPrefixes)
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return text[prefix.Length..];
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) text = text[(scheme + 3)..];
        int dot = text.IndexOf(".visualstudio.com", StringComparison.OrdinalIgnoreCase);
        return dot > 0 ? text[..dot] : text;
    }

    /// <summary>A name az can be given and erikterm can quote: no slashes, quotes or control characters (as Azure DevOps allows).</summary>
    public static bool IsName(string s) =>
        s.Length is > 0 and <= 256 && s is not ("." or "..") && s.Trim() == s && !s.AsSpan().ContainsAny("\0\n\r\t\"'<>`\\/");

    private static string? Text(TomlTable t, string key, string where, Action<string> warn)
    {
        if (!t.TryGet(key, out var v, out _)) return null;
        if (v is string s && !s.Any(char.IsControl)) return s.Trim();
        warn($"{where}: {key} must be a string without control characters");
        return null;
    }
}
