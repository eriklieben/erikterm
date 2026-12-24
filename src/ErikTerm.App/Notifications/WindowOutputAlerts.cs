using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Notifications;

/// <summary>What <see cref="WindowOutputAlerts"/> needs from its window: TermWindow implements it, tests use a fake.</summary>
internal interface IOutputAlertWindow
{
    /// <summary>The process's rules and pause switch (App.cs), in step with the current config.</summary>
    OutputAlertSet OutputAlerts { get; }
    /// <summary>The window's tabs, with the active tab's live layout written back.</summary>
    IReadOnlyList<Tab> AlertTabs { get; }
    /// <summary>The pane is the focused pane of the open tab and the window has focus: you are looking at it.</summary>
    bool IsPaneSeen(Tab tab, Pane pane);
    /// <summary>The focused pane of the open tab.</summary>
    Pane FocusedPane { get; }
    /// <summary>Into the notifications (bar, history, desktop) like a finished command, with Jump to the pane.</summary>
    void DeliverAlert(int tabIndex, Pane pane, string title, string body, bool seen, long now);
    /// <summary>The pane flashes like a bell, and an unfocused window asks for attention.</summary>
    void RingAlertBell(Pane pane, long now);
    /// <summary>bell_attention: a bell (BEL) you can't see marks its tab, and makes an unfocused window ask for attention.</summary>
    bool BellAttention { get; }
    /// <summary>The tab is the open one and the window has focus: a bell in it flashes in front of you.</summary>
    bool IsTabSeen(Tab tab);
    /// <summary>An unfocused window asks for attention (the taskbar, the dock); nothing while it has focus.</summary>
    void AskForAttention();
    void Toast(ToastKind kind, string title, string? detail = null);
    void OpenPalette(List<Command> commands, CommandPalette.Options options);
    void Redraw();
}

/// <summary>
/// Output alerts, window half ([[alert]] in the config; docs/guide/notifications.md): each tick, the lines the panes'
/// reader threads found (<see cref="OutputAlertMatcher"/>) are acted on — a notification with Jump, a colored dot on
/// the pane's tab (<see cref="Pane.AlertMark"/>, until you look at the pane), or a bell. when = "unfocused" (the
/// default) leaves out the pane you're looking at. The palette pauses and resumes them for the running erikterm,
/// and "Alert When This Pane Prints…" adds a rule for the focused pane that fires once.
/// A program's own bell (BEL) asks for attention here too (bell_attention): a bell on its tab until you open the tab,
/// and an unfocused window asks for attention, as a rule's bell does. An agent's bell is the agents' (WindowAgents.cs).
/// </summary>
internal sealed class WindowOutputAlerts(IOutputAlertWindow window)
{
    /// <summary>action = "tab" without a color.</summary>
    public const string DefaultMarkColor = "red";

    /// <summary>Hook from Tick: act on what the panes printed, and clear the mark of the pane you're looking at.</summary>
    public void Tick(long now)
    {
        var tabs = window.AlertTabs;
        for (int t = 0; t < tabs.Count; t++)
        {
            var tab = tabs[t];
            if (tab.Layout is null) continue;
            string? mark = TickPanes(t, tab, now);
            bool bell = TickBells(tab);
            if (mark == tab.AlertMark && bell == tab.BellMark) continue; // the tab's dot: its first marked pane's color (panes move between tabs)
            tab.AlertMark = mark;
            tab.BellMark = bell;
            window.Redraw();
        }
    }

    /// <summary>
    /// The bells the tab's panes rang since the last tick. One you couldn't see (another tab, or a window without focus)
    /// marks its pane and makes the window ask for attention; opening the tab clears the marks. Returns the tab's mark.
    /// </summary>
    private bool TickBells(Tab tab)
    {
        var panes = tab.Layout.LeafList;
        bool seen = window.IsTabSeen(tab), attention = window.BellAttention, mark = false;
        for (int p = 0; p < panes.Count; p++)
        {
            var pane = panes[p];
            int bells = pane.Term.BellCount;
            bool rang = bells != pane.AttentionBellCount;
            pane.AttentionBellCount = bells;
            if (seen || !attention) pane.BellMark = false;
            else if (rang && pane.Agent.Definition is null) // an agent's bell means it waits: its dot and agent_urgency say so
            {
                pane.BellMark = true;
                window.AskForAttention();
            }
            mark |= pane.BellMark;
        }
        return mark;
    }

