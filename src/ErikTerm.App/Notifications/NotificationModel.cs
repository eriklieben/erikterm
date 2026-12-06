using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Notifications;

/// <summary>
/// Whether erikterm may raise notifications on the desktop (notify-send). <c>Ask</c>: not yet decided — the first
/// notification that would go out shows a warning bar in the window instead.
/// </summary>
internal enum OsNotificationMode { Ask, On, Off }

/// <summary>How much a notification wants the user. Waiting items (input / permission) never auto-hide.</summary>
internal enum NotificationPriority { Low, Normal, Waiting }

internal enum NotificationSource { Program, Agent }

/// <summary>What happened to a posted notification (flags).</summary>
[Flags]
internal enum NotificationRoutes
{
    None = 0,
    /// <summary>Recorded in the history (the Notifications panel, the bar's unread count).</summary>
    History = 1,
    /// <summary>Shown in the in-window notification bar.</summary>
    Bar = 2,
    /// <summary>Sent to the desktop (notify-send).</summary>
    Os = 4,
    /// <summary>The caller should show a toast (only when the notification bar is turned off).</summary>
    Toast = 8,
    /// <summary>Would have gone to the desktop, but the mode is still "ask": the warning bar asks first.</summary>
    Ask = 16,
}

/// <summary>A notification as a window posts it; the center cleans every text before keeping it.</summary>
/// <param name="App">Who sent it ("Claude", the pane's program); shown in the "wants to send notifications" warning.</param>
/// <param name="WindowId">The window the pane is in when it is posted (panes move between windows; jumps go by pane id).</param>
/// <param name="TabLabel">"Tab 2" when its window has several tabs, else "".</param>
/// <param name="Place">The pane's directory (or label).</param>
/// <param name="Sender">Who posted it and where its pane sat, for the panel's grouping; default: worked out from App and Title.</param>
internal readonly record struct NotificationRequest(
    int PaneId, NotificationSource Source, NotificationPriority Priority, string App, string Title, string Body,
    uint WindowId = 0, string TabLabel = "", string Place = "", AgentState AgentState = AgentState.None,
    NotificationSender Sender = default);

/// <summary>
/// Who posted a notification and where its pane was then: the Notifications panel groups by it and still places it
/// after the pane has closed.
/// </summary>
/// <param name="Who">The agent's own name ("Claude", a teammate's "profiles-coverage"), or the program's.</param>
/// <param name="Status">What happened, without the name: "finished", "waiting for permission"; a program's title.</param>
/// <param name="Subagent">An agent-team teammate (Pane.Teammate), not a lead or a lone agent.</param>
/// <param name="LeadPaneId">The teammate's lead pane; 0 when it has none (or isn't a teammate).</param>
/// <param name="TabNumber">The pane's tab in its window, from 1; 0 when not known.</param>
/// <param name="PaneNumber">The pane in its tab, from 1; 0 when not known.</param>
internal readonly record struct NotificationSender(
    string Who = "", string Status = "", bool Subagent = false, int LeadPaneId = 0, int TabNumber = 0, int PaneNumber = 0);

/// <summary>Where the user is when a notification is posted.</summary>
/// <param name="PaneSeen">The pane is the focused pane of the focused window: nothing is shown at all.</param>
internal readonly record struct NotificationContext(bool PaneSeen, bool WindowFocused, long Now);

/// <summary>One entry of the history. Texts are plain, cleaned, capped strings (never markup).</summary>
internal sealed class NotificationItem
{
    public long Id;
    public int PaneId;
    public uint WindowId;
    public NotificationSource Source;
    public NotificationPriority Priority;
    public AgentState AgentState;
    public string App = "", Title = "", Body = "", TabLabel = "", Place = "";
    /// <summary>When it was (last) posted; identical repeats bump it and <see cref="Count"/>.</summary>
    public long At;
    public int Count = 1;
    public bool Read;
    /// <summary>A waiting item whose agent stopped waiting (answered, or the pane is gone): it may auto-hide now.</summary>
    public bool Resolved;
    public bool SentToDesktop;
    /// <summary>Who posted it, where its pane was (cleaned); see <see cref="NotificationSender"/>.</summary>
    public string Who = "", Status = "";
    public bool Subagent;
    public int LeadPaneId, TabNumber, PaneNumber;

    /// <summary>An agent's notification (a lead's or a teammate's).</summary>
    public bool IsAgent => Source == NotificationSource.Agent;

    /// <summary>The name the panel shows: the agent's or program's own, else the app, else "erikterm".</summary>
    public string Sender
    {
        get
        {
            if (Who.Length > 0) return Who;
            return App.Length > 0 ? App : "erikterm";
        }
    }

    /// <summary>What happened, without the sender's name: the panel's state word; the title when nothing said it.</summary>
    public string What => Status.Length > 0 ? Status : Title;

    /// <summary>Waiting for the user and not answered yet: stays in the bar until read or dismissed.</summary>
    public bool Sticky => Priority == NotificationPriority.Waiting && !Resolved;

    /// <summary>"Window 3 · Tab 2 · ~/src" as seen from window <paramref name="viewer"/> (its own window isn't named).</summary>
    public string Where(uint viewer)
    {
        string w = WindowId != 0 && WindowId != viewer ? $"Window {WindowId}" : "";
        return NotificationText.Join(NotificationText.Join(w, TabLabel), Place);
    }
}

/// <summary>Sends a notification to the desktop. Host/ProcessNotifications.cs runs notify-send; tests record calls.</summary>
internal interface IDesktopNotifier
{
    /// <summary>Whether anything can be sent at all (notify-send on PATH): without it, erikterm never asks.</summary>
    bool Available { get; }

    /// <summary><paramref name="title"/> is plain text; <paramref name="markupBody"/> is already markup-escaped.</summary>
    void Send(int paneId, string title, string markupBody, bool urgent);
}
