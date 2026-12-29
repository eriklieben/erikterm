using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Teammates;
using ErikTerm.Core;

namespace ErikTerm.App.WindowFeatures;

/// <summary>
/// The CLI's to-do command: a list of steps in a pane next to the caller's, drawn by erikterm (<see cref="TodoView"/>). A
/// caller has one, which each new list changes; `--close` closes it. It is a <see cref="RunPane"/> in what it isn't:
/// not saved, not dimmed, closed with its caller, and it can be hidden as a pill. When the user closed a list, it stays
/// closed until the caller comes with another one (another title).
/// </summary>
internal sealed class WindowTodos(IFeatureWindow window, IPaneLauncher launcher, IpcTargets targets, RunPills<Pane> pills, Lock gate)
{
    /// <summary>The pane's program, a hidden CLI command: it only waits for its terminal to go away.</summary>
    public const string PaneCommand = "todo-pane";
    public const string Command = "todo";

    /// <summary>The pane's share of the room on the right.</summary>
    private const int DefaultPercent = 40;

    private static long Now => Environment.TickCount64;

    /// <param name="split">WindowIpc.SplitPane, which makes the pane.</param>
    public IpcResponse Todo(IpcRequest r, Func<IpcRequest, RunPane, IpcResponse> split)
    {
        var (tab, target) = targets.Target(r);
        var (owner, ownerPane, shown) = Of(r, target);
        if (r.Close) return Close(shown, ownerPane);
        if (r.Remove is { } item) return Remove(shown, ownerPane, item.Trim());

        var list = TodoList.Parse(r.Text ?? "", out string? problem) ?? throw new IpcException(problem!);
        if (shown is var (_, pane))
        {
            if (pane.Run!.Todo!.Show(list, Now, window.Theme.AnimationMs, DateTime.Now)) Write(pane, pane.Run.Todo.List);
            return new IpcResponse { Ok = true, PaneId = pane.Id, Output = Reviewed(pane.Run.Todo) };
        }
        if (ownerPane?.TodoDismissed == list.Title)
            return new IpcResponse { Ok = true, Output = $"The user closed the list \"{list.Title}\", so it isn't shown.\n" };
        return Open(r, tab, target, new RunPane { Caller = owner, Todo = new TodoView(list, DateTime.Now) }, ownerPane, split);
    }

    /// <summary>The caller's pane, by its process (one outside erikterm names it), and the to-do pane it has.</summary>
    private (int Owner, Pane? Pane, (Tab Tab, Pane Pane)? Shown) Of(IpcRequest r, Pane target)
    {
        int owner = r.FromPaneId ?? target.Id;
        return (owner, Find(p => p.Id == owner)?.Pane, Find(p => p.Run is { Todo: not null } run && run.Caller == owner && !p.Exited));
    }

    /// <summary>`erikterm cli ask`: its page goes on the caller's list, which opens for it, and is ticked off once it is answered.</summary>
    public IpcResponse Ask(IpcRequest r, Func<IpcRequest, RunPane, IpcResponse> split)
    {
        var page = PageOf(r);
        var (tab, target) = targets.Target(r);
        var (owner, ownerPane, shown) = Of(r, target);
        string css = AskTheme.Css(window.Theme);
        if (r.State == Cli.AskCli.ThemeState) return new IpcResponse { Ok = true, Css = css };
        if (shown is var (_, pane))
        {
            var todo = pane.Run!.Todo!;
            if (r.State is null) todo.Add(page, Now, window.Theme.AnimationMs, DateTime.Now);
            else if (r.State == "answered") todo.Answered(page, Now, window.Theme.AnimationMs, DateTime.Now);
            else if (todo.Pages.Remove(page)) todo.Show(todo.Base, Now, window.Theme.AnimationMs, DateTime.Now);
            if (todo.List.Lines.Count == 0) return Close(shown, ownerPane);
            if (todo is { ClosesLater: true, WaitsOn: null } && pane.LayoutAside) return CloseForUser(shown.Value.Tab, pane, todo, css);
            Write(pane, todo.List);
            return new IpcResponse { Ok = true, PaneId = pane.Id, Css = css, CssFollows = true };
        }
        if (r.State is not null) return IpcResponse.Success();
        if (ownerPane?.TodoDismissed == TodoList.Empty.Title)
            return new IpcResponse { Ok = true, Css = css, CssFollows = true, Output = "The user closed the list of reviews, so the page isn't in it: give them the address.\n" };
        var response = Open(r, tab, target, new RunPane { Caller = owner, Todo = new TodoView(TodoList.Empty, DateTime.Now, [page]) }, ownerPane, split);
        (response.Css, response.CssFollows) = (css, true);
        return response;
    }

