using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>What a command's menu and actions hand to other parts of the window: the search bar, the editor and the agents.</summary>
internal interface ICommandBlockTools
{
    /// <summary>The search bar, limited to the command's lines (Windowing/WindowSearch.cs).</summary>
    void SearchInCommand(Pane pane, CommandBlock block);
    /// <summary>The command's output as a file in the editor, read-only (Vim/WindowVim.cs).</summary>
    void OpenOutputInEditor(Pane pane, CommandBlock block);
    /// <summary>The command, its exit status and output into an agent's input, which one is asked first (Agents/WindowAgents.cs).</summary>
    void SendToAgent(Pane pane, CommandBlock block);
}

/// <summary>
/// Shell integration's prompt marks (OSC 133): ScrollToPrompt jumps between prompts, SelectCommandOutput /
/// CopyCommandOutput select (and copy) a command's output, which the prompt gutter and the context menu offer too
/// (<see cref="WindowLinks"/>), OpenCommandOutputInEditor opens it as a file, and a right click on a command's mark
/// in the gutter opens that command's menu (<see cref="BlockMenu"/>).
/// </summary>
internal sealed class WindowPrompts(IFeatureWindow window, IPaneInput input, ICommandBlockTools tools, Lock gate)
{
    public const string NoMarksDetail = "erikterm integrates zsh, bash and fish by itself (shell_integration); for other shells see the README";

    /// <summary>Command block whose prompt or output contains the line (not the previous command's).</summary>
    public static CommandBlock? BlockContaining(Terminal t, long line)
    {
        var block = t.CommandAt(line);
        return block is { } b && line >= b.PromptLine && line <= b.OutputEnd ? b : null;
    }

    public static string DescribeBlock(CommandBlock b)
    {
        string cmd = b.Command.Length > 0 ? b.Command : "Command";
        string lines = b.LineCount == 1 ? "1 line" : $"{b.LineCount} lines";
        string status = b.ExitCode switch { Row.NoExitCode => "", 0 => "", _ => $" · exit {b.ExitCode}" };
        return $"{cmd} · {lines}{status}";
    }

    /// <summary>
    /// <see cref="DescribeBlock(CommandBlock)"/> and, for the latest commands (the terminal keeps the times of a few),
    /// when it ended and how long it ran: "dotnet test · 12 lines · exit 1 · 14:02 · took 48.2s". Once the prompt has
    /// shrunk to its marker this is the only place that still says so.
    /// </summary>
    public static string DescribeBlock(Terminal t, CommandBlock b)
    {
        string text = DescribeBlock(b);
        if (t.CommandEndedUtc(b.PromptLine) is not { } ended || StickyCommand.Duration(t.CommandDurationMs(b.PromptLine)) is not { } took) return text;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{text} · {ended.ToLocalTime():HH:mm} · took {took}");
    }

    public void ScrollToPrompt(int dir, uint key, ushort mod, long now)
    {
        var pane = window.Focused;
        long? target;
        bool usable;
        lock (gate)
        {
            var t = pane.Term;
            // While a command runs at the live view (fzf, a REPL) its keys are its own.
            usable = t.HasPromptMarks && !t.IsAlternateScreen && !(key != 0 && t.CommandRunning && t.ViewOffset == 0);
            target = usable ? t.FindPrompt(t.ViewTopLine, dir) : null;
            if (usable)
            {
                if (target is { } line) t.ScrollViewToLine(line);
                else if (dir > 0) t.ResetView();
            }
        }
        if (!usable)
        {
            // Without shell integration, in a full-screen app or while a command runs, the key belongs to the program.
            if (key != 0) input.PassThrough(key, mod);
            else window.Toast(ToastKind.Info, "No prompts marked yet", NoMarksDetail);
            return;
        }
        pane.ScrollActivityAt = now;
        if (target is { } l)
        {
            pane.Links.FlashLine = l;
            pane.Links.Flash.Snap(1);
            pane.Links.Flash.Set(0, now, 700);
        }
    }

    /// <summary>
    /// The command an action without a pointer is about: the one under the selection or, scrolled back, in the middle
    /// of the view, else the last one that ran. Caller holds the lock.
    /// </summary>
    public static CommandBlock? BlockAtFocus(Pane pane)
    {
        var t = pane.Term;
        long at;
        if (pane.Selection?.Range(t) is var (sl, _, _, _)) at = sl;
        else at = t.ViewOffset > 0 ? t.ViewTopLine + t.Rows / 2 : t.ScreenTopLine + t.CursorY;
        return t.CommandAt(at);
    }

