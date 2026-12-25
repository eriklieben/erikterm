using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.Pty;

namespace ErikTerm.App.Prompt;

/// <summary>
/// Whether a shell is what would read keys typed into a pane now. What erikterm types and runs by itself at a prompt
/// asks this first: "Go to folder" and a click on a folder of the prompt, which type a line and Enter. Where the prompt
/// is on the screen comes from marks that any output can print, so the marks alone don't say who reads the keys: with
/// ssh, a REPL or a pager in front they would go to that program. (A click that moves the cursor in the command line
/// doesn't ask: it works at a remote shell's prompt too, and types cursor keys only, at most PromptClick.MaxKeys.)
/// </summary>
internal static class ShellInFront
{
    /// <summary>
    /// Whether what's in the foreground of <paramref name="pane"/> is a shell waiting at its prompt, as far as can be
    /// told. <paramref name="gate"/> guards the pane's terminal.
    /// </summary>
    public static bool AtPrompt(Pane pane, Lock gate)
    {
        bool running, alt;
        lock (gate) (running, alt) = (pane.Term.CommandRunning, pane.Term.IsAlternateScreen);
        if (running || alt) return false;
        return IsShell(pane.Pty.ForegroundProcessName, pane.Pty.ForegroundProcessGroup, pane.Pty.ProcessId);
    }

    /// <summary>
    /// The rule: the program in front is a shell erikterm knows by name (<see cref="ShellCd.IsShell"/>). Where the
    /// system gives no name (Windows, at times), the pane's own program is taken to be in front unless the foreground
    /// group says otherwise.
    /// </summary>
    internal static bool IsShell(string? frontName, Func<int> frontGroup, int paneProcess)
    {
        if (frontName is not null) return ShellCd.IsShell(frontName);
        int group = frontGroup();
        return group <= 0 || group == paneProcess;
    }
}
