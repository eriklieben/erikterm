using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App.Cli;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Agents;

/// <summary>
/// A coding agent that reads personal skills. <paramref name="Id"/> is AgentCatalog's, <paramref name="Flag"/> the CLI's.
/// Its settings folder (<paramref name="SettingsVariable"/>, else <paramref name="SettingsFolder"/> under the home folder)
/// tells whether it is used here. Claude Code has its skills in there; the others read the shared ~/.agents/skills.
/// <paramref name="Reload"/>: what its documentation asks for in a running session, if anything.
/// </summary>
internal sealed record SkillAgent(string Id, string Flag, string Name, string? SettingsVariable, string SettingsFolder, bool Shared, string? Reload = null)
{
    private const string SharedFolder = ".agents";

    /// <summary>https://code.claude.com/docs/en/skills; it notices a new skill by itself.</summary>
    public static readonly SkillAgent Claude = new(AgentSessionFiles.ClaudeAgent, "claude", "Claude Code", "CLAUDE_CONFIG_DIR", ".claude", Shared: false);
    /// <summary>https://learn.chatgpt.com/docs/build-skills; it notices a new skill by itself. CODEX_HOME doesn't move the skills.</summary>
    public static readonly SkillAgent Codex = new("codex", "codex", "Codex", "CODEX_HOME", ".codex", Shared: true);
    /// <summary>https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-skills</summary>
    public static readonly SkillAgent Copilot = new(AgentSessionFiles.CopilotAgent, "copilot", "Copilot CLI", "COPILOT_HOME", ".copilot", Shared: true,
        "a running Copilot CLI needs /skills reload");
    /// <summary>https://geminicli.com/docs/cli/skills/</summary>
    public static readonly SkillAgent Gemini = new("gemini-cli", "gemini", "Gemini CLI", null, ".gemini", Shared: true,
        "a running Gemini CLI needs /skills reload");
    /// <summary>https://docs.factory.com/cli/configuration/skills</summary>
    public static readonly SkillAgent Droid = new("droid", "droid", "Droid", null, ".factory", Shared: true);

    public static readonly SkillAgent[] All = [Claude, Codex, Copilot, Gemini, Droid];

    public static SkillAgent? ById(string? id) => Array.Find(All, a => a.Id == id);

    /// <summary>Where it keeps its settings.</summary>
    public string Settings(Func<string, string?> env, string home) =>
        SettingsVariable is not null && env(SettingsVariable) is { Length: > 0 } dir ? dir : Path.Combine(home, SettingsFolder);

    /// <summary>The folder its <c>skills</c> folder is in.</summary>
    public string Root(Func<string, string?> env, string home) => Shared ? Path.Combine(home, SharedFolder) : Settings(env, home);
}

/// <summary>What is at the place of erikterm's skill.</summary>
internal enum SkillState
{
    Missing,
    Installed,
    /// <summary>An older erikterm's, untouched since, or one whose erikterm is gone.</summary>
    Outdated,
    /// <summary>Not erikterm's to change (the user's edits, another file, a link); <see cref="SkillCheck.Problem"/> says why.</summary>
    LeftAlone,
}

/// <summary>
/// A skill file as found, and the agents (of those asked about) that read it. <paramref name="Link"/>: a folder above it is
/// a link, and to where. <paramref name="Command"/>: how the file there starts erikterm.
/// </summary>
internal sealed record SkillCheck(IReadOnlyList<SkillAgent> Agents, string Path, SkillState State, string? Problem = null, string? Link = null, string? Command = null)
{
    public string Names => string.Join(", ", Agents.Select(a => a.Name));
    /// <summary>The agent's skills folder.</summary>
    public string SkillsFolder => System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(Path)!)!;
    /// <summary>Set-up would write the file.</summary>
    public bool CanSetUp => State is SkillState.Missing or SkillState.Outdated;
    public bool CanRemove => State is SkillState.Installed or SkillState.Outdated;
}

/// <summary>What <see cref="SkillSetup.Apply"/> did, or with <paramref name="Pending"/> would do, to a skill file.</summary>
internal sealed record SkillResult(SkillCheck Check, string Message, bool Changed = false, bool Pending = false, bool Failed = false);