    private static TodoPage PageOf(IpcRequest r)
    {
        if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp || !url.IsLoopback) throw new IpcException("not a review page of this computer");
        return new TodoPage(CommandLineText.Clean(r.Text ?? "") is { Length: > 0 } title ? title : "Review page", url.AbsoluteUri);
    }

    private IpcResponse Remove((Tab Tab, Pane Pane)? shown, Pane? owner, string item)
    {
        if (shown is not var (_, pane)) return IpcResponse.Success(); // closed: it is gone
        var todo = pane.Run!.Todo!;
        if (!todo.Remove(item, Now, window.Theme.AnimationMs, DateTime.Now)) throw new IpcException($"no item \"{item}\" on the list (give its text as the list shows it)");
        if (!todo.List.Lines.Any(l => l.Kind == TodoLineKind.Step)) return Close(shown, owner);
        Write(pane, todo.List);
        return new IpcResponse { Ok = true, PaneId = pane.Id };
    }

    /// <summary>What the update tells its caller: what the user looked at.</summary>
    private static string? Reviewed(TodoView todo)
    {
        var texts = todo.ReviewedTexts.ToList();
        return texts.Count == 0 ? null : $"Reviewed by the user: {string.Join("; ", texts)}\n";
    }

    private (Tab Tab, Pane Pane)? Find(Predicate<Pane> match)
    {
        foreach (var tab in window.Tabs.Items)
            if (tab.Layout.LeafList.Find(match) is { } pane) return (tab, pane);
        return null;
    }

    private IpcResponse Close((Tab Tab, Pane Pane)? shown, Pane? owner)
    {
        if (owner is not null) owner.TodoDismissed = null; // the program is done with that list
        if (shown is not var (tab, pane)) return IpcResponse.Success();
        pane.Run!.Todo!.ClosedByProgram = true;
        if (targets.IsActive(tab)) launcher.ClosePane(pane);
        else End(pane);
        return IpcResponse.Success();
    }

    /// <summary>The user closed the list while a page waited, and nothing does now. A list of only pages may open for the next one.</summary>
    private IpcResponse CloseForUser(Tab tab, Pane pane, TodoView todo, string css)
    {
        todo.ClosedByProgram = todo.Base.Lines.Count == 0;
        if (targets.IsActive(tab)) launcher.ClosePane(pane);
        else End(pane);
        return new IpcResponse { Ok = true, Css = css };
    }

    /// <summary>The address of a link in a list: a path becomes a file: URL, so it opens as any link to a file does.</summary>
    public static string Target(string link, string? folder)
    {
        if (link.Contains("://", StringComparison.Ordinal) || link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) return link;
        string path = link.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), link[2..]) : link;
        return new Uri(Path.GetFullPath(path, folder is { Length: > 0 } ? folder : Environment.CurrentDirectory)).AbsoluteUri;
    }

    /// <summary>Closes a pane from wherever it is: the next pass of the loop takes it out (TermWindow.ReapExitedPanes).</summary>
    public static void End(Pane pane)
    {
        pane.CloseOnExit = true;
        pane.Pty.Hangup();
        pane.Exited = true;
    }

    private IpcResponse Open(IpcRequest r, Tab tab, Pane target, RunPane run, Pane? owner, Func<IpcRequest, RunPane, IpcResponse> split)
    {
        r.Argv = [Environment.ProcessPath ?? throw new IpcException("erikterm's own program isn't known"), "cli", PaneCommand];
        r.NoFocus = true;
        run.Pill.Parked = owner is { LayoutHidden: true }; // a parked teammate's list stays hidden with it
        r.Direction ??= pills.RoomOf(tab.Layout, target).W / Math.Max(1, window.CellWidth) >= 2 * WindowRuns.MinColumns ? "Right" : "Down";
        r.Percent ??= DefaultPercent;
        var response = split(r, run);
        if (Find(p => p.Id == response.PaneId) is var (_, pane))
        {
            pane.CloseOnExit = true;
            Write(pane, run.Todo!.List);
        }
        if (owner is not null) owner.TodoDismissed = null;
        return response;
    }

    /// <summary>The list as the pane's text, which isn't drawn: for get-text, a screen reader, and the title a tab shows.</summary>
    public void Write(Pane pane, TodoList list)
    {
        string text = $"\e[?25l\e[H\e[2J\e[3J\e]2;{list.Title}\e\\" + list.ToText().Replace("\n", "\r\n", StringComparison.Ordinal);
        lock (gate) pane.Term.Feed(System.Text.Encoding.UTF8.GetBytes(text));
        window.Redraw();
    }
}
