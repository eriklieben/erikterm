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
last 100 notifications across windows, unread first.

| Key | |
|---|---|
| `Enter` | jump to the pane |
| `Del` | dismiss one |
| `Shift+Del` | clear all (also *Clear all*) |
| `T` | switch between all tabs and this tab (also the **All / This tab** control) |

Focusing a pane marks its notifications read, and closing the history marks what it showed read.

## Long-running commands

With [shell integration](shell-integration.md), a command that ran at least `notify_command_duration` seconds and
finishes in a pane you aren't looking at is announced: *✓ cargo build finished in 1m 12s* or *✗ make exited 2 after
15s*. It shows on the bar, in the history and, when allowed, on the desktop.

```toml
notify_command_duration = 10   # seconds; 0 turns it off
```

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
