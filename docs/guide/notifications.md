# Notifications

erikterm tells you when something needs you in a tab you aren't looking at: an agent waiting or finished, a long
command ending, a line of output you asked to watch for, or a program's own notification (`OSC 9`, `OSC 777`, `OSC 99`). It shows these in the window first,
and only on your desktop once you allow it.

## Allowing desktop notifications

**Nothing reaches your desktop until you say so.** The first time something would send a desktop notification, a bar
under the tab bar asks instead: *Claude wants to send desktop notifications*, with **Allow**, **Only in erikterm** and
**Settings…**. ✕ decides later, and it asks again after a restart. Your answer is stored in
`~/.local/state/erikterm/preferences.json`; your config file is never edited.

Desktop notifications are only sent while no erikterm window has focus, and never for the pane you're looking at.
They are rate-limited, so a pane that floods is cut off. Clicking one focuses its pane.

```toml
# os_notifications = "on"   # "on" / "off" override your stored answer; "ask" or unset: use it, or ask
```

The config setting wins, then your stored answer, then the question. `agent_notifications = false` also keeps
agents off the desktop (see [Coding agents](coding-agents.md)).

## The notification bar

The bar under the tab bar shows the latest unread notification of the tab you're on: a status dot or bell, the
message, how long ago, **Jump** (goes to the pane, switching tab and window) and ✕. The bar takes room in the layout,
so it never covers anything.

- Other tabs keep their status dot and unread marker, and the bar says **+N in other tabs**. When the bar has nothing
  of its own to show, it shows news from other tabs for `notification_bar_timeout_ms`.
- Most items leave after `notification_bar_timeout_ms`. *Needs permission* and *has a question* stay until you look
  at that pane, answer it or dismiss it.
- A notification belongs to the tab its pane is in now. A teammate's belongs to its lead's tab.

```toml
notification_bar = true              # false: toasts instead
notification_bar_position = "top"    # or "bottom"
notification_bar_scope = "tab"       # "all": notifications of every window, labelled with their window and tab
notification_bar_timeout_ms = 10000  # 0: until dismissed
```

## The history

Click **N unread** or **+N in other tabs**, press `Ctrl+Shift+B` or choose *Notifications…* in the palette to see the
last 100 notifications across windows, grouped by where they came from:

- **Needs you** on top: agents waiting for permission or an answer, each with its place (*this window › Tab 2 ›
  pane 1*).
- **This window**, then **Other windows**, one window at a time. Under a window, each pane gets a line (*Tab 1 ›
  pane 1 · ~/src*) with its notifications below it.
- An agent's row says who it is, *agent* or *subagent*, what happened and its last step: *Claude · agent ·
  finished · Reading how the release workflow is triggered*. A teammate of an agent team is a *subagent* and sits
  under its lead (└), also when the lead has no news of its own. A command or another program shows its own name.
- A pane or window that has closed is dimmed and marked *pane closed*: Enter can't jump there. Its rows keep the
  place they had.
- A dot marks what you haven't seen; *×3* means the same thing came three times.