/// <summary>
/// Puts erikterm's skill (contrib/skill/SKILL.md) where coding agents look for personal skills, and takes it out again.
/// The file's last line holds the text's revision and a checksum, so a file the user changed is told from one an older
/// erikterm wrote: only the second is replaced or removed. The skill grants nothing (no allowed-tools): it only points
/// to the guide <c>erikterm cli skill</c> prints. Environment and home folder are the caller's, so tests use their own.
/// </summary>
internal sealed partial class SkillSetup(Func<string, string?> env, string home, string erikterm)
{
    /// <summary>Goes up when contrib/skill/SKILL.md changes: that is what replaces the installed files (SkillSetupTests checks it).</summary>
    public const int Revision = 2;
    public const string FolderName = "erikterm";
    public const string FileName = "SKILL.md";
    private const string DefaultCommand = "erikterm";
    private const string NotOurs = "it isn't erikterm's";
    private const int MaxFileBytes = 64 << 10;

    [GeneratedRegex(@"<!-- erikterm-skill (\d{1,6}) sha256:[0-9a-f]{64} -->\n\z")]
    private static partial Regex SignaturePattern();

    [GeneratedRegex("^(.+) cli skill$", RegexOptions.Multiline)]
    private static partial Regex CommandPattern();

    /// <summary>The setup for this process: its environment, its home folder and the command that starts it.</summary>
    public static SkillSetup Create(Func<string, string?> env, string? processPath)
    {
        bool windows = OperatingSystem.IsWindows();
        return new(env, StatusLineCli.Home(env, windows), StatusLineSetup.ErikTermCommand(env, processPath, windows));
    }

    // ---- The texts --------------------------------------------------------------------------------

    /// <summary>The guide, with <paramref name="command"/> as the way to start erikterm.</summary>
    public static string Guide(string command) => Resource("guide.md", command);

    /// <summary>The SKILL.md to install: the text and its signature line.</summary>
    public static string SkillFile(string command) => Sign(Resource(FileName, command));

    internal static string Sign(string body, int revision = Revision) =>
        string.Create(CultureInfo.InvariantCulture, $"{body}<!-- erikterm-skill {revision} sha256:{Checksum(body)} -->\n");

