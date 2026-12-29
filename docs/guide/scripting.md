# Scripting

`erikterm cli` controls a running erikterm from a shell or script, like `wezterm cli`. erikterm also emulates tmux,
so tools that drive tmux, such as Claude Code's agent teams, open erikterm panes instead.

## erikterm cli

Inside a pane, `erikterm cli` acts on that pane and window (through `ERIKTERM_SOCKET` and `ERIKTERM_PANE`). Elsewhere
it uses the most recently focused window. `--pane-id ID` and `--window-id ID` pick others (ids come from `list`);
`--socket PATH` picks another erikterm.

```sh
erikterm cli list [--format json]                 # panes of every tab and window
erikterm cli split-pane --right --percent 30 -- htop   # prints the new pane id; --left/--top/--bottom, --cwd DIR
erikterm cli run --wait -- dotnet test            # in a command pane next to this one; exits with its status (see below)
erikterm cli wait --pane-id 8 --text "ready in" --timeout 30s   # or without --text: until its program ends
erikterm cli spawn --cwd ~/src                    # new tab (--window-id ID: in that window; --new-window: a window)
erikterm cli activate-window --window-id 3
erikterm cli send-text --no-paste $'make\r'       # or pipe stdin; a bracketed paste without --no-paste
erikterm cli get-text --start-line -100 [--escapes]
erikterm cli activate-pane-direction Left         # also get-pane-direction (prints an id, or nothing at an edge)
erikterm cli adjust-pane-size --amount 5 Right
erikterm cli zoom-pane --toggle                   # also kill-pane, activate-pane --pane-id 3
erikterm cli swap-pane [--with 4 | --previous]    # also rotate-panes [--counter-clockwise]
erikterm cli select-layout tiled                  # even-horizontal, even-vertical, main-vertical, main-horizontal, tiled, even
erikterm cli move-pane-to-new-tab --pane-id 3
erikterm cli activate-tab --tab-index -1          # or --tab-relative 1, --tab-id ID
erikterm cli set-tab-title logs                   # also set-window-title TITLE
erikterm cli set-tab-color --tab-id 2 red         # red, yellow, green, cyan, blue, magenta, #rrggbb, none
erikterm cli reload-config
erikterm cli agents [--format json]               # coding agents: state, time in state, cost, context, last message
erikterm cli inbox [--format json]                # GitHub: review requests, your pull requests, assigned issues
erikterm cli set-agent-status --state waiting --message "needs a decision"   # for hooks (see Coding agents)
erikterm cli statusline                           # Claude Code's status line (see Coding agents)
erikterm cli install-statusline [--agent claude|copilot|all] [--uninstall] [--dry-run]   # set it up in their settings
erikterm cli install-skill [--agent claude|codex|copilot|gemini|droid|all] [--uninstall] [--dry-run] [--yes]   # teach agents to use panes (see Coding agents)
erikterm cli skill                                # the guide that skill points them to
erikterm cli rebuild-usage [--days N] [--apply]    # work the daily usage out again from the agents' files (shows first)
erikterm cli new-worktree --agent claude --prompt "fix the parser"   # prints the new pane id
erikterm cli wait-for-state --pane-id 4 --state done,waiting --timeout 10m   # prints the state it reached
erikterm cli automation list|run NAME|enable NAME|disable NAME   # scheduled agent runs (see Coding agents)
erikterm cli automation log [NAME] [--limit N] [--full]          # past runs; needs no running erikterm
erikterm cli automation digest                                   # the last 24 hours in a few lines
erikterm cli automation diagram NAME                             # it as Mermaid text; needs no running erikterm
```

`erikterm cli --help` lists every flag. The exit status is 0 on success and 1 on error, with a message on stderr;
`run`, `wait` and `wait-for-state` have more (below).

### Who may read and type into a pane

Only your user can reach erikterm's control socket: it is a local socket in a folder only you can open, never a
network port, and it isn't passed on into SSH sessions or containers. Any program running as you can still reach it,
though, so a bad install script or a hijacked tool could read what another pane shows, or type into a pane where you
are root or logged in to a server. `remote_control` decides how far that goes:

