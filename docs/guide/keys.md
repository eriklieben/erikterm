# Panes, menus and keys

Split a window into panes and tabs, and reach every action from the keyboard. If you forget a key, press
`Ctrl+Shift+P` for the command palette. On macOS the Cmd shortcuts work too: see [Platform notes](platforms.md#macos).

## Default keys

| Keys | Action |
|---|---|
| `Ctrl+Shift+P` | Command palette: search every action; themes preview live |
| right click | Context menu: copy, paste, split, zoom, close, … |
| `Ctrl+Shift+\` / `Ctrl+Shift+-` | Split right / down (wezterm's `Ctrl+Shift+Alt+%` / `"` also work) |
| `Ctrl+Shift+←↑→↓` | Focus the pane in that direction |
| `Ctrl+Shift+Alt+←↑→↓` | Move the divider |
| `Ctrl+Shift+Z` | Zoom / unzoom the pane |
| `Ctrl+Shift+O` | Pane picker: press the letter shown on a pane |
| `Ctrl+Shift+W` | Close the pane |
| `Ctrl+Shift+A` | Every pane running a coding agent, waiting first; `Enter` jumps there. Under them, your [scheduled runs](coding-agents.md#scheduled-agent-runs) |
| `Ctrl+Shift+M` | The current lead's agent-team teammates; arrows and `Enter` open or park one |
| `Ctrl+Shift+G` / `Ctrl+Shift+H` | New Agent Worktree / the repository's worktrees (see [Coding agents](coding-agents.md)); in its form, `Tab` or `←` / `→` cycle the Model and Effort rows |
| `Ctrl+Shift+I` | Issues & PRs: review requests, your pull requests, assigned issues and work items, from GitHub and Azure DevOps (see [Developer tools](developer-tools.md#issues--prs)) |
| `Ctrl+Shift+B` | Notification history of every window, grouped by window, tab and pane; `W` / `T` narrow it to this window or tab, `V` switches to the detail view |
| `Ctrl+Shift+Alt+I` | Broadcast input to all panes of the tab, and back |
| `Ctrl+Shift+Alt+R` | [Record the pane](recording.md) to a `.cast` file, and stop |
| `Ctrl+Shift+C` / `Ctrl+Shift+V` | Copy / paste ([asks first](shell-integration.md#pasting) for several lines into a program without bracketed paste) |
| `Shift+Insert`, middle click | Paste the primary selection |
| `Ctrl+Shift+Space` | Quick select: labels URLs, paths, hashes, IPs, UUIDs and numbers on screen. Type a label to copy, `Shift`+label to copy and paste, `Ctrl`+label to open the URL, file or commit. |
| `Shift+↑` / `Shift+↓` | Previous / next shell prompt (needs [shell integration](shell-integration.md); while a command runs, the key goes to the program) |
| `Shift+PgUp` / `PgDn` / `Home` / `End` | Scroll back |
| `Ctrl+Shift+K` | Clear the scrollback (what is on screen stays) |
| `Ctrl+Shift+F` | Search the scrollback: `Enter`/`↑` older, `Shift+Enter`/`↓` newer, `Alt+C` case, `Alt+R` regex, `Ctrl+U` empties the field, `Esc` closes. Opened again, the bar still holds the last search, selected: `Enter` repeats it, typing replaces it, `→` or `End` keeps it to add to. The bar moves out of the way of the match you are on ([see below](#the-search-bar)) |
| `Ctrl+Shift+S` | Search all panes of every tab and window; `Enter` goes to a match |
| `Ctrl+Shift+X` | [Vim mode](vim-mode.md) |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | Font size, per window |
| `Ctrl+Shift+T` | New tab |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | [Tab switcher](#tab-switcher), most recently used first |
| `Ctrl+PgDn` / `Ctrl+PgUp` | Next / previous tab in the bar |
| `Ctrl+Shift+1`…`8` / `Ctrl+Shift+9` | Tab 1–8 / the last tab |
| `Ctrl+Shift+PgUp` / `PgDn` | Move the tab left / right |
| `Ctrl+Shift+N` | New window |
| `Alt+Enter` / `F11` | Full screen |
| `Ctrl+,` | Settings |
| `Ctrl+Shift+R` | Reload the config |
| `Shift+Enter` | New line in Claude Code ([see below](#shiftenter-in-claude-code)) |

The branch review (**Git: Compare with main**) has keys of its own, such as `a` to comment, `s` to send the comments
to the agent and `R` to load the pull request's GitHub comments: see [Reviewing a branch](compare-and-merge.md#reviewing-a-branch).

*Restart erikterm (Keep Shells)* in the palette (action `RestartKeepShells`, unbound) switches to a newly installed
version without stopping your shells; see [Sessions](sessions.md#updating-without-losing-your-shells). Linux and macOS.

### The search bar

The bar floats over the top right of the pane. When the match you are on lies under it, the bar moves to the bottom
right, and back up when the same happens there, so that match always shows, also in the first rows of a pane with
nothing above them to scroll to. When you stop typing, or after a step to another match, it also moves off any other
match it hides, if its other place hides none. In a pane too low for two places it stays at the top.

*Search in Command…* in the palette (action `SearchInCommand`, unbound) opens the bar limited to one command: its
command line and its output. That is the command under the selection or, when you scrolled back, in the middle of
the pane, else the last one that printed something; a command's [menu](shell-integration.md#a-commands-menu) has it
too. A lit **In command** chip in the bar and a line in the left margin beside the command show the limit. Click the
chip or press `Alt+L` to search the whole pane, and again to go back to the command. In a narrow pane the bar has no
room for the chip; the line in the margin and `Alt+L` are still there. A command that is still running is searched
as it prints. Needs [shell integration](shell-integration.md); not in vim mode, whose `/` searches the whole pane.
To give it a key: `"CTRL+SHIFT+ALT+f" = "SearchInCommand"`.

*Help › About erikterm* (palette or right-click menu) shows the version, renderer, fonts, session and third-party
licenses; `Ctrl+C` copies the diagnostics.

*Automation: Run Now…* and *Automation: Enable or Disable…* (palette, shown when the config has an `[[automation]]`)
pick one of your [scheduled agent runs](coding-agents.md#scheduled-agent-runs) to start now, or to turn off or on.

## Closing panes, tabs and windows

Closing a pane, tab or window where something other than a shell runs asks first, on the bar under the tab bar:
*Close this pane? nvim is still running*. That includes a coding agent, even an idle one. `Enter` or `y` closes, `Esc`
or `n` cancels. The window's close button asks once for all its tabs, and confirming still saves the session.

It doesn't ask for shells and tmux at their prompt, for `erikterm cli kill-pane` or the tmux emulation's `kill-pane`,
for a pane whose program already exited, for vim mode's `:q!` / `:tabclose!`, or on logout and SIGTERM.

```toml
window_close_confirmation = "AlwaysPrompt"   # "NeverPrompt": never ask
skip_close_confirmation_for_processes_named = ["bash", "sh", "zsh", "fish", "tmux", "nu", "cmd.exe", "pwsh.exe", "powershell.exe"]
```

Closing a tab's last pane closes the tab, a window's last tab closes the window, and the last window quits erikterm.

**Reopen Closed Pane** (palette, `ReopenClosedPane`; `Cmd+Shift+T` on macOS) brings back the pane or tab you closed
last, and the one before that when you run it again: a pane goes back into its split at the size it had, a tab to its
place in the bar. It comes back the way a [restored session](sessions.md#what-is-restored) does: the same profile and
folder (or container, or `restore_programs` program), and up to 10,000 lines of the text it showed, above a fresh
prompt. The program that ran in it is gone; for a coding agent, *Resume* offers its session. A window remembers its
last 10 closes for as long as it is open. Only what you closed yourself counts (*Close Pane*, *Close Tab*, a tab's ×):
not a pane whose program exited, a teammate or one of erikterm's own splits (*Git: Diff*, …). There is no default key
outside macOS, where `Ctrl+Shift+T` is *New Tab*; bind one with `"CTRL+SHIFT+ALT+t" = "ReopenClosedPane"`.

## When a program exits

| `exit_behavior` | |
|---|---|
| `"Close"` (default) | Close the pane. |
| `"Hold"` | Keep the pane and its output, with *make exited with code 2* `[Restart] [Close]` at the bottom. `Enter` restarts, `Esc` closes. |
| `"CloseOnCleanExit"` | Close on exit status 0, otherwise hold. A shell exits with its last command's status, so `exit` after a failed command holds. |

**Restart Pane** (palette, right-click menu, `RestartPane`) runs the pane's command again in the same pane, in the
directory its shell last reported (else where it started). If the program still runs, it asks first. Panes from the
tmux emulation, Claude Code's teammates, erikterm's own splits (*Git: Diff*, …) and `kill-pane` always close.

## Tabs

Click a tab to switch, middle-click to close, drag to reorder, double-click (or *Rename Tab…*) to rename. A dot on a
tab means something happened there; a new shell's first prompt and redraws after a resize don't count. When tabs
don't fit, the bar scrolls with the mouse wheel, and a *⌄ N more* button lists them all (with a dot when a hidden tab
has an agent waiting or something unread).

```toml
enable_tab_bar = true
hide_tab_bar_if_only_one_tab = true
```

A tab you didn't name shows the program in front, and a shell's folder. With `tab_title = "title"` it shows the title
that program set itself (`OSC 0` / `OSC 2`) when it set one: the host and folder a remote shell reports, the file open
in Neovim (`:set title`). The title a command set goes when that command ends (with
[shell integration](shell-integration.md)), so a tab doesn't keep the name of an ssh session that is over; a title
your shell sets at its prompt stays. A name you gave the tab always wins, and an agent pane keeps its agent's name.

```toml
tab_title = "program"              # "title": the title the program set, when it set one
```

### Tab switcher

Hold `Ctrl` and press `Tab` for a list of the window's tabs, most recently used first. Press `Tab` again to move down,
`Ctrl+Shift+Tab` to move up, and release `Ctrl` (or press `Enter`) to switch; `Esc` cancels. Typing filters the list.
A quick tap (under 150 ms) just flips to the previous tab.

Tapping `Ctrl` twice on its own opens the list and keeps it up until `Enter` or a click; tap twice again to close it.
A key in between cancels, so `Ctrl+C`, `Ctrl+C` never opens it. *Switch Tab…* (`ShowTabSwitcher`) does the same.

```toml
ctrl_tab_order = "recent"          # "position": Ctrl+Tab goes to the next tab in the bar, no list
tab_switcher_double_ctrl = true
```

### Tab colors and progress

*Set Tab Color…* (palette, or a tab's right-click menu) picks the theme's red, yellow, green, cyan, blue or magenta,
or *Reset*. The color follows the theme and is saved with the session. In `[keys]`: `SetTabColor(blue)`,
`SetTabColor(#ff8800)`, `SetTabColor(none)`; from a script: `erikterm cli set-tab-color [--tab-id ID] COLOR`. A tab
without a color shows the one its program asks for (iTerm2's `OSC 6`).

Programs that report progress (`OSC 9;4`) get a thin line along the bottom of their tab: red for an error, yellow when
paused, moving when the length is unknown. It goes away at the next shell prompt or when the program exits.

## Mouse and scrollbar

Drag to select; double-click selects a word, triple-click a line, and selecting copies to the primary selection.
A word or a line that wraps onto the next row is selected whole, so a double-click takes all of a long URL.
Drag past the pane's top or bottom edge to select more than is on screen: the history scrolls for as long as you hold
the button there, faster the further out the pointer is.
`Shift+click` extends the selection to where you click (and you can drag on from there). `Alt+drag` (the left Alt) selects a block:
the same columns on every line, as vim mode's `Ctrl-v` does.
Drag a divider to resize. The wheel scrolls the pane under the pointer (`smooth_scrolling = false` scrolls whole
lines). When a program uses the mouse (vim, htop, tmux), hold `Shift` to select anyway.

A word is letters, digits, any character outside ASCII and the punctuation in `selection_word_characters`: the
default takes a path, a URL or an option in one double-click. With `mouse_hide_while_typing = true` the pointer goes
away when you type, so it doesn't sit on the text you are reading, and comes back when you move the mouse.

```toml
selection_word_characters = "_-./~:@#%+=?&"   # without ":" a double-click on "error:" takes "error"; add "," for lists
mouse_hide_while_typing = false
```

The scrollbar appears while you scroll or when the pointer is near a pane's right edge. Its ticks mark prompts,
failed commands (red), vim-mode marks and search matches; click one to go there.

## New panes start where you are

New splits, tabs and windows start in the focused pane's directory: the one the shell reported, else the running
program's, else `default_cwd`. On Windows, PowerShell's directory is only followed with
[shell integration](shell-integration.md).

## Broadcast input

*Broadcast Input to All Panes in Tab* (`Ctrl+Shift+Alt+I`, `ToggleBroadcastInput`) sends what you type or paste to
every pane of the tab. *Broadcast Input to Selected Panes…* (`ToggleBroadcastInput(Selected)`) lets you pick panes in
the pane picker first. Receiving panes get a rim and a *Broadcast · 3 panes ✕* pill: click it or press the key again
to stop.

Broadcast is per tab and not saved. Agent teammates, exited panes, mouse events and `erikterm cli send-text` are left
out.

## Rebinding keys

Bind keys in `[keys]` with wezterm's action names. *Show Key Bindings* in the palette shows the current map.

```toml
[keys]
"CTRL+h" = "ActivatePaneDirection(Left)"   # passed through to Neovim, tmux, or when there's no pane that way
"ALT+h"  = "AdjustPaneSize(Left, 3)"
"CTRL+SHIFT+x" = "None"                    # disable a default
"CTRL+ALT+1" = "ToggleAgentPane(1)"        # open / park Claude Code's first teammate
"CTRL+ALT+w" = "OpenLayout(web)"           # open the project layout "web" in a new tab
```

[Project layouts](layouts.md) have `SaveLayout`, `OpenLayout` (a name, or none for the list) and `DeleteLayout`; they
have no default keys. `ToggleRunPane` minimizes or opens a [command pane](scripting.md#run-and-wait) of `erikterm cli run`;
it has no default key either, nor have `ToggleTodoPane` (hide or show the
[todo list](scripting.md#todo) of an agent), `CloseTodoPane`, `ToggleTemporaryTab` (open a pill in a
[temporary tab](scripting.md#run-and-wait), or go back) and `KeepTemporaryTab`. [Shell profiles](profiles.md) have `NewTabWithProfile`, `SplitHorizontalWithProfile`, `SplitVerticalWithProfile` and
`SwitchPaneProfile`, each with a profile's name (`NewTabWithProfile(WSL: Ubuntu)`) or none for the list.
The [agent status box](coding-agents.md#the-status-box) has `ToggleAgentStatus` (expand or collapse the focused
pane's box) and `ToggleAgentStatusShown` (show or hide every box), also without default keys, as are
`SetUpAgentStatusLines` ([set up the agents' status lines](coding-agents.md#cost-and-context)), `SetUpAgentSkills` and
`RemoveAgentSkills` ([teach agents to use panes](coding-agents.md#teaching-agents-to-use-panes)), `AgentUsage` and
`AgentSessions` (the [past sessions](sessions.md#browsing-past-sessions) list: `Enter` resumes in a split,
`Shift+Enter` in a new tab, typing filters, `d` shows details, `Tab` switches between this repository and all; in
Agent Usage `Tab` switches the bars and *By model* between this month, today and the last 7 days, and `p` lists the models per profile). `RunningServers` ([the ports programs in your panes listen on](developer-tools.md#running-servers): `Enter` opens one in
the browser, `g` goes to its pane, `c` copies its address) has no default key either. While
an expanded box shows a pull request's checks it has the keyboard: `←` `→` (or `h` `l`, `1` `2`) switch tabs, `↑` `↓`
move through the checks, `Enter` opens a log, `o` the browser, `s` sends the failures to the pane's agent (only with an
agent in the pane), `w` watches the pull request until it merges (or stops watching it), `x` stops following a merge's
build and `Esc` gives the keyboard back
(see [CI in the status box](developer-tools.md#ci-in-the-status-box)).

For the same keys across Neovim splits, see
[Scripting](scripting.md#neovim-smart-splitsnvim-across-neovim-splits-and-erikterm-panes).

### Shift+Enter in Claude Code

`Shift+Enter` (`SendAgentNewline`) always gives a new line in Claude Code, even when it hasn't turned on the kitty
keyboard protocol (an older version, a wrapper, a remote host). In other programs the key works as usual.

```toml
[keys]
"SHIFT+enter" = "None"                  # off
# "SHIFT+enter" = 'SendString(\x1b\r)'  # send ESC CR everywhere
```