    internal static string Checksum(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    internal static string Resource(string name, string command)
    {
        using var stream = typeof(SkillSetup).Assembly.GetManifestResourceStream("skill/" + name)
            ?? throw new InvalidOperationException($"skill/{name} isn't embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace(DefaultCommand + " cli", command + " cli", StringComparison.Ordinal);
    }

    /// <summary>The file this erikterm installs.</summary>
    public string Wanted => SkillFile(erikterm);

    /// <summary>The path with the home folder as ~.</summary>
    public string Tilde(string path) => StatusLineCli.Tilde(path, home);

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>The agent is used here: its settings folder exists.</summary>
    public bool IsUsed(SkillAgent agent) => Directory.Exists(agent.Settings(env, home));

    /// <summary>What is at the skill files of <paramref name="agents"/> now, one check for agents that share a file.</summary>
    public List<SkillCheck> Inspect(IEnumerable<SkillAgent> agents) =>
        [.. agents.GroupBy(a => a.Root(env, home), StringComparer.Ordinal).Select(g => InspectRoot(g.Key, [.. g]))];

    public SkillCheck Inspect(SkillAgent agent) => InspectRoot(agent.Root(env, home), [agent]);

    private static SkillCheck InspectRoot(string root, SkillAgent[] agents)
    {
        string skills = Path.Combine(root, "skills");
        string folder = Path.Combine(skills, FolderName);
        string path = Path.Combine(folder, FileName);
        try
        {
            if ((LinkProblem(folder) ?? LinkProblem(path)) is { } problem) return new(agents, path, SkillState.LeftAlone, problem);
            return ReadFile(new(agents, path, SkillState.Missing, Link: LinkNote(root) ?? LinkNote(skills)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(agents, path, SkillState.LeftAlone, $"it can't be read ({ex.Message})");
        }
    }

    private static SkillCheck ReadFile(SkillCheck missing)
    {
        SkillCheck LeftAlone(string problem) => missing with { State = SkillState.LeftAlone, Problem = problem };

        var file = new FileInfo(missing.Path);
        if (!file.Exists) return Directory.Exists(missing.Path) ? LeftAlone("it is a folder") : missing;
        if (file.Length > MaxFileBytes) return LeftAlone(NotOurs);
        string text = File.ReadAllText(missing.Path);
        if (!text.Contains("<!-- erikterm-skill ", StringComparison.Ordinal)) return LeftAlone(NotOurs);
        var signature = SignaturePattern().Match(text);
        int revision = signature.Success ? int.Parse(signature.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : -1;
        if (!signature.Success || Sign(text[..signature.Index], revision) != text) return LeftAlone("it was changed since erikterm wrote it");
        string? command = UsableCommand(text);
        return missing with { State = revision < Revision || command is null ? SkillState.Outdated : SkillState.Installed, Command = command };
    }

    /// <summary>How the installed file starts erikterm; null when that program is gone (an AppImage that moved).</summary>
    private static string? UsableCommand(string text)
    {
        var match = CommandPattern().Match(text);
        if (!match.Success) return null;
        string command = match.Groups[1].Value;
        return command == DefaultCommand || File.Exists(ShellQuote.FirstWord(command, OperatingSystem.IsWindows())) ? command : null;
    }

    /// <summary>The skill's own folder or file being a link: erikterm neither writes through it nor replaces it.</summary>
    private static string? LinkProblem(string path) =>
        new FileInfo(path).LinkTarget is { } target ? $"{Path.GetFileName(path)} is a link to {target}" : null;

    /// <summary>A folder above the skill may be a link (dotfiles kept elsewhere): it is followed, and said.</summary>
    private static string? LinkNote(string folder) =>
        new DirectoryInfo(folder) is { LinkTarget: not null } link
            ? $"{Path.GetFileName(folder)} is a link to {link.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? link.LinkTarget}"
            : null;

    // ---- Changing ---------------------------------------------------------------------------------

    /// <summary>
    /// What an offer needs to know: null when the agent isn't used here, else its skill file. One an older erikterm wrote
    /// is brought up to date on the way, without asking: the user said yes to it before, and it is unchanged.
    /// </summary>
    public SkillCheck? InspectForOffer(SkillAgent agent)
    {
        if (!IsUsed(agent)) return null;
        var check = Inspect(agent);
        return check.State == SkillState.Outdated ? Apply(check, uninstall: false, dryRun: false).Check with { State = SkillState.Installed } : check;
    }

    /// <summary>
    /// Writes the skill (<paramref name="uninstall"/>: removes it); with <paramref name="dryRun"/> only says what it would
    /// do. Looks at the file again first: one that isn't erikterm's, or was changed, stays as it is.
    /// </summary>
    public SkillResult Apply(SkillCheck found, bool uninstall, bool dryRun)
    {
        var check = InspectRoot(Path.GetDirectoryName(found.SkillsFolder)!, [.. found.Agents]);
        if (check.State == SkillState.LeftAlone) return new(check, $"left alone: {check.Problem}", Failed: true);
        if (uninstall && !check.CanRemove) return new(check, "has no skill of erikterm's");
        if (!uninstall && !check.CanSetUp) return new(check, "already has erikterm's skill");
        if (dryRun) return new(check, "would " + Describe(check, uninstall, done: false), Pending: true);
        try
        {
            if (uninstall) Remove(check.Path);
            else PreferencesStore.WriteAtomic(check.Path, SkillFile(check.Command ?? erikterm));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(check, $"couldn't {(uninstall ? "remove" : "write")} it: {ex.Message}", Failed: true);
        }
        return new(check, Describe(check, uninstall, done: true), Changed: true);
    }

    /// <summary>Deletes the file, and its folder when nothing else is in it.</summary>
    private static void Remove(string path)
    {
        File.Delete(path);
        string folder = Path.GetDirectoryName(path)!;
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private static string Describe(SkillCheck check, bool uninstall, bool done)
    {
        string text = Verb(check.State, uninstall, done) + " erikterm's skill";
        return check.Link is { } link ? $"{text} ({link})" : text;
    }

    private static string Verb(SkillState state, bool uninstall, bool done)
    {
        if (uninstall) return done ? "removed" : "remove";
        if (state == SkillState.Outdated) return done ? "updated" : "update";
        return done ? "added" : "add";
    }
}