    public void SelectLastCommand(bool copy) => WithBlockAtFocus((pane, b) => SelectBlock(pane, b, copy));

    /// <summary>OpenCommandOutputInEditor: that command's output as a file in the editor.</summary>
    public void OpenLastOutputInEditor() => WithBlockAtFocus(tools.OpenOutputInEditor);

    /// <summary>SendCommandToAgent: that command and its output to an agent.</summary>
    public void SendLastToAgent() => WithBlockAtFocus(tools.SendToAgent);

    private void WithBlockAtFocus(Action<Pane, CommandBlock> run)
    {
        var pane = window.Focused;
        CommandBlock? block;
        bool marks;
        lock (gate)
        {
            marks = pane.Term.HasPromptMarks;
            block = BlockAtFocus(pane);
        }
        if (block is { } b) run(pane, b);
        else if (!marks) window.Toast(ToastKind.Info, "No prompts marked yet", NoMarksDetail);
        else window.Toast(ToastKind.Info, "No command output", "The last command didn't print anything");
    }

    /// <summary>
    /// The menu of one command (a right click on its mark in the gutter): run it again, copy its command line or its
    /// output, search in it, open its output in the editor, send it to an agent. Run Again types the command at the prompt without pressing
    /// Enter, as the palette's does, and only while the shell waits at its prompt.
    /// </summary>
    public List<ContextMenu.Item> BlockMenu(Pane pane, CommandBlock b)
    {
        bool atPrompt;
        lock (gate) atPrompt = !pane.Term.CommandRunning && !pane.Term.IsAlternateScreen;
        bool hasCommand = b.Command.Length > 0;
        return
        [
            new("Run Again", Icons.Rerun, null, () => input.PasteText(pane, b.Command, broadcast: true), hasCommand && atPrompt),
            new("Copy Command", Icons.Copy, null, () => Clipboard.Copy(window, b.Command, "Copied command"), hasCommand),
            new("Copy Output", ShellIcons.Output, null, () => SelectBlock(pane, b, copy: true)),
            ContextMenu.Item.Separator,
            new("Search in This Command…", Icons.Search, null, () => tools.SearchInCommand(pane, b)),
            new("Open Output in Editor", Icons.Edit, null, () => tools.OpenOutputInEditor(pane, b)),
            new("Send to Agent…", Icons.Send, null, () => tools.SendToAgent(pane, b)),
        ];
    }

    public void SelectBlock(Pane pane, CommandBlock b, bool copy)
    {
        string text;
        lock (gate)
        {
            foreach (var other in window.Layout.LeafList) other.Selection = null;
            pane.Selection = new Selection
            {
                AnchorLine = b.OutputStart, AnchorCol = 0, HeadLine = b.OutputEnd, HeadCol = pane.Term.Columns - 1, Mode = SelectionMode.Line,
            };
            text = pane.Selection.Text(pane.Term);
            // Bring the start into view when it's off screen.
            var t = pane.Term;
            if (b.OutputStart < t.ViewTopLine || b.OutputStart >= t.ViewTopLine + t.Rows) t.ScrollViewToLine(Math.Max(t.FirstLine, b.PromptLine));
        }
        if (text.Length > 0) Sdl.SetPrimarySelectionText(text);
        if (copy && text.Length > 0) Sdl.SetClipboardText(text);
        window.Toast(ToastKind.Success, copy ? "Copied command output" : "Selected command output", DescribeBlock(b));
    }

    /// <summary>Command-palette hook.</summary>
    public static void AddCommands(Action<string, string, int, string, Func<bool>?> add)
    {
        add("Edit", "Quick Select…", ShellIcons.Zap, "QuickSelect", null);
        add("Edit", "Select Command Output", ShellIcons.Output, "SelectCommandOutput", null);
        add("Edit", "Copy Command Output", ShellIcons.Output, "CopyCommandOutput", null);
        add("Edit", "Open Command Output in Editor", Icons.Edit, "OpenCommandOutputInEditor", null);
        add("Agents", "Send Command to Agent…", Icons.Send, "SendCommandToAgent", null);
        add("Search", "Search in Command…", Icons.Search, "SearchInCommand", null);
        add("View", "Scroll to Previous Prompt", Icons.ArrowUp, "ScrollToPrompt(-1)", null);
        add("View", "Scroll to Next Prompt", Icons.ArrowDown, "ScrollToPrompt(1)", null);
    }
}
