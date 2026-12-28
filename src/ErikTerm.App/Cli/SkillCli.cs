using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Cli;

/// <summary>
/// <c>erikterm cli install-skill</c>: puts erikterm's skill where coding agents look for personal skills (or takes it
/// out), after showing what it would do and asking. <c>erikterm cli skill</c>: prints the guide that skill points to.
/// Neither needs a running erikterm.
/// </summary>
internal static class SkillCli
{
    public static int PrintGuide(TextWriter stdout, Func<string, string?> env, string? processPath)
    {
        stdout.Write(SkillSetup.Guide(StatusLineSetup.ErikTermCommand(env, processPath, OperatingSystem.IsWindows())));
        stdout.Flush();
        return CliExit.Ok;
    }

    public static int Run(CliInvocation inv, TextReader stdin, TextWriter stdout, Func<string, string?> env, string? processPath)
    {
        var setup = SkillSetup.Create(env, processPath);
        var checks = setup.Inspect(SkillAgent.All.Where(a => inv.Agent is null or "all" || a.Flag == inv.Agent));
        if (inv.DryRun || !inv.Yes)
        {
            var plan = checks.ConvertAll(c => setup.Apply(c, inv.Uninstall, dryRun: true));
            Print(plan, stdout, setup);
            bool pending = plan.Exists(r => r.Pending);
            if (pending && !inv.Uninstall) PrintFile(setup.Wanted, stdout);
            if (inv.DryRun || !pending) return ExitCode(plan);
            if (!Confirmed(inv.Uninstall, stdin, stdout)) return CliExit.Failed;
        }
        var done = checks.ConvertAll(c => setup.Apply(c, inv.Uninstall, dryRun: false));
        Print(done, stdout, setup);
        return ExitCode(done);
    }

    private static int ExitCode(List<SkillResult> results) => results.Exists(r => r.Failed) ? CliExit.Failed : CliExit.Ok;

    /// <summary>"Claude Code (~/.claude/skills/erikterm/SKILL.md): added erikterm's skill", a line per file.</summary>
    private static void Print(List<SkillResult> results, TextWriter stdout, SkillSetup setup)
    {
        foreach (var r in results)
            stdout.WriteLine($"{r.Check.Names} ({setup.Tilde(r.Check.Path)}): {r.Message}");
    }

    private static void PrintFile(string wanted, TextWriter stdout)
    {
        stdout.WriteLine();
        stdout.WriteLine("The file:");
        stdout.WriteLine();
        foreach (string line in wanted.TrimEnd('\n').Split('\n')) stdout.WriteLine(line.Length > 0 ? "    " + line : "");
        stdout.WriteLine();
    }

    /// <summary>Asks; anything but y or yes, and nobody there to answer, is no.</summary>
    private static bool Confirmed(bool uninstall, TextReader stdin, TextWriter stdout)
    {
        stdout.Write(uninstall ? "Remove it? [y/N] " : "Write it? [y/N] ");
        stdout.Flush();
        string? answer = stdin.ReadLine();
        if (DevcontainerReview.IsYes(answer)) return true;
        if (answer is null) stdout.WriteLine();
        stdout.WriteLine(answer is null ? "Nothing changed: there was no answer. Add --yes to go ahead without the question." : "Nothing changed.");
        return false;
    }
}