    /// <summary>Fires the tab's panes' matched lines; returns the tab's mark, its first marked pane's color.</summary>
    private string? TickPanes(int t, Tab tab, long now)
    {
        var panes = tab.Layout.LeafList;
        string? mark = null;
        for (int p = 0; p < panes.Count; p++)
        {
            var pane = panes[p];
            bool seen = window.IsPaneSeen(tab, pane);
            if (seen) pane.AlertMark = null; // looked at
            if (pane.Alerts is { } alerts)
                while (alerts.Hits.TryDequeue(out var hit)) Fire(t, pane, hit, seen, now);
            mark ??= pane.AlertMark;
        }
        return mark;
    }

    /// <summary>One matched line.</summary>
    private void Fire(int tabIndex, Pane pane, in AlertHit hit, bool seen, long now)
    {
        var rule = hit.Rule;
        if (window.OutputAlerts.Paused) return; // matched just before the pause
        if (seen && rule.When == AlertWhen.Unfocused && !hit.Once) return;
        switch (rule.Action)
        {
            case AlertAction.Notify when hit.Once && seen:
                window.Toast(ToastKind.Info, $"Printed: {rule.Name}", hit.Line); // you're looking at it: a toast is enough
                return;
            case AlertAction.Notify when seen:
                window.Toast(ToastKind.Info, rule.Name, hit.Line); // when = "always": the notifications skip the pane you're on
                return;
            case AlertAction.Notify:
                window.DeliverAlert(tabIndex, pane, hit.Once ? $"Printed: {rule.Name}" : rule.Name, hit.Line, seen, now);
                return;
            case AlertAction.Tab:
                if (!seen) pane.AlertMark = rule.Color ?? DefaultMarkColor; // nothing to mark on the pane you're looking at
                return;
            default:
                window.RingAlertBell(pane, now);
                return;
        }
    }

    // ---- Palette and actions ----------------------------------------------------------------------

    /// <summary>Hook from the notification actions: ToggleOutputAlerts, AlertOnPaneOutput; false for others.</summary>
    public bool Execute(string name)
    {
        switch (name)
        {
            case "ToggleOutputAlerts": TogglePaused(); return true;
            case "AlertOnPaneOutput": AskForText(); return true;
            default: return false;
        }
    }

    private void TogglePaused()
    {
        var set = window.OutputAlerts;
        set.Paused = !set.Paused;
        if (set.Paused) window.Toast(ToastKind.Info, "Output alerts paused", "Resume them in the palette: Resume Output Alerts");
        else window.Toast(ToastKind.Success, "Output alerts on again");
    }

    private void AskForText()
    {
        var pane = window.FocusedPane;
        window.OpenPalette([], new CommandPalette.Options
        {
            Placeholder = "Alert when this pane prints…",
            Prompt = (text, _) => AddOnce(pane, text),
            PromptHint = "Enter: a notification the first time a line containing this text is printed (any case)",
        });
    }

    /// <summary>The pane's temporary rule: <paramref name="text"/> literally, any case; it replaces an earlier one.</summary>
    public bool AddOnce(Pane pane, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return false;
        if (text.Length > OutputAlerts.MaxPatternLength || text.Any(char.IsControl))
        {
            window.Toast(ToastKind.Error, "That text can't be watched for", $"At most {OutputAlerts.MaxPatternLength} characters, without control characters");
            return false;
        }
        if (pane.Alerts is not { } alerts) return false;
        alerts.Once = OutputAlerts.Literal(text, window.OutputAlerts.MatchTimeout);
        window.Toast(ToastKind.Success, $"Watching this pane for \"{text}\"",
            window.OutputAlerts.Paused ? "Output alerts are paused: resume them to be told" : "You'll be notified once");
        return true;
    }

    /// <summary>Palette entries (hook from BuildCommands).</summary>
    public void AddCommands(List<Command> list, Func<ActionSpec, string[]> shortcutFor)
    {
        var set = window.OutputAlerts;
        void Add(string title, int icon, string action, Func<bool>? enabled = null)
        {
            if (!ActionSpec.TryParse(action, out var spec, out _)) return;
            list.Add(new Command { Id = action, Category = "Notifications", Title = title, Icon = icon, Action = spec, IsEnabled = enabled, Shortcut = shortcutFor(spec) });
        }
        bool any = set.Rules.Count > 0;
        if (set.Paused) Add("Resume Output Alerts", Icons.Bell, "ToggleOutputAlerts");
        else if (any) Add($"Pause Output Alerts  ({set.Rules.Count} {(set.Rules.Count == 1 ? "rule" : "rules")})", Icons.BellOff, "ToggleOutputAlerts");
        string? watching = window.FocusedPane.Alerts?.Once?.Name;
        Add(watching is null ? "Alert When This Pane Prints…" : $"Alert When This Pane Prints…  (now \"{watching}\")", Icons.Bell, "AlertOnPaneOutput");
    }
}
