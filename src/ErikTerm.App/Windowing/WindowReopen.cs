using ErikTerm.App.Panes;
using ErikTerm.App.Session;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.Windowing;

/// <summary>A pane that was closed: its saved form, the tab it was in and its place in that tab's split.</summary>
internal sealed record ClosedPane(SessionPane Saved, Tab Tab, LayoutTree<Pane>.Slot? Slot, string Label);

/// <summary>A tab that was closed: its saved form and where it was in the bar.</summary>
internal sealed record ClosedTab(SessionTab Saved, int Index, string Label);

/// <summary>
/// Reopen Closed Pane (ReopenClosedPane): the pane or tab you closed last comes back where it was, as session restore
/// would rebuild it: the same profile and folder (or container, or restore_programs program), with the text it showed
/// above a fresh prompt. The program that ran is gone; for a coding agent the resume pill offers its session. Only
/// closes you asked for are remembered (Close Pane, Close Tab, a tab's ×): a pane whose program exited, a teammate,
/// a command pane (`erikterm cli run`) and erikterm's own tool splits are not. The list lives in memory, per window, and is never saved.
/// </summary>
internal sealed class WindowReopen(IWindowHost window, TabList<Tab> tabs, TabBarController tabCtl, WindowSession session)
{
    /// <summary>Lines of a closed pane's text that are kept and shown again (the default scrollback's size).</summary>
    public const int ScrollbackLines = 10_000;

    private readonly ClosedItems<object> _closed = new();

    /// <summary>What <see cref="Reopen"/> would bring back, for the palette: "pane: zsh in ~/src/shop"; null when there is nothing.</summary>
    public string? Next => _closed.Latest switch
    {
        ClosedPane pane => $"pane: {pane.Label}",
        ClosedTab tab => $"tab: {tab.Label}",
        _ => null,
    };

    /// <summary>Hook from Close Pane, just before the pane closes.</summary>
    public void RememberPane(Pane pane)
    {
        var layout = window.Layout;
        if (!IsReopened(pane) || !layout.Contains(pane) || tabs.Active is not { } tab) return;
        if (layout.Count == 1) // the tab goes with its last pane
        {
            RememberTab(tab);
            return;
        }
        _closed.Remember(new ClosedPane(session.CapturePane(pane, ScrollbackLines), tab, layout.SlotOf(pane), Label(pane)));
    }

    /// <summary>Hook from Close Tab, just before the tab closes. A window's last tab isn't kept: the window goes with it.</summary>
    public void RememberTab(Tab tab)
    {
        if (tabs.Count <= 1 || tabs.IndexOf(tab) < 0) return;
        var layout = ReferenceEquals(tab, tabs.Active) ? window.Layout : tab.Layout;
        if (!layout.LeafList.Exists(IsReopened)) return;
        var focused = ReferenceEquals(tab, tabs.Active) ? window.Focused : tab.Focused;
        _closed.Remember(new ClosedTab(session.CaptureTab(tab, ScrollbackLines), tabs.IndexOf(tab), tab.CustomTitle ?? Label(focused)));
    }

    /// <summary>A pane that a shell in its folder can stand in for: not a teammate, a command pane or one of erikterm's own tool splits.</summary>
    private static bool IsReopened(Pane pane) => pane.Teammate is null && pane.Run is not { Pinned: false } && pane.Automations is null && !pane.CloseOnExit;

    /// <summary>"zsh in ~/src/shop": the program in front and the pane's folder.</summary>
    private static string Label(Pane pane)
    {
        string program = pane.Label is { Length: > 0 } label ? label : "pane";
        return pane.ReportedDirectory is { Length: > 0 } cwd
            ? $"{program} in {ClosedLabel.Folder(cwd, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))}"
            : program;
    }

    /// <summary>The ReopenClosedPane action: the latest close comes back; a toast when there is none.</summary>
    public void Reopen()
    {
        switch (_closed.Take())
        {
            case ClosedPane pane: ReopenPane(pane); break;
            case ClosedTab tab: ReopenTab(tab); break;
            default: window.Toast(ToastKind.Info, "Nothing to reopen", "A pane or tab you close in this window can be reopened"); break;
        }
    }

    private void ReopenPane(ClosedPane closed)
    {
        int index = tabs.IndexOf(closed.Tab);
        if (index < 0) // its tab closed since: a tab of its own
        {
            ReopenTab(new ClosedTab(new SessionTab { Layout = new SessionNode { Pane = closed.Saved } }, -1, closed.Label));
            return;
        }
        tabCtl.ActivateTabIndex(index);
        Pane pane;
        try
        {
            // At the focused pane's size for now: the layout gives it its own, and the replayed text reflows.
            pane = session.SpawnSavedPane(closed.Saved, window.Focused.Target, Replay(closed.Saved));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            _closed.Remember(closed);
            window.Toast(ToastKind.Error, "Couldn't reopen the pane", ex.Message);
            return;
        }
        window.PutPaneBack(pane, closed.Slot);
    }

    private static Action<Terminal>? Replay(SessionPane saved) =>
        WindowSession.ScrollbackReplay(saved.Scrollback, ScrollbackLines, SessionScrollback.ReopenedSeparator);

    private void ReopenTab(ClosedTab closed)
    {
        tabCtl.SyncActive();
        var from = tabs.Active!;
        int fromIndex = tabs.ActiveIndex;
        var tab = new Tab { CustomTitle = closed.Saved.Title is { Length: > 0 } title ? title : null };
        if (TabColors.TryNormalize(closed.Saved.Color, out var color)) tab.Color = color;
        int index = tabs.Insert(closed.Index, tab); // before sizing the panes: the bar may appear and take room
        var spawned = new List<Pane>();
        try
        {
            session.SpawnTabPanes(tab, closed.Saved, window.ContentBounds(), ScrollbackLines, spawned);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            foreach (var p in spawned) p.Dispose();
            tabs.Remove(tab);
            tabs.Activate(from);
            _closed.Remember(closed);
            window.Toast(ToastKind.Error, "Couldn't reopen the tab", ex.Message);
            return;
        }
        tabCtl.SwitchTo(from, tab, index > fromIndex ? +1 : -1);
    }
}

/// <summary>Texts of Reopen Closed Pane.</summary>
internal static class ClosedLabel
{
    /// <summary><paramref name="cwd"/> with the home folder as ~.</summary>
    public static string Folder(string cwd, string home)
    {
        if (home.Length == 0 || !cwd.StartsWith(home, StringComparison.Ordinal)) return cwd;
        if (cwd.Length == home.Length) return "~";
        return cwd[home.Length] == '/' ? "~" + cwd[home.Length..] : cwd;
    }
}
