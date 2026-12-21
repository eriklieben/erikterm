using System.Text.Json;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// The GitHub account GitHub Copilot CLI is signed in to, from <c>config.json</c> in its folder
/// (<c>$COPILOT_HOME</c>, else <c>~/.copilot</c>): <c>lastLoggedInUser</c> (<c>host</c>, <c>login</c>), which
/// <c>/login</c> and <c>/user</c> set. Copilot writes the file with <c>//</c> comments. Its tokens are elsewhere (the
/// system keychain) or in other keys of the file, which are never read.
/// </summary>
internal static class CopilotAccount
{
    /// <summary>A larger file isn't Copilot's state.</summary>
    private const int MaxBytes = 1 << 20;

    private static readonly JsonDocumentOptions s_options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The account's profile (<see cref="AgentProfile.CopilotAccount"/>); <see cref="AgentProfile.Copilot"/> when it can't be told.</summary>
    public static string Profile(string? copilotHome, string? home)
    {
        string? dir = copilotHome;
        if (string.IsNullOrEmpty(dir))
        {
            if (string.IsNullOrEmpty(home)) return AgentProfile.Copilot;
            dir = Path.Combine(home, ".copilot");
        }
        try
        {
            var file = new FileInfo(Path.Combine(dir, "config.json"));
            if (!file.Exists || file.Length > MaxBytes) return AgentProfile.Copilot;
            return FromConfig(File.ReadAllText(file.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return AgentProfile.Copilot; }
    }

    /// <summary>The account in config.json's text; <see cref="AgentProfile.Copilot"/> when it names none.</summary>
    public static string FromConfig(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, s_options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("lastLoggedInUser", out var user) || user.ValueKind != JsonValueKind.Object)
                return AgentProfile.Copilot;
            return AgentProfile.CopilotAccount(Text(user, "login"), Text(user, "host"));
        }
        catch (JsonException) { return AgentProfile.Copilot; }
    }

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