| `remote_control` | |
|---|---|
| `ask` (default) | Reading a pane (`get-text`, tmux's `capture-pane`), typing into one (`send-text`, tmux's `send-keys`) and sending text to a coding agent go straight through for the caller's own pane, the panes it opened (`split-pane`, `run`, `spawn`, tmux `split-window`) and its agent-team teammates. For any other pane a bar in its window asks first, saying who wants to read or type into which pane, and showing what would be typed: **Allow**, **Always for …** or **Deny**. The command waits for the answer, up to a minute, then fails. |
| `full` | No questions, as before. `erikterm --remote-control` starts a process with this. |
| `off` | No control socket at all. `erikterm cli`, the tmux emulation (agent teams), agent status reports and opening a window in the running erikterm stop working. Takes a restart; `erikterm --no-remote-control` starts a process with it. |

erikterm knows who calls by asking the system which process is at the other end of the socket, and which pane that
process runs in, never by what the request says, so a program can't pass itself off as another pane. The name in
the bar is the pane's title or the program's own name, which a program chooses; the pane number is what erikterm
vouches for.

**What `ask` covers, and what it doesn't.** It asks before a program reads another pane, types into one, or sends
text to a coding agent there. These go through without a question:

- starting a program in a new pane, tab or window (`split-pane`, `run`, `spawn`, `new-worktree`, tmux's `split-window` and
  `new-window`), with the command the caller gives;
