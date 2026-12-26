using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary><c>erikterm prompt</c> on the command line, and the running instance's prompt service.</summary>
public class PromptCliTests
{
    /// <summary>An environment with only a private home (no config, no socket) and <paramref name="extra"/>.</summary>
    private static Func<string, string?> Env(PromptTempDir tmp, params (string Name, string Value)[] extra) => name =>
    {
        foreach (var (n, v) in extra) if (n == name) return v;
        return name switch
        {
            "HOME" => tmp.Path,
            "XDG_CONFIG_HOME" => Path.Combine(tmp.Path, "config"),
            "PATH" => "",
            _ => null,
        };
    };

    private static (int Code, string Out, string Err) Run(Func<string, string?> env, params string[] args)
    {
        using var stdout = new MemoryStream();
        using var stderr = new StringWriter();
        int code = PromptCli.Run(args, stdout, stderr, env);
        return (code, Encoding.UTF8.GetString(stdout.ToArray()), stderr.ToString());
    }

    [Test]
    public async Task Help_prints_the_usage_and_no_arguments_is_an_error()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var env = Env(tmp);

        // Act
        var help = Run(env, "--help");
        var none = Run(env);

        // Assert
        await Assert.That((help.Code, none.Code)).IsEqualTo((0, 2));
        await Assert.That(help.Out).Contains("erikterm prompt init pwsh");
    }

    [Test]
    [Arguments("init")]
    [Arguments("init", "tcsh")]
    [Arguments("print", "--shell", "csh")]
    [Arguments("print", "--shell")]
    [Arguments("print", "--shell", "zsh", "--width", "wide")]
    [Arguments("print", "--shell", "zsh", "--colour", "red")]
    [Arguments("draw")]
    public async Task Bad_command_lines_are_reported_with_exit_code_2(params string[] args)
    {
        // Arrange
        using var tmp = new PromptTempDir();

        // Act
        var result = Run(Env(tmp), args);

        // Assert
        await Assert.That(result.Code).IsEqualTo(2);
        await Assert.That(result.Err).StartsWith("erikterm prompt: ");
        await Assert.That(result.Out).IsEmpty();
    }

    [Test]
    public async Task Init_prints_the_shell_script_with_the_marks_for_other_terminals()
    {
        // Arrange
        using var tmp = new PromptTempDir();

        // Act
        var result = Run(Env(tmp), "init", "bash");

        // Assert
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Out).Contains("--shell bash").And.Contains("TERM_PROGRAM");
    }

    [Test]
    public async Task Print_draws_the_prompt_here_with_the_config_files_prompt_table()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string config = tmp.File("erikterm.toml", "[prompt]\npreset = \"plain\"\nsegments = [\"exit\"]\nglyphs = \"plain\"\nmarker = \"$\"\n");
        string cwd = tmp.Sub("work");
        var env = Env(tmp, ("ERIKTERM_SOCKET", Path.Combine(tmp.Path, "no-such-socket")));

        // Act
        var result = Run(env, "print", "--shell", "fish", "--cwd", cwd, "--exit", "3", "--duration-ms", "", "--width", "80", "--first", "--config-file", config);

        // Assert
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Out).Contains("exit 3").And.Contains("$");
    }

    [Test]
    public async Task Print_options_fill_the_query_and_a_negative_duration_is_left_out()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string[] args = ["print", "--shell", "zsh", "--cwd", "/x", "--exit", "1", "--duration-ms", "-5", "--width", "100", "--local"];

        // Act
        bool ok = PromptCli.ParsePrint(args, Env(tmp), out var print, out string? error);
        var query = print.Query;

        // Assert
        await Assert.That((ok, print.Local, print.ConfigFile, print.Service, error)).IsEqualTo((true, true, (string?)null, (string?)null, (string?)null));
        await Assert.That((query.Shell, query.Cwd, query.Exit, query.DurationMs, query.Width)).IsEqualTo(("zsh", "/x", (int?)1, (long?)null, (int?)100));
    }

    [Test]
    public async Task Without_a_config_file_the_defaults_stand()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("bad", "erikterm.toml"), "[prompt\n");

        // Act
        var prompt = PromptCli.LoadPrompt(null, Env(tmp));
        var broken = PromptCli.LoadPrompt(Path.Combine(tmp.Path, "bad", "erikterm.toml"), Env(tmp));
        var statusline = PromptCli.LoadStatusline(null, Env(tmp));

        // Assert
        await Assert.That((prompt.Preset, broken.Preset, statusline.Configured)).IsEqualTo((PromptPreset.Powerline, PromptPreset.Powerline, false));
    }

    // ---- The instance's service ---------------------------------------------------------------------------------------

    [Test]
    public async Task The_service_answers_a_prompt_request_as_text_or_raw()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var settings = new Settings { Prompt = new PromptSettings { Preset = PromptPreset.Plain, Names = ["exit"], NerdGlyphs = false } };
        var service = new PromptService(() => settings);
        var query = new PromptQuery { Shell = "bash", Cwd = tmp.Path, Exit = 1, Width = 80 };

        // Act
        var missing = service.Prompt(new IpcRequest { Command = "prompt", ShellPrompt = new PromptQuery { Shell = "bash" } });
        var text = service.Prompt(new IpcRequest { Command = "prompt", ShellPrompt = query });
        query.Raw = true;
        var raw = service.Prompt(new IpcRequest { Command = "prompt", ShellPrompt = query });

        // Assert
        await Assert.That(missing.Ok).IsFalse();
        await Assert.That(text.Output).Contains("exit 1");
        await Assert.That((raw.Output, raw.RawOutput)).IsEqualTo(((string?)null, text.Output));
    }

    [Test]
    [Arguments(null, 2)]
    [Arguments(42.0, 1)] // Copilot CLI
    public async Task The_service_wraps_Claude_Codes_status_line_to_the_pane(double? credits, int rows)
    {
        // Arrange
        var settings = new Settings { Statusline = new StatuslineSettings { Configured = true, Names = ["model", "context"] } };
        var service = new PromptService(() => settings);
        var usage = new UsageInfo { Model = "Opus 5.5", ContextPercent = 38, ContextTokens = 380_000, ContextSize = 1_000_000, AiCredits = credits };
        var query = new PromptQuery { Shell = "statusline", Width = 30 };

        // Act
        string line = service.Statusline(new IpcRequest { Command = "report-usage", Usage = usage, ShellPrompt = query })!;

        // Assert
        await Assert.That(line.Split('\n').Length).IsEqualTo(rows);
    }

    [Test]
    public async Task The_service_draws_the_status_line_only_when_asked()
    {
        // Arrange
        var settings = new Settings();
        var service = new PromptService(() => settings);
        var usage = new UsageInfo { Model = "Opus 5.5", CostUsd = 0.42, ContextPercent = 38 };

        // Act
        string? notAsked = service.Statusline(new IpcRequest { Command = "report-usage", Usage = usage });
        string? asked = service.Statusline(new IpcRequest { Command = "report-usage", Usage = usage, ShellPrompt = new PromptQuery { Shell = "statusline" } });

        // Assert
        await Assert.That(notAsked).IsNull();
        await Assert.That(asked).IsEqualTo("Opus 5.5 · $0.42 · 38% ctx");
    }

    [Test]
    public async Task Outside_erikterm_the_status_line_follows_the_statusline_table_when_there_is_one()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string config = tmp.File("erikterm.toml", "[statusline]\npreset = \"plain\"\nsegments = [\"model\"]\n");
        var usage = new UsageInfo { Model = "Opus 5.5", Effort = "high", CostUsd = 0.42, ContextPercent = 38 };

        // Act
        string drawn = ErikTerm.App.Cli.AgentCli.DrawLine(usage, Env(tmp, ("ERIKTERM_CONFIG_FILE", config)));
        string plain = ErikTerm.App.Cli.AgentCli.DrawLine(usage, Env(tmp));
        string none = ErikTerm.App.Cli.AgentCli.DrawLine(null, Env(tmp));

        // Assert
        await Assert.That(drawn).Contains("Opus 5.5 · high").And.DoesNotContain("$0.42");
        await Assert.That(plain).IsEqualTo("Opus 5.5 · $0.42 · 38% ctx");
        await Assert.That(none).IsEmpty();
    }
}
