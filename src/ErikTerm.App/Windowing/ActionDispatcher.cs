using ErikTerm.App.Panes;
using ErikTerm.App.Tabs;
using ErikTerm.App.Ui;
using ErikTerm.App.Vim;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Windowing;

/// <summary>
/// Runs an action (a key binding, the palette, a menu, vim mode): a thin switch per group that hands each action to
/// the class that does it. <c>key</c>/<c>mod</c> are the triggering key, for the actions that pass it through.
/// </summary>
#pragma warning disable S107 // TermWindow's wiring: each part takes the peers it calls, so its dependencies stay visible; a bundle of them would only hide that
internal sealed class ActionDispatcher(
    IWindowHost window, PaneActions panes, TabBarController tabs, TabList<Tab> tabList, WindowSearch search, CloseConfirmFlow closeConfirm,
    ExitHoldFlow exitHold, WindowBroadcast broadcast, Recording.WindowRecording recording, WindowThemes themes, AboutPanel about, CommandCatalog commands,
    WindowTabSwitcher<Tab> tabSwitcher, WindowTabColors<Tab> tabColors, WindowVim<Pane> vim, ContextMenu menu, CommandPalette palette)
#pragma warning restore S107
{
    private static long Now => Environment.TickCount64;

    public static int ParseInt(string s, int fallback) => int.TryParse(s.Trim(), out int v) ? v : fallback;

    /// <summary>Runs an action. <paramref name="key"/>/<paramref name="mod"/> are the triggering key, for pass-through.</summary>
    public void Execute(ActionSpec action, uint key = 0, ushort mod = 0)
    {
        long now = Now;
        string arg = action.Arg ?? "";
        string firstArg = arg.Split(',')[0].Trim().Trim('\'', '"');
        if (!RunPaneAction(action.Name, arg, firstArg, key, mod, now) && !RunViewAction(action, arg, firstArg, key, mod)
            && !RunTabAction(action.Name, firstArg, mod, now))
            RunFeatureAction(action.Name, arg, firstArg);
        window.Redraw();
    }

    /// <summary>The palette, menus, splits and the focused pane.</summary>
    private bool RunPaneAction(string name, string arg, string firstArg, uint key, ushort mod, long now)
    {
        switch (name)
        {
            case "ActivateCommandPalette":
                menu.Close(now);
                palette.Open(commands.BuildCommands(), window.Theme, now);
                break;
            case "ShowContextMenu":
                var t = window.Focused.Target;
                commands.OpenContextMenu(t.X + t.W / 2f, t.Y + t.H / 3f, now);
                break;
            case "OpenSettings": commands.OpenSettings(); break;
            case "SplitHorizontal": window.Split(SplitAxis.Horizontal); break;
            case "SplitVertical": window.Split(SplitAxis.Vertical); break;
            case "CloseCurrentPane": closeConfirm.RequestClosePane(window.Focused); break; // Windowing/CloseConfirmFlow.cs
            case "ReopenClosedPane": window.Reopen.Reopen(); break; // the pane or tab closed last (Windowing/WindowReopen.cs)
            case "TogglePaneZoomState": panes.ToggleZoom(); break;
            case "PaneSelect": panes.OpenPaneSelect(now); break;
            case "ActivatePaneDirection": panes.ActivateDirection(PaneActions.ParseDirection(firstArg), key, mod); break;
            case "AdjustPaneSize": panes.AdjustSize(PaneActions.ParseDirection(firstArg), PaneActions.AdjustAmount(arg), key, mod); break;
            case "CopyTo": window.Copy(toClipboard: firstArg != "PrimarySelection", toPrimary: firstArg != "Clipboard"); break;
            case "PasteFrom": panes.PasteFrom(firstArg); break;
            case "ClearScrollback": panes.ClearScrollback(); break;
            case "ScrollByPage": panes.ScrollByPage(firstArg, now); break;
            case "ScrollToTop": panes.ScrollToTop(now); break;
            case "ScrollToBottom": panes.ScrollToBottom(now); break;
            case "RestartPane": exitHold.RequestRestartPane(window.Focused); break; // Windowing/ExitHoldFlow.cs
            case "ToggleBroadcastInput": broadcast.Toggle(firstArg); break; // Windowing/WindowBroadcast.cs
            case "ToggleRecording": recording.Toggle(); break; // Recording/WindowRecording.cs
            case "PlayRecording":
                menu.Close(now);
                recording.OpenPicker((list, options) => palette.Open(list, window.Theme, now, options));
                break;
            default: return false;
        }
        return true;
    }

    /// <summary>The window, fonts, input and the modes that take over a pane.</summary>
    private bool RunViewAction(ActionSpec action, string arg, string firstArg, uint key, ushort mod)
    {
        switch (action.Name)
        {
            case "ReloadConfiguration": window.ReloadConfiguration(); break;
            case "RestartKeepShells": window.RestartKeepShells(); break; // Upgrade/UpgradeRestart.cs
            case "IncreaseFontSize" or "DecreaseFontSize" or "ResetFontSize": panes.ZoomFont(action.Name); break;
            case "SpawnWindow": window.SpawnWindow(); break;
            case "ShowAbout": about.Show(); break; // Windowing/AboutPanel.cs
            case "ToggleFullScreen": panes.ToggleFullScreen(); break;
            case "ToggleTransparency": panes.ToggleTransparency(); break;
            case "SendAgentNewline": window.SendAgentNewline(key, mod); break; // Agents/WindowAgents.cs
            case "SendString":
                string sendString = System.Text.RegularExpressions.Regex.Unescape(arg);
                window.SendInput(window.Focused, sendString);
                broadcast.Text(sendString); // Windowing/WindowBroadcast.cs
                break;
            case "QuickSelect" or "ScrollToPrompt" or "SelectCommandOutput" or "CopyCommandOutput" or "OpenCommandOutputInEditor" or "SendCommandToAgent":
                window.ExecuteShellAction(action, key, mod); // WindowFeatures/WindowLinks.cs
                break;
            case "ActivateCopyMode" or "VimMode" or "SwapPane" or "RotatePanes" or "EqualizePanes" or "MovePaneToNewTab" or "MovePaneToEdge" or "PaneLayout":
                vim.ExecuteAction(action.Name, firstArg, PaneActions.ParseDirection(firstArg)); // Vim/WindowVim.cs
                break;
            case "Search" or "SearchInCommand" or "SearchAllPanes": search.Execute(action.Name, firstArg); break;
            case "BrowseThemes": themes.OpenBrowser(); break; // Windowing/WindowThemes.cs
            default: return false;
        }
        return true;
    }

    /// <summary>Tabs and moving them between windows.</summary>
    private bool RunTabAction(string name, string firstArg, ushort mod, long now)
    {
        switch (name)
        {
            case "TabSwitcher": tabSwitcher.RunAction(firstArg, mod, now); break; // Tabs/WindowTabSwitcher.cs
            case "ShowTabSwitcher": tabSwitcher.OpenSticky(now); break;
            case "SpawnTab": tabs.SpawnTab(); break;
            case "CloseCurrentTab":
                if (window.Temporary.Root is not null) window.Temporary.Leave();
                else if (tabList.Active is { } tab) closeConfirm.RequestCloseTab(tab);
                break;
            case "ToggleTemporaryTab": window.Temporary.Toggle(); break; // Teammates/TemporaryTab.cs
            case "KeepTemporaryTab": tabs.KeepTemporary(); break;
            case "SetTabColor": // Tabs/WindowTabColors.cs
                if (tabList.Active is { } colored) tabColors.Set(colored, firstArg);
                break;
            case "ActivateTab": tabs.ActivateTabIndex(tabList.Resolve(ParseInt(firstArg, 0))); break;
            case "ActivateTabRelative": tabs.ActivateTabRelative(ParseInt(firstArg, 1)); break;
            case "MoveTabRelative": tabList.MoveRelative(ParseInt(firstArg, 1)); break;
            case "MoveTab":
                int to = ParseInt(firstArg, 0);
                tabList.Move(tabList.ActiveIndex, to < 0 ? tabList.Count + to : to);
                break;
            case "MoveTabToNewWindow": // App.TearOff.cs
                if (tabList.Active is { } lone) window.MoveTabToNewWindow(lone);
                break;
            case "MoveTabToWindow":
                if (tabList.Active is { } moving) window.MoveTabToWindow(moving, ParseInt(firstArg, 0));
                break;
            default: return false;
        }
        return true;
    }

    /// <summary>Agents, worktrees, review, teammates, notifications, snippets and layouts (the git and integrations side of the window).</summary>
    private void RunFeatureAction(string name, string arg, string firstArg)
    {
        switch (name)
        {
            case "NewTabWithProfile" or "SplitHorizontalWithProfile" or "SplitVerticalWithProfile" or "SwitchPaneProfile":
                window.RunProfileAction(name, arg.Trim('\'', '"').Trim()); // a profile name may hold a comma (WindowFeatures/WindowProfiles.cs)
                break;
            case "AgentsOverview" or "AgentUsage" or "AgentUsageSettings" or "AgentSessions" or "SendToAgent" or "ToggleAgentStatus" or "ToggleAgentStatusShown" or "SetUpAgentStatusLines" or "SetUpAgentSkills" or "RemoveAgentSkills": window.RunAgentAction(name); break; // Agents/WindowAgents.cs
            case "NewAgentWorktree" or "ShowWorktrees" or "FinishWorktree" or "CleanUpWorktrees" or "Inbox" or "GitHubInbox" or "RunningServers": window.RunWorktreeAction(name); break; // Worktrees/WindowWorktrees.cs, WindowFeatures/WindowInbox.cs, WindowServers.cs
            case "CompareWithMain": window.OpenReview(firstArg == "Pick"); break; // WindowFeatures/WindowReview.cs
            case "ToggleAgentPane": window.RunTeammateToggle(firstArg); break; // Teammates/WindowTeammates.cs
            case "ToggleRunPane": window.ToggleRunPane(); break; // Teammates/RunPills.cs
            case "ToggleTodoPane": window.ToggleTodoPane(); break;
            case "CloseTodoPane": window.CloseTodoPane(); break;
            case "ShowTeammates": window.RunTeammateToggle(Teammates.WindowTeammates<Panes.Pane>.ListArg); break;
            case "NotificationsPanel" or "ClearNotifications" or "ToggleDesktopNotifications" or "ToggleOutputAlerts" or "AlertOnPaneOutput":
                window.RunNotificationsAction(name); // Notifications/WindowNotifications.cs, WindowOutputAlerts.cs
                break;
            case "SendSnippet": window.SendSnippetNamed(firstArg); break; // WindowFeatures/WindowSnippets.cs
            case "SaveLayout" or "OpenLayout" or "DeleteLayout": window.RunLayoutAction(name, firstArg); break; // WindowFeatures/WindowLayouts.cs
        }
    }
}