- replacing the program in a pane (tmux's `respawn-pane -k`) and closing a pane (`kill-pane`);
- listing panes and agents (`list`, `agents`): titles, folders, and each agent's state and last message;
- waiting for a program to end or an agent's state (`wait` without `--text`, `wait-for-state`);
- moving the focus, resizing, and changing layouts, titles and colors.

So `ask` keeps a program from reading or typing where you work. It doesn't keep it from starting programs as you:
anything that reaches the socket can do that. Don't make the socket reachable from a sandbox or a container that
shouldn't be able to start programs outside it: don't mount `$XDG_RUNTIME_DIR` or its `erikterm` folder into it.

**Always for …** trusts the pane the request came from, not the program: whatever runs in that pane later may also
read and type into other panes, until erikterm restarts.

**The review.** The review erikterm opens itself (**Git: Compare with main**, a pull request from Issues & PRs,
**Show What This Agent Changed**) sends your comments to the agent without a question. An `erikterm review` you
start in a pane is asked about like any other program in that pane, and so is a review whose agent runs in another
erikterm.

**How far the question goes on Windows.** On Linux and macOS erikterm takes a caller for its own review only when
the system names the very process erikterm started. On Windows that review runs under a `cmd.exe` in its tab, so
erikterm takes the first program that `cmd.exe` started, remembers it from the moment the tab opens, and treats
nothing that appears under it later as the review. That is as far as it can go there: on Windows a program running
as you, at the same integrity level, can read and change the memory of your other programs, erikterm and its review
included, whatever erikterm does. So on Windows the question of `remote_control = "ask"` is a check on programs that
behave and on programs that are restricted (a sandbox, a lower integrity level, another account). It is not a wall
against a program running as you that sets out to get around it.

**Agents using other panes.** To let a coding agent (Claude Code, Codex, Copilot…) read and type into any pane
without asking, for example an agent that runs commands for you in a pane next to it, turn on
**Allow Agents to Use Other Panes** in the command palette, for the running erikterm, or set
`remote_control_agents = true`. It covers the panes where erikterm recognizes an agent, and every program running in
them, such as an install script the agent started; turn it off again when you no longer need it.

### run and wait

`run` starts a program in a command pane next to the one you call it from, so you can watch it, and the caller, often a
[coding agent](coding-agents.md#running-commands-where-you-can-see-them), gets its real exit status:

```console
$ erikterm cli run --wait -- dotnet test
pane 7 · exit 1 · 48s
$ echo $?
1
$ erikterm cli run -- pnpm dev                    # without --wait: prints the pane id and returns at once
8
$ erikterm cli wait --pane-id 8 --text "ready in" --timeout 30s
matched: VITE v7.1.0  ready in 412 ms
$ erikterm cli run --wait -- make && git push     # pushes only when make succeeded
```

The program gets its arguments exactly as given, without a shell in between; for a pipe or `&&` inside the pane, run
`-- sh -c '…'`. It is looked up on the caller's `PATH` and starts in the caller's directory (`--cwd DIR`: another one);
the rest of its environment is a new pane's.

**The pane.** It has a dashed frame with the command and how it stands: running and for how long, then ✓ or ✗ with the
exit status and the time it took. It never takes the focus. It opens on the right, or below when that would leave less
than 60 columns each; `--left`, `--right`, `--top`, `--bottom` and `--percent N` choose, as for `split-pane`.

- After **success** (status 0) it closes by itself in 5 seconds, counting down in its frame. It waits while it has the
  focus, the pointer is over it, or its text is selected or scrolled back. `--keep` leaves it open.
- After a **failure** it stays until you close it, the next `run` uses it, or the pane that ran it closes.
- Both times are settings, in seconds; `"never"` leaves the pane open. A failed pane with a time counts down and waits
  for you in the same way, and its output can still be read afterwards:

  ```toml
  run_close_after = 5               # after success
  run_close_failed_after = "never"  # after a failure; 30 closes it after half a minute
  ```

- The last line has the keys, which also work with a click: `Enter` runs the command again, `Esc` closes the pane, and
  `K` keeps it: from then on it is an ordinary pane, with an unbroken frame.
- The next `run` from the same pane uses its command pane again once the program there has ended, starting with an
  empty screen and scrollback. `--new-pane` always opens another. A pane you kept, or typed another command into, is
  left alone.
- Command panes aren't saved with the session, and Reopen Closed Pane skips them, unless you kept them.

**Pills.** At most one command pane per caller is on screen. What the caller runs while another one still runs starts
as a pill along the bottom of the caller's pane, such as `▶ pnpm test · 12s`, then `✓` or `✗` with the exit status.
Hover over a pill for the whole command, and click it to open its pane; the one that was on screen becomes a pill.

- To minimize a command pane yourself, also while its program runs, click `–` at the end of its top line, press `M` in
  its last line, or use *Minimize or Open Command Pane* in the palette (`ToggleRunPane` in [`[keys]`](keys.md#rebinding-keys)).
  The caller's next runs then start as pills too, until you open one.
- The pill of a successful run goes away after the same time, not with `--keep`. A failed one stays or goes as its pane would.
- With a side (`--right` and so on) the new pane is shown there, and the one on screen becomes a pill. The new one still
  starts as a pill when you minimized the caller's last one, or are in the one on screen. `--new-pane` only
  says not to use a pane again.
- A pane you kept with `K` doesn't count as the one on screen. You can minimize it like the others.
- An agent-team [teammate](#claude-code-agent-teams) that is a pill itself has its command panes
  hidden with it. Its pill shows `▶` while one runs and a red `✗` when one failed. Open the teammate to get at them.
- When the caller moves to a tab of its own, its pills go with it. When it closes, a pill whose program still runs opens
  as a split.
- Only a caller in the same tab has pills: a command started from outside erikterm, or put in another tab with
  `--pane-id`, always gets a pane on screen. In a pane too small for a row of pills, use the palette.

**A pill in a temporary tab.** Right-click a pill and choose *Open in a temporary tab* to give it the whole window: a
teammate comes with the command pane and todo list it asked for. The tab has an italic title. Go to another tab, or close
it, and it is a pill again. To keep it, click its pin, double-click the tab, or split a pane in it: then it is an ordinary
tab, and a command's pane there stays when the command ends. In the palette: *Open in a Temporary Tab*, *Keep Temporary Tab*
(`ToggleTemporaryTab` and `KeepTemporaryTab`). Until you keep it nothing moves, so an agent finds its teammates as before.

For the caller a pill is like any command pane: the same id and exit status, `wait` and `get-text` work, and the
program sees the size the pane has when it is opened. `erikterm cli list --format json` has `parked` for it.

**After it closed**, `wait --pane-id ID` still tells the exit status and `get-text --pane-id ID` the last output (up to
1000 lines, for the caller's last 4 command panes), until the caller's pane closes. It is kept in memory only.
Programs that could not read the pane without a question get `pane 7 closed`.

**wait** works for any pane. Without `--text` it waits for the pane's program to end, or answers at once when it
already ended. With `--text` it waits until the text is in the pane, scrollback included: exactly that text, not a
pattern, on one line, however it wraps. `--timeout` takes `30`, `30s`, `500ms`, `5m` or `1h`. `Ctrl+C` stops the
waiting only; the program goes on running.

| Exit status of `run --wait` and `wait` | |
|---|---|
| the program's own | it ended; 128 + N when signal N ended it |
| `0` | `--text`: the text is there |
| `1` | `--text`: the program ended without showing it |
| `124` | `--timeout` ran out; the program goes on running |
| `125` | erikterm failed: no such pane or program, refused, a wrong option, or erikterm quit or restarted |
| `130` | `Ctrl+C` stopped the waiting |

A program can use these numbers itself; for 124, 125 and 130 of erikterm's there is always a message on stderr and
nothing on stdout. `--format json` prints `pane_id`, `exit_status`, `duration_ms` and, with `--text`, `matched`.

Waiting for text reads the pane, so [the rules above](#who-may-read-and-type-into-a-pane) apply: free for the caller's
own panes, a question for others.

### todo

`todo` shows a list of steps in a pane next to the one you call it from, with a mark for each step, the progress and the
current step highlighted. The list is Markdown on standard input:

```sh
erikterm cli todo <<'END'
# Release 40
- [x] Final version chosen
- [~] Last round of checks
- [?] Your signature
- [ ] Push

## Running
- [~] unit-tests: 11,630 passed so far
END

erikterm cli todo --close
```

| | |
|---|---|
| `- [ ]` | still to do |
| `- [~]` | in progress |
| `- [?]` | needs you |
| `- [x]` | done |
| `- [-]` | dropped, or moved to later |

`# ` gives the title and `## ` starts a section with lines of its own, which don't count in the progress; there
`name: what it does` becomes two columns. Any other line shows as text. A list has at most 300 lines.

**Links.** `[text](target)` makes a line a link, and so does a web address in it. The target is an address or a file, from the
caller's folder unless it is a whole path. A click opens it as any other link in the terminal does.

**For you to review.** A section called `Review` (or `For review`, `To review`) has what the program wants you to look at:

```md
## Review
- [ ] [Pull request 155](https://github.com/eriklieben/erikterm/pull/155)
- [ ] [The new shadows](shots/shadows.png)
```

Its heading and the list's pill count what is left. Click an item's mark to tick it off, and again to undo that. It stays
ticked in the lists that come after, until its text or link changes. The next `todo` prints `Reviewed by the user: …`.
*Open all* opens everything that isn't ticked off yet. `erikterm cli todo --remove ITEM` takes one item off the list, by its text.

- Call it again with the whole list to change it: the pane stays, and only what changed moves. A caller has one list.
- It never takes the focus. It opens on the right, or below when that would leave less than 60 columns each; the sides and
  `--percent N` (40 by default) work as for `split-pane`.
- When the list doesn't fit, the finished steps at the top fold into one line. What still doesn't fit scrolls with the
  mouse wheel, or with the arrows, `Page Up`, `Page Down`, `Home` and `End` while the pane has the focus. Scrolling up
  past the folded line shows the finished steps again.
- Hide it with `M` while it has the focus, or *Hide Todo List* in the palette (`ToggleTodoPane`). A pill below the caller's
  pane, such as *Release 40 · 2 of 4*, shows it again with a click.
- Close it with `Esc`, or *Close Todo List* in the palette (`CloseTodoPane`). It then stays closed: the same list doesn't
  open again, one with another title does. While a page of [`ask`](#ask) in it still waits for your answers it becomes a
  pill instead, such as *Waiting for you · 1 to review*, and closes once you have answered. Closing the pill closes it at once.
- It closes with the pane it belongs to, and isn't saved with the session.

`get-text --pane-id ID` gives the list as text.

### ask

`ask` asks you questions with a web page, and gives your answers to the program that asked:

```sh
erikterm cli ask --new questions      # writes questions/index.html, ask.css and ask.js to start from
erikterm cli ask questions            # serves the page and waits
```

The page is in the caller's [todo list](#todo) under *Review*. You answer with its buttons, add notes, and press *Send to
agent*. The command then prints the answers and ends, and the page is ticked off:

```
The user answered "Two houses by the water":
1. corner-house: Yes
2. quay-house: No (the steps are too wide)
```

To show what you mean, add images to a question: choose them with *Add image*, paste one from the clipboard, or drop a file on
the question. They are saved in the `answers` folder next to the page, and the program gets their paths:

```
2. quay-house: No (like this)
   image: /home/me/questions/answers/quay-house-1.png
```

PNG, JPEG, GIF and WebP stay as they are, and the browser turns another kind into a PNG. An image can be up to 20 MB, and 40 can go along.

Click a picture to see it large. The arrow keys go to the next one, a click or `Z` zooms in, and `Esc` closes it. Zoomed in, the
next picture of the same size shows the same spot, so you can compare a before and an after.

The answers are also saved as `answers.json` next to the page. A page has one `<article data-key="NAME">` per question; the rest
of its HTML is free. What is in the article says how you answer:

| In the article | You get |
|---|---|
| `data-choices="Yes\|No"` on it | a button for each (*Yes* and *No* when nothing else is there) |
| `<ul data-options>` with `<li data-name="Blue">why</li>` items | one to choose, each with its explanation; an item can hold a picture |
| `data-multiple` on it, with such a list | any number to choose |
| `data-recommended` on an `<li>` | a mark on that choice, and *Accept recommended* for all questions you haven't answered |
| `<figure data-point><img …></figure>` | a picture to mark: click a spot or drag a box, and add a note; the program gets the picture with the marks on it |
| `<pre class="mermaid">` | a [Mermaid](https://mermaid.js.org) diagram |

 A page with controls of its own calls `erikterm.send({ NAME: "answer" })` from
`ask.js`; for a note or images it sends `[{ key: "NAME", answer: "No", note: "like this", images: [file] }]`. The page has the
colours of your theme, and follows when you change it.

**Follow-ups.** The next page from the same pane shows up in the tab you answered in, when that is still open, within two
hours. It is in the todo list as well.

**Diagrams.** Mermaid isn't part of erikterm. The first page with a diagram asks you once, on a bar at its top, whether erikterm
may download it from the npm registry (5 MB, with `curl`). After *Not now*, pages show a diagram's text and a button to draw it
after all. The download is checked and kept in the `mermaid` folder of erikterm's state folder, so later diagrams work without a network. When you
open a page with a diagram and the last look was over a week ago, erikterm looks for a newer version. It takes one of the same
major version that has been out for at least a week. Without Mermaid the page shows the diagram's text.

`--title` names the page in the list (its `<title>` by default), and `--timeout 2h` stops waiting after that time, with exit
status 124. The page opens only on this computer, at an address with a secret in it, for as long as the command runs. Hidden
files in the folder, and links out of it, aren't served. Served by another web server, or once the command has ended, the
same page has *Copy answers* instead.

### new-worktree

Does what [New Agent Worktree](coding-agents.md#new-agent-worktree) does. It finds the repository from `--cwd`, else
the pane given by `--pane-id`, else the current directory. `--agent KEY` (`claude`, `copilot`, `codex` or a
`[worktree_agents]` key; without it you get a shell), `--prompt`, `--agent-args`, `--model`, `--effort`, `--branch`,
`--base` and `--tab` / `--split` stand in for the form. `--model` and `--effort` take any value the agent accepts,
not only the form's choices, and need the agent to have a `model_flag` / `effort_flag` (Claude Code has both,
Copilot `--model` and `--reasoning-effort`). `--background` leaves the focus where it is.

`--issue N` starts from GitHub issue N, as [`#N` in the form](coding-agents.md#from-an-issue-or-pull-request) does.
The issue's title and body make the prompt, with `--prompt` added at the end, and the branch is `N-title-slug`
unless you give `--branch`. `--pr N` checks out pull request N's branch instead of creating one, so it takes no
`--branch` or `--base`. Both need `gh`. A fork's pull request, the wrong kind of number, or a failed lookup is an
error.

```sh
erikterm cli new-worktree --issue 123 --agent claude --prompt "add a regression test"
erikterm cli new-worktree --pr 45 --agent claude
```

### inbox

Prints what [Issues & PRs](developer-tools.md#issues--prs) shows: open pull requests that ask for your review, your
open pull requests with their checks, and open issues and work items assigned to you, in the GitHub repositories and
Azure DevOps projects of the open panes, `inbox_repos` and `[[inbox_azure_devops]]` (a host switched off with
`inbox_show_github` or `inbox_show_azure_devops` is left out). The items come in the list's groups, newest first in
each; *This repository* is the repository of the pane the command runs in. `--format text` (the default) is a table,
with a `GROUP` column and a line per host that failed after it; `--format json` gives `repos`, `projects` (Azure DevOps,
`organization/project`), `items` and, when a host failed, `errors` (each with `provider` and `message`). Each item has
`provider` (`github` or `azure_devops`), `section` (`review_requested`, `my_pull_request` or `assigned_issue`), `group`
(`this_repository`, `needs_my_vote`, `bot_updates`, `approved_by_me`, `waiting_for_author`, `drafts`,
`my_pull_requests` or `work_items`), `repo`, `number`, `title`, `url`, `author`, `updated_at` (for an Azure DevOps pull
request, when it was opened), `is_draft`, `checks` (`pass`, `fail` or `pending`), `review_decision` (everyone's; Azure
DevOps votes give `APPROVED`, `WAITING_FOR_AUTHOR` or `REJECTED`), `my_vote` (your own: `APPROVED`,
`WAITING_FOR_AUTHOR`, `REJECTED` or, on GitHub, `CHANGES_REQUESTED`; left out when you haven't voted), `head_branch`
(the source branch, without `refs/heads/`), `base_branch` (the target branch, the same way), `bot` (the branch matches `inbox_bot_branches`), `cross_repository` and
`team` (listed through the configured team); Azure DevOps items also have `organization`, `project`, and for a work item
`work_item_type`, `state` and `assigned_to`. GitHub needs `gh`, Azure DevOps `az`; an answer less than a minute old is
reused. When every host failed, it exits 1 with the reasons on stderr.

```sh
erikterm cli inbox --format json | jq -r '.items[] | select(.checks == "fail") | .url'
erikterm cli inbox --format json | jq -r '.items[] | select(.provider == "azure_devops" and .team) | .title'
erikterm cli inbox --format json | jq -r '.items[] | select(.group == "needs_my_vote") | .url'
```

### wait-for-state

Blocks until the pane reaches one of the given states (comma-separated):

| State | |
|---|---|
| `idle` | at its prompt, including a finished turn you haven't seen |
| `working` / `waiting` | running a turn / needs you |
| `done` | a turn ended, also during the wait. Use it right after a launch, since an agent can look `idle` while starting. |
| `none` | no agent runs there |
| `exit` | the pane's program is gone (in a worktree pane, the shell after the agent) |

`--timeout` takes `30`, `30s`, `500ms`, `5m` or `1h`; `0` checks once; without it there's no limit. It exits 2 on
timeout and 3 when the pane is unknown or closed.

## tmux emulation

Every pane has `$TMUX` set and a `tmux` command on its `PATH` that opens erikterm panes and tabs instead. It supports
the commands tools use, such as `split-window`, `new-window`, `send-keys`, `capture-pane`, `list-panes`,
`display-message`, `select-pane`, `resize-pane`, `select-layout` and `kill-pane`. Unknown commands fail with tmux's
message, and `ERIKTERM_TMUX_LOG=/path/log` logs every call.

**Real tmux still works.** `tmux` on its own, `new-session`, `attach`, `ls`, `-L` / `-S`, and commands aimed at a
session you made run the real tmux, if installed. A pane running real tmux is left alone and gets the
`Ctrl+H/J/K/L` pass-through.

Turn the emulation off with `tmux_emulation = false`, or for one window's new panes with *Toggle tmux Emulation*.
Startup files that check `$TMUX` (to start tmux automatically, say) see it set.

**On Windows** the emulation works too: the `tmux` command is a `tmux.exe` link to erikterm in
`%LOCALAPPDATA%\erikterm`. A command line it runs in a new pane goes through `$SHELL` if set, else Git for Windows'
`sh.exe`, else `cmd /c`; commands written for a POSIX shell (Claude Code's, or any with `-e VAR=value`) need one of
the first two. There is no real tmux to hand over to.

### Claude Code agent teams

Since Claude Code 2.1 teammates run in-process and never open panes. To give each teammate a pane, set:

```toml
set_environment_variables = { CLAUDE_CODE_EXPERIMENTAL_AGENT_TEAMS = "1" }
```

and `"teammateMode": "tmux"` (or `"auto"`) in `~/.claude/settings.json`, or run `claude --teammate-mode tmux`.

By default a teammate doesn't take a split. It keeps running out of sight and shows as a pill along the bottom of
the lead's pane: `● researcher · working`, colored by its state (red: waiting, yellow: working, blue: done, green:
idle). Click the pill to open it as a split next to the lead; click its ✕ to park it again. Claude Code doesn't notice
the difference.

- The palette has *Open teammate: name* and *Park teammate: name*. `ToggleAgentPane(n)` opens or parks the n-th
  teammate; `ToggleAgentPane` alone parks the focused one or opens the first. They are unbound by default.
- *Agents…* and notifications name the teammate (*Claude (tester) needs permission*).
- If the lead's pane closes or moves to another tab, its teammates become ordinary splits. Teammates aren't saved
  with the session.

```toml
tmux_agent_panes = "pills"   # "split": show teammates as tmux would
```

## Neovim: smart-splits.nvim across Neovim splits and erikterm panes

With smart-splits.nvim, the same keys move and resize across Neovim splits and erikterm panes, and `Ctrl+click`ed
`path:line` links open in that Neovim. Copy or symlink `contrib/nvim/erikterm.lua` to
`~/.config/nvim/lua/erikterm.lua`, then:

```lua
local erikterm = require("erikterm")
erikterm.setup() -- does nothing outside erikterm

-- smart-splits 1.x/2.x: erikterm acts as a multiplexer, like wezterm or tmux
require("smart-splits").setup({ multiplexer_integration = erikterm.multiplexer(), at_edge = "stop" })
-- (or only hand moves past the last split to erikterm: require("smart-splits").setup({ at_edge = erikterm.at_edge }))

-- smart-splits 3.x: require("smart-splits").setup({ mux = { backend = { erikterm.backend } } })
```

Keep your `<C-h>` → `move_cursor_left` and `<A-h>` → `resize_left` keymaps, and bind the same keys in erikterm,
which passes them through to Neovim while it runs:

```toml
[keys]
"CTRL+h" = "ActivatePaneDirection(Left)"
"ALT+h"  = "AdjustPaneSize(Left, 3)"
```

If `erikterm` isn't on `$PATH`, set `require("erikterm").cli = "/path/to/erikterm"`.