| Key | |
|---|---|
| `Enter` | jump to the pane |
| `Del` | dismiss one |
| `Shift+Del` | clear what is listed (also *Clear all*) |
| `W` | this window only, or all windows again |
| `T` | this tab only, or all windows again (also the **All windows / This window / This tab** control) |
| `←` / `→` | fold or unfold the selected row's window (`Enter` or a click on a folded window opens it) |
| `V` | switch between the grouped list and the detail view (also the header's view button) |

The **detail view** keeps a short list on the left. On the right is the selected notification: its text, then its
window drawn small: the tabs, with its tab marked, and that tab's panes showing what is on their screens now, its pane
with an accent border. When that would make its pane too small to read (several splits, a narrow panel), the panes
move to the left and its pane is shown again on the right at a readable size, its last lines in view; a tab's only pane
is just shown large. A teammate parked as a pill marks its lead's pane, where the pill is, and its own screen is the
large one. The screens are read again every second while the panel is open. Then **Jump** / **Dismiss**.

```toml
notifications_view = "grouped"   # or "detail": the view the panel opens in
```

`V` switches for the rest of the session; erikterm opens the panel that way until it restarts or the setting changes.

Focusing a pane marks its notifications read, and closing the history marks what it showed read.

## Long-running commands

With [shell integration](shell-integration.md), a command that ran at least `notify_command_duration` seconds and
finishes in a pane you aren't looking at is announced: *✓ cargo build finished in 1m 12s* or *✗ make exited 2 after
15s*. It shows on the bar, in the history and, when allowed, on the desktop.

```toml
notify_command_duration = 10   # seconds; 0 turns it off
```

## The bell

A program rings the bell (`BEL`) to say "look here": the end of a long script, a chat client, a remote shell. In the
tab you are looking at, the pane flashes (`visual_bell`). A bell you can't see asks for attention instead:

- in a tab that isn't showing, a bell appears on that tab and stays until you open it;
- in a window without focus, the window asks for attention in the taskbar or dock, and its tab gets the bell too.

```toml
bell_attention = true    # false: a bell only flashes the pane
```

A coding agent's bell means it waits for you: its tab dot, `agent_urgency` and `agent_notifications` cover that. To be
told about a line of output instead of a bell, use an alert:

## Alerts on output

Tell erikterm what to watch for in the output of panes you aren't looking at, such as a watch-mode build failing or a
test runner reporting failures. Each `[[alert]]` is a rule: a .NET regular expression matched against every line a
pane prints, and what to do when it matches.

```toml
[[alert]]
match = "(?i)\\b(error|failed)\\b"   # matched against each printed line
action = "notify"                     # "notify", "tab" or "bell"
when = "unfocused"                    # "unfocused" (the default) or "always"
name = "Build failed"                 # the notification's title (default: the pattern)

[[alert]]
match = "Compiled successfully"
action = "tab"
color = "green"                       # action = "tab": the dot's color (default red)
```

| `action` | |
|---|---|
| `notify` | a notification like a long command's: the bar, the history and, when allowed, the desktop, with **Jump** to the pane |
| `tab` | a dot in `color` on the pane's tab (also the open tab, when the pane is another split), until you look at the pane |
| `bell` | the pane flashes like a bell, and an unfocused window asks for attention |

`when = "unfocused"` leaves out the pane you're looking at: the focused pane of the open tab, while the window has
focus. With `when = "always"`, a `notify` rule shows a short pop-up for that pane instead.

Only output the program prints is matched: redraws, scrollback, resizing and a restored session never fire a rule. A
line is matched once it ends (a newline), so a line that arrives in pieces matches once; colors and other escape
sequences aren't part of it, and a carriage return starts it over the way the screen shows it. Full-screen programs
(the alternate screen, like vim or less) are left out. To keep output fast:

- the same rule fires at most once every 10 seconds per pane, so a flood of errors is one alert;
- each pane gets a budget of 2,000 lines and 2 MB a second; output past it isn't looked at until the next second;
- only the first 1,024 bytes of a line are matched, and a pattern that takes over 50 ms on a line counts as no match.

A rule with a problem (no `match`, a regular expression that doesn't parse, an unknown `action`) is reported like any
other config problem and skipped. Patterns run on .NET's non-backtracking engine when they can (it has no
backreferences or lookarounds; patterns with those run on the backtracking one, with the time limit).

*Pause Output Alerts* and *Resume Output Alerts* in the palette switch every rule off and on for the running
erikterm. *Alert When This Pane Prints…* asks for a text and watches the focused pane for it, in any case, once: the
first line that contains it raises a notification (*Printed: listening*; a pop-up when you're looking at the pane)
and the watch ends. Handy for "tell me when
the server says listening". It doesn't need any `[[alert]]` rules, and a new one replaces the pane's earlier one.

## Palette and keys

*Notifications…* (`Ctrl+Shift+B`), *Clear Notifications*, *Toggle Desktop Notifications*, *Desktop Notifications:
Allow / Only in erikterm / Ask Me Next Time*, *Pause / Resume Output Alerts* and *Alert When This Pane Prints…*. For
`[keys]`: `NotificationsPanel`, `ClearNotifications`, `ToggleDesktopNotifications`, `ToggleOutputAlerts`,
`AlertOnPaneOutput`.

Notification text comes from whatever a program printed, so control characters are removed, lengths are capped, and
it is shown as plain text.
