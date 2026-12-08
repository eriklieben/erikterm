using System.Text.RegularExpressions;
using ErikTerm.App.Ipc;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The prompt's parsers and the status line's segments at their edges: odd input, missing figures, other forms.</summary>
public partial class PromptEdgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [GeneratedRegex(@"\e\[[0-9;]*m")]
    private static partial Regex Sgr();

    private static string Visible(string text) => Sgr().Replace(text, "");

    private sealed class NoGit : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => null;
    }

    private static string Line(UsageInfo u, string[] names, bool nerd = true, PromptPreset preset = PromptPreset.Plain) =>
        Visible(new PromptBuilder(new NoGit(), _ => null).Statusline(u, new StatuslineSettings { Configured = true, Preset = preset, Names = names, NerdGlyphs = nerd }, null, Now));

    // ---- Status line segments -----------------------------------------------------------------------------------------

    [Test]
    public async Task The_limits_segment_lists_each_window_and_is_left_out_without_any()
    {
        // Arrange
        var u = new UsageInfo
        {
            Model = "m",
            Limits = [new LimitInfo { Kind = "five_hour", UsedPercent = 42.4 }, new LimitInfo { Kind = "seven_day", UsedPercent = 55 }, new LimitInfo { Kind = "spend_limit", Period = "monthly", UsedPercent = 10 }],
        };

        // Act
        string shown = Line(u, ["limits"]);
        string none = Line(new UsageInfo { Model = "m", CostUsd = 1 }, ["limits"]);

        // Assert
        await Assert.That(shown).IsEqualTo("5h 42% · 7d 55% · monthly 10%");
        await Assert.That(none).IsEqualTo("m · $1.00"); // nothing to show: the plain line
    }

    [Test]
    public async Task The_model_cost_and_context_segments_take_what_is_known()
    {
        // Arrange
        var u = new UsageInfo { Model = "gpt-5.4", CostUsd = 0.42, AiCredits = 42, CostEstimated = true, ContextPercent = 12, ContextTokens = 900, ContextSize = 0 };

        // Act
        string line = Line(u, ["model", "cost", "context"], nerd: false);

        // Assert
        await Assert.That(line).StartsWith("gpt-5.4 · ~$0.42 · 42 credits · ").And.EndsWith(" 12%");
    }

    [Test]
    public async Task The_weekly_limit_as_text_without_glyphs_and_without_a_reset_time()
    {
        // Arrange
        var u = new UsageInfo { Model = "m", Limits = [new LimitInfo { Kind = "seven_day", UsedPercent = 120 }] };

        // Act
        string line = Line(u, ["weekly"], nerd: false);

        // Assert
        await Assert.That(line).IsEqualTo("7d 100%");
    }

    [Test]
    [Arguments(900L, "900")]
    [Arguments(62_000L, "62K")]
    [Arguments(1_500_000L, "1.5M")]
    public async Task Token_counts_are_short(long n, string expected)
    {
        // Arrange
        long tokens = n;

        // Act
        string text = PromptBuilder.Tokens(tokens);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    [Arguments(0L, "0m")]
    [Arguments(3540L, "59m")]
    [Arguments(3600L, "1h")]
    [Arguments(3900L, "1h 5m")]
    public async Task Minutes_round_up_and_turn_into_hours(long seconds, string expected)
    {
        // Arrange
        long s = seconds;

        // Act
        string text = PromptBuilder.Minutes(s);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task A_cache_with_only_its_lifetime_or_only_its_hit_rate_shows_what_it_has()
    {
        // Arrange
        var lifetime = new UsageInfo { Model = "m", CacheTtlSeconds = 300, CacheAt = Now.ToUnixTimeSeconds() - 60 };
        var hit = new UsageInfo { Model = "m", CacheHitPercent = 87.4 };

        // Act
        string a = Line(lifetime, ["cache"], nerd: false);
        string b = Line(hit, ["cache"], nerd: false);

        // Assert
        await Assert.That(a.Trim()).IsEqualTo("cache 4m/5m");
        await Assert.That(b.Trim()).IsEqualTo("cache 87% hit");
    }

    // ---- The transcript's cache figures -------------------------------------------------------------------------------

    [Test]
    public async Task The_cache_figures_come_from_the_newest_usage_lines()
    {
        // Arrange
        string tail = string.Join('\n',
            """{"message":{"usage":{"input_tokens":10,"cache_creation_input_tokens":0,"cache_read_input_tokens":90,"cache_creation":{"ephemeral_5m_input_tokens":5}}},"timestamp":"2026-12-08T11:00:00Z"}""",
            """{"message":"not an object","usage":1,"cache_":1}""",
            """{"message":{"usage":"none"},"cache_":1, "usage": 2}""",
            """{broken json "usage" cache_""",
            """{"type":"user"}""");

        // Act
        var info = TranscriptCache.Parse(tail);

        // Assert
        await Assert.That(info).IsEqualTo(new TranscriptCache.Info(90, 300, Now.AddHours(-1).ToUnixTimeSeconds()));
    }

    [Test]
    public async Task Without_input_or_cache_writes_there_are_no_figures()
    {
        // Arrange
        const string Tail = """{"message":{"usage":{"input_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0}}}""";

        // Act
        var info = TranscriptCache.Parse(Tail);
        var missing = TranscriptCache.Read(Path.Combine(Path.GetTempPath(), "no-such-transcript-" + Guid.NewGuid().ToString("N")));
        var none = TranscriptCache.Read(null);

        // Assert
        await Assert.That((info, missing, none)).IsEqualTo(((TranscriptCache.Info?)null, (TranscriptCache.Info?)null, (TranscriptCache.Info?)null));
    }

    // ---- .NET SDK ------------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("10.0.100", true)]
    [Arguments("10.0.100-rc.2+abc", true)]
    [Arguments("10.0", false)]
    [Arguments("10.x.100", false)]
    [Arguments("10.0.x", false)]
    public async Task Sdk_versions_have_three_numbers(string text, bool valid)
    {
        // Arrange
        string t = text;

        // Act
        var v = SdkVersion.Parse(t);

        // Assert
        await Assert.That(v is not null).IsEqualTo(valid);
    }

    [Test]
    public async Task Global_json_paths_list_sdk_folders_and_host_for_the_usual_places()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string file = tmp.File("global.json", """{ "sdk": { "paths": [".dotnet", "$host$"], "allowPrerelease": false } }""");
        var global = GlobalJson.Parse(file, File.ReadAllText(file))!;
        Func<string, string?> env = n => n switch { "DOTNET_ROOT" => "/opt/root", "HOME" => "/home/me", _ => null };

        // Act
        var roots = DotnetSdk.SdkRoots(global, "", env);
        var broken = GlobalJson.Parse(file, "{ not json");

        // Assert
        await Assert.That(global.AllowPrerelease).IsFalse();
        await Assert.That(roots[0]).IsEqualTo(Path.Combine(tmp.Path, ".dotnet"));
        await Assert.That(roots).Contains("/opt/root").And.Contains(Path.Combine("/home/me", ".dotnet"));
        await Assert.That(broken).IsNull();
    }

    [Test]
    public async Task A_global_json_version_nothing_matches_in_any_path_is_missing()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File("global.json", """{ "sdk": { "version": "9.0.100", "rollForward": "disable", "paths": ["a", "b"] } }""");
        tmp.File(Path.Combine("a", "sdk", "10.0.100", "dotnet.dll"), "");
        tmp.Sub("b", "sdk");

        // Act
        var result = DotnetSdk.Resolve(tmp.Path, "", _ => null);

        // Assert
        await Assert.That(result).IsEqualTo(("9.0.100", true));
    }

    // ---- Paths ---------------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("/", "/")]
    [Arguments("", "")]
    [Arguments("~", "~")]
    [Arguments("C:\\src\\app\\", "app")]
    public async Task The_folder_style_keeps_the_last_name(string path, string expected)
    {
        // Arrange
        string p = path;

        // Act
        string folder = PromptPaths.Folder(p);

        // Assert
        await Assert.That(folder).IsEqualTo(expected);
    }

    [Test]
    [Arguments("C:\\a\\b\\c\\d\\erikterm\\src", 18, "C:\\…\\erikterm\\src")]
    [Arguments("~/a", 2, "~/a")]
    [Arguments("~/abcdefgh/ijklmnop", 4, "~/…/ijklmnop")]
    public async Task Fitting_keeps_the_separator_and_never_drops_the_last_folder(string path, int max, string expected)
    {
        // Arrange
        string p = path;

        // Act
        string fitted = PromptPaths.Shorten(p, max);

        // Assert
        await Assert.That(fitted).IsEqualTo(expected);
    }

    [Test]
    [Arguments("/home/me/src", "", "/home/me/src")]
    [Arguments("/home/me", "/home/me", "~")]
    [Arguments("/home/meow", "/home/me", "/home/meow")]
    public async Task Home_becomes_a_tilde_only_as_a_whole_folder(string cwd, string home, string expected)
    {
        // Arrange
        string c = cwd;

        // Act
        string shown = PromptPaths.Tilde(c, home);

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
    }

    [Test]
    public async Task Path_helpers_handle_missing_files_and_an_empty_path_variable()
    {
        // Arrange
        string nowhere = Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"));

        // Act
        var stamp = PromptPaths.WriteTime(nowhere);
        string? onPath = PromptPaths.FindOnPath("definitely-not-a-tool", ":" + nowhere);
        string? noPath = PromptPaths.FindOnPath("sh", null);
        string[] up = [.. PromptPaths.UpTo("/a/b/c", null)];

        // Assert
        await Assert.That((stamp, onPath, noPath)).IsEqualTo((default(DateTime), (string?)null, (string?)null));
        await Assert.That(up).IsEquivalentTo(["/a/b/c"], CollectionOrdering.Matching);
    }
}
