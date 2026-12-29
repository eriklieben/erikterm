# Coding agents

erikterm shows what each coding agent in your panes is doing, so you can see which one needs you. It can also start
agents in their own git worktrees and help you merge their work.

## Agent status

Claude Code, Codex, Gemini CLI, OpenCode, Amp, Aider, Cursor's agent, Copilot CLI and Droid are recognised in any
pane:

| | State | Meaning |
|---|---|---|
| red | **waiting** | needs you: a permission prompt, a question, a login |
| yellow, breathing | **working** | running a turn |
| blue | **done** | finished while you were elsewhere, until you focus the pane |
| empty outline | **idle** | at its prompt, seen |

The state shows as a dot on the tab and in a [status box](#the-status-box) in the pane's top-right corner. While an
agent waits for you, its box turns red, with a soft red glow behind it. Tabs are named after the agent and its task
(*Claude: Fix the parser*).
`Ctrl+Shift+A` (*Agents…*) lists every agent pane, waiting first, with its directory, last message and cost; `Enter`
jumps there.

When an agent starts waiting or finishes out of sight, it shows in the [notification bar](notifications.md) and, if
you allowed it and no erikterm window has focus, on the desktop.

```toml
agent_status = true          # false: no agent detection
agent_status_box = "collapsed"  # "expanded", or "hidden": no box in the pane's corner
agent_waiting_glow = "corner"   # "edge": a waiting pane glows all round its edges
agent_notifications = true   # false: agents never notify the desktop (they still show in the notification bar)
agent_urgency = true         # flash the taskbar entry while an agent waits
agent_statusline_offer = true  # false: never offer to set up Claude Code's or Copilot CLI's status line
agent_skill_offer = true  # false: never offer to teach an agent to use erikterm's panes
```

Claude Code 2.1+ and Codex need no setup. For others, and inside tmux, see [How erikterm knows](#how-erikterm-knows).

### The status box

The status box is part of the window frame: it reaches into the pane's top-right corner. At a split's divider it
ends straight against the divider. Collapsed, the box shows the status dot and what the session cost so far
(*$1,732*). Expanded, it shows:

- the state (*Claude · needs permission*),
- what the agent is doing, when erikterm knows: its last message or the task in its title,
- the cost, a bar for the context window (or the agent's progress) and *46% ctx*,
- after Copilot Fusion switched models, its last switch in the local time (*Fusion → GPT-5.4 · 09:12*), until it
  switches again,
- for Claude Code and GitHub Copilot CLI, when the session used more than one model, a line per model, the most
  expensive first, with a colour swatch (*Opus 5.5 · ~$1.20*); for Claude Code dim after it where the model ran (*main*,
  *2 subagents*). Up to four show; with more, the first three and *+3 more*, which a click unfolds (and *show fewer*
  folds again). See [Usage per model](#usage-per-model).

When the pane's branch has a pull request, the box also shows its checks: *$0.42 | ◐ 3/5*, and after the merge the
build on main. That works in a pane without an agent too. See [CI in the status box](developer-tools.md#ci-in-the-status-box)
for GitHub and Azure DevOps, the tabs and their keys.

Click the box to expand or collapse it. Right-click it for [what the agent changed](#what-did-this-agent-change).
When there is text under the box, from a full-screen program or a long line, the box stays on top and turns fully
opaque, so the text doesn't show through it on a translucent window. In a narrow pane it shows only the dot.

| Palette | Action (unbound) | |
|---|---|---|
| **Agent Status: Expand or Collapse** | `ToggleAgentStatus` | the focused pane's box |
| **Agent Status: Show or Hide** | `ToggleAgentStatusShown` | every pane's box, until erikterm quits |

`agent_status_box` sets how boxes start out: `"collapsed"` (the default), `"expanded"` or `"hidden"`.
While the agent waits for you, the box turns red and a soft red glow lies behind it in the pane's corner. The glow
stays behind the text and breathes slowly; with animations off it stays steady. When the agent moves on, the box and
the glow fade back together. With `agent_waiting_glow = "edge"` soft red light seems to reflect off the frame all round
the waiting pane instead: a brighter sheen at the window's edge (or the divider) and a faint wash that reaches about a
third of the way in, carrying on behind a notification bar. It comes in as a wave that spreads past where it rests and
settles back, then pulses a little deeper, mostly at the edge.

### Cost and context

The model, cost and context use come from `erikterm cli statusline` as Claude Code's (and
[Copilot CLI's](#github-copilot-cli)) status line. erikterm sets it up for you:

- When Claude Code or Copilot CLI runs in a pane without it, a bar offers to: *Set Up*, *Not Now* (not again until
  erikterm quits) or *Don't Ask Again* (for that agent; kept in `preferences.json` in erikterm's state folder).
  It never asks while the agent waits for you. `agent_statusline_offer = false` turns the offer off.
- **Set Up Agent Status Lines…** in the palette (action `SetUpAgentStatusLines`) shows both agents' state and asks first.
- `erikterm cli install-statusline` does it from a shell, without a running erikterm:

```sh
erikterm cli install-statusline                   # Claude Code and Copilot CLI
erikterm cli install-statusline --agent claude --dry-run   # only say what would change
erikterm cli install-statusline --uninstall       # take it out again, putting back your own
```

It changes `statusLine` in `~/.claude/settings.json` (or under `CLAUDE_CONFIG_DIR`) and leaves every other setting
as it was. A status line of your own keeps working inside erikterm's, through `--passthrough` (below). The first time
it changes a file it keeps a copy next to it, `settings.json.erikterm-backup`. A file with comments, or one that isn't
valid JSON, is left alone with the reason. The command names `erikterm` when that is on your `PATH`, else erikterm's
full path. A running agent may need a restart to pick the change up.

By hand, the status line is this, and it also prints a compact line (*Opus 5.5 · $0.42 · 38% ctx*) for your status bar:

```json
{ "statusLine": { "type": "command", "command": "erikterm cli statusline" } }
```

To keep your own script, use `erikterm cli statusline --passthrough 'bash ~/.claude/statusline-command.sh'`. It gets the
same JSON, and what it prints (colours and glyphs included, so a prompt theme looks as before) is the
status line. The command runs under `/bin/sh`, on Windows under `cmd.exe`. Outside erikterm the command just prints.
On Windows the agents run the whole status line under `cmd.exe` too, so the wrapped command goes in double quotes, with
`\"` for a quote inside and a `^` before `&`, `|`, `<`, `>` and `^` where `cmd.exe` would see them outside quotes
(set-up does this for you). `cmd.exe` expands `%VARIABLES%` in it twice: once for erikterm, once for your command.

### Status line presets

Without anything else set, `erikterm cli statusline` prints the plain line above. A `[statusline]` table in
erikterm.toml draws it in one of the [shell prompt](prompt.md)'s presets instead, in the colour scheme's ANSI colours.

**With the table and no `segments`**, the line is where the agent works, then the weekly limit as dim text:

```
 ~/Repository/erikterm   main  ~2  󰪮 11.0.100  󰎙 26.10.0   7d 55% · resets Fri
```

The weekly limit is there only for agents that report it (Claude Code on Pro and Max plans). With nothing to show, the
line is the plain one.

**Other presets:**

- `compact`: that plain line, always.
- `full`: adds the changes, the model with its effort, the context with a bar, and the prompt cache and weekly limit as
  pills:

```
 ~/Repository/erikterm   main  ~2  +12 -3  󰪮 11.0.100  󰎙 26.10.0  Opus 5.5 · medium   210K/400K ▰▰▰▰▰▱▱▱▱▱ 53%    59m/1h · 99% hit    56% 
```

The segments, their order and their look are set as for the prompt:

```toml
[statusline]
preset = "powerline"    # "powerline", "chevrons", "pills", "plain", "compact" or "full"
segments = ["path", "git", "dotnet", "node", "weekly"]
caps = "round"          # "round", "sharp" or "none"
glyphs = "nerd"         # or "plain" for a font without powerline symbols
fill = "soft"           # as the prompt's blocks; "solid": the full colour

[statusline.segment.weekly]
style = "pill"          # "block", "plain" or "pill"
color = "yellow"
```

| Segment | Shows |
|---|---|
| `model` | the model and the reasoning effort when the agent reports one (*Opus 5.5 · medium*) |
| `context` | context use: tokens, a bar of 10 cells and the share (*210K/400K*, the bar, *53%*). Green below 50%, yellow below 80%, red from there. Claude Code counts the share of the window it compacts the conversation at, which can be smaller than the model's; the size shown is that one, worked out from the tokens and the share |
| `cost` | the session's cost (*$3.90*); for Copilot CLI the estimate and its AI credits (*~$0.42 · 42 credits*) |
| `cache` | Claude Code's prompt cache: the time it has left of its lifetime, the share of the last answer's input read from it (*59m/1h · 99% hit*). Read from the end of the session's transcript; a figure that isn't known is left out. Red once it has expired |
| `weekly` | the seven-day limit: *7d 55% · resets Fri* as text (the time when it resets within a day); *56%* in its level's colour as a pill |
| `limits` | all usage windows Claude Code reports (*5h 42% · 7d 55%*) |
| `path`, `git`, `diff`, `dotnet`, `node`, `az`, `angular`, `agents`, `aspire` | the agent's folder, as in the [shell prompt](prompt.md#what-it-shows) |

Each segment takes `style` and `color`, as in the prompt (`align` is the prompt's only). The `cache` segment is a pill
and `weekly` plain text unless set otherwise (in `full`, `weekly` is a pill).

Inside erikterm the running instance draws the line, with the git state it keeps anyway: with soft blocks like the
prompt's, and under Claude Code on more rows when it is wider than the pane. Elsewhere `erikterm cli statusline` draws
it itself, on one row and with solid blocks. `--passthrough` is unaffected: your own command's output is the line.

The status line also reports the session id that [Resuming coding agents](sessions.md#resuming-coding-agents) uses,
and [Agent Sessions…](sessions.md#browsing-past-sessions) shows each session's recorded cost next to it.
Claude Code and GitHub Copilot CLI don't need it for that: erikterm finds their session on its own.

### Agent usage

**Agent Usage** (palette; the `AgentUsage` action, unbound by default) shows, from what the status line reports:

- **Usage limits**: your 5-hour and 7-day windows (and a gateway's spend limit) as bars, with when each resets.
  Claude Code reports them only on Pro and Max plans, after the first answer of a session; until then the panel says so.
- **Cost**: what agents spent today, in the last 7 days and this month (the calendar month so far, in local time), with
  how long they worked (time waiting for the model), how many sessions spent something (one that ran on several days
  counts once; left out while erikterm only has a number per day) and a bar per day of this month, with what was spent
  above each, shortened (*$1.2k*) when the bars are too narrow for it in full. `Tab` switches the bars and *By model* to
  today or the last 7 days (the last seven days' bars) and back. Once anything was spent last month, a dim
  *Last month* line shows that month's total.
- **By model**: once a model was recorded this month, what each agent's models cost this month, today or the last 7
  days (`Tab` or a click on the section's title picks the next; the title says which: *By model · this month*). Each
  agent that spent anything then has a bold line with its total (*Claude Code · $12*, *Copilot CLI · ~$0.40*), and under
  it a line per model: its colour swatch, its name, a bar for its share of what was spent, and what it
  cost (*~$1.20*), the most expensive first. A Claude model that Copilot CLI ran is listed under Copilot CLI.
  What was spent in sessions whose models erikterm doesn't know is on a last line, *Unknown model*, so the section adds
  up to the period's cost. See
  [Usage per model](#usage-per-model).
- **Running agents**: each one's model, session cost and context use. The agent of the pane you opened the panel from
  comes first, then the others in that window. When they don't all fit, the title says how many more there are.

Point at a usage window, a cost line, a day bar, a model (with several profiles) or an agent, or pick one with the arrow keys, to see its
amounts: a window's exact reset time, a day's sessions and working time, an agent's context in tokens. A click
outside the panel closes it, as do Esc and Enter.

**More than one Claude Code profile.** If you keep two subscriptions apart with `CLAUDE_CONFIG_DIR` (say `~/.claude`
and `~/.claude-work`), erikterm tells them apart on its own: the status line command inherits the variable. Each
profile gets a colour (the scheme's accent for the default one) and is named after its folder (*claude*,
*claude-work*). Its usage windows are listed under its name, its share of each day is stacked in its colour, its
agents get a dot, and the details of a cost line or a day say what each profile spent. *By model* stays one list: the
thin line under a model's bar is the main profile's part (the default one), and pointing at the model says what each
spent. `p` lists the models per profile instead, and back. Each profile's `settings.json` needs the
`erikterm cli statusline` status line. Which profile spent what also comes from the folder a transcript is in
([Totals from the agents' own files](#totals-from-the-agents-own-files)), so days from before erikterm kept profiles
have it too; what neither says shows as *not by profile*. With one profile the panel names none.

**More than one Copilot CLI account.** Copilot bills the GitHub account, so its spending is kept per account: *copilot ·
octo-cat*. erikterm reads the account Copilot is signed in to from `config.json` in its folder (`COPILOT_HOME`, else
`~/.copilot`), which `/login` and `/user` set, whether you keep a second account in its own `COPILOT_HOME` (say
`~/.copilot-work`) or switch accounts with `/user`. It reads nothing else from that file. When it can't tell (an older
Copilot, or no account), the spending is kept as *copilot*. Two Copilot sessions from one folder on different accounts
both count toward the account the folder last switched to.

**Agent Usage Settings…** (palette, `AgentUsageSettings`; or `s` in Agent Usage) lists every profile erikterm has seen
and lets you give each a name and a colour: type to rename, `←`/`→` to go through *Auto* and the scheme's colours
(named, so they follow the theme), `Delete` to go back to erikterm's own. Changes apply at once and are kept in
`preferences.json` next to the usage file, not in your config.

**What automations cost.** The agents in tabs a [scheduled run](#scheduled-agent-runs) opened (the ones with the robot)
report under the automation's name, for as long as that tab lives, so fixing something by hand in it after the run
counts too. Agent Usage then shows:

- in each day's bar, the automations' part as stripes at the bottom; pointing at a day splits it into *by hand* and
  *automations*, and each automation;
- an **Automations** section, most spent this month first: per automation a sparkline of its last 14 days (a day over
  twice its usual in red) and the last 7 days' cost. Pointing at one shows today, the last 7 days and this month with
  their runs, last month, the average run and how the last run went.

`c` switches the section to **cards**: per automation its schedule and agent, this month's cost, its last 12 runs as
squares (green done, yellow it waited on you, red it failed, the agent exited or the tab was closed), runs and average,
and this month against last. The choice is kept in `preferences.json`. Up to four automations are shown.

When a usage window reaches 80% and again at 95%, erikterm tells you once per window (with several profiles, naming
the profile): in the [notification bar](notifications.md) (and on the desktop when you are away), and as a toast when
you're looking at that agent's pane.

To pick up an earlier session, **Agent Sessions…** (palette, `AgentSessions`) lists past Claude Code and Copilot CLI
sessions of the focused pane's repository and resumes one in a split or a tab: see
[Browsing past sessions](sessions.md#browsing-past-sessions).

The daily totals are kept in `~/.local/state/erikterm/agent-usage.json` (on Windows `%LOCALAPPDATA%\erikterm`), readable
only by you, for 13 months (400 days), so last month is always whole. It holds one record per day (with each profile's
and each automation's share of it), so it stays small. An automation's last 24 runs are kept with it in
`automations.json`.
A session's cost is a running total, so erikterm remembers each session's last total for 35 days and adds only what is
new: a session resumed later, even after erikterm restarted, isn't counted twice. A forked session starts with the
total of the session it came from, which erikterm doesn't count again (it reads that from the transcript), and a
resume that brings back a slightly older total adds nothing. A session open in two panes at once has a
total in each, and each pane's is counted on its own. A total that fell to near zero started again. Claude Code's costs are its own estimate at list price, not your bill. Each day also keeps what each agent's models cost
(only while there is anything, so a day without it is written as before). Delete the file to start over.

#### Totals from the agents' own files

The status line only tells erikterm about agents that run in one of its panes, and an older version counted a forked
session twice. So Agent Usage doesn't rely on the saved totals alone: when you open it, erikterm also reads the files
the agents keep and shows what they say for every day they hold everything for.

- **Claude Code**: each transcript (`~/.claude/projects/*/*.jsonl`) records the session's running cost, durations and cost
  per model. What a session spent is what those totals grew by. Claude Code may write them only when the session ends, so
  what the status line saw it spend on earlier days counts on those days. A fork's carried-over total isn't counted
  again, and a total that fell to near zero started again, as in the totals above.
- **Copilot CLI**: each model call in `~/.copilot/session-state/*/events.jsonl` has its AI credits, counted as the status
  line does (a credit is a cent) on the day of the call; its time is the model calls' time.
- A session counts once, also when its project was renamed and the agent's folder for it moved or has links to it.
- Every profile's folder is read: `~/.claude-*` and `~/.copilot-*` next to the default ones.
- So an agent you ran in another terminal counts too, and so does a day erikterm wasn't running.
- A day older than the oldest file is left as it is: the agent may have cleaned up what it came from (Claude Code
  keeps transcripts for 30 days unless told otherwise). What was read from a file stays even when the file is gone. A
  session erikterm saved a total for whose file is gone, or has no cost in it yet, keeps that total and its models, on the
  days it was seen spending. For what an older erikterm saved, those days are an estimate.

The first time, reading a month of transcripts takes a few seconds (gigabytes of them): the panel shows the saved
numbers with a blue *updating…* next to Cost, then switches to the files' when they are read. What was read is kept in
`agent-usage-index.json` next to the totals, with how far each file was read, so after that only what the agents added
since is read: opening the panel is as quick as before. Delete that file to read everything again. The numbers are
estimates.

`erikterm cli rebuild-usage` writes those numbers into `agent-usage.json` itself, for the days you ask for. It needs no
running erikterm, so it works on any machine:

```sh
erikterm cli rebuild-usage              # show the last 30 days, saved against rebuilt; changes nothing
erikterm cli rebuild-usage --days 14    # a different number of days (up to 400)
erikterm cli rebuild-usage --apply      # replace those days, keeping a copy of the file next to it
```

An erikterm that is running keeps what it adds meanwhile.

### Usage per model

Coding agents switch models within a session: Claude Code runs subagents on Haiku or you switch with `/model`, and
GitHub Copilot CLI's Copilot Fusion (auto mode) picks a model for each turn. erikterm reads what each model did from
the agent's own files, the session's transcript (Claude Code, its subagents' included) or `events.jsonl` (Copilot CLI),
for the session the pane runs. It reads only what was written since the last time, in the background: every few seconds
while the agent works, less often otherwise. The message content is skipped, never kept.

- **Claude Code** records tokens per model, not cost. erikterm splits the session's cost from the status line over its
  models in proportion to what each model's tokens cost at Anthropic's list prices (cache reads, and 5-minute and
  1-hour cache writes, each at their own), so the shares add up to the session's cost. Without the status line, the
  list price itself is shown. A day's *By model* splits what was spent that day in proportion to what each model grew
  by. A model the price table doesn't know is priced as the current Opus.
- **GitHub Copilot CLI** records each model call's AI credits, so each model's estimated cost comes straight from
  there (*MAI Code 2 Flash · ~$0.05*).

Every per-model cost is an estimate and is marked with `~`. Each model has a colour from the colour scheme's ANSI
colours, the same in every view: Claude's families their own (Sonnet blue, Opus magenta, Fable yellow, Haiku green),
other models one of cyan, orange, pink, lime (mixed from the scheme's colours) and red, each its own until they are all
taken. Agent Usage names each model as its agent does (*GPT-5.4*, *Claude Sonnet 5.5* under Copilot CLI). The status box shows the pane's session, the
[session details](sessions.md#browsing-past-sessions) any past session, and Agent Usage's *By model* the days
erikterm recorded. Those are recorded only for sessions whose status line reports to erikterm, the same as the cost
totals, so the models of a day add up to that day's cost.

### GitHub Copilot CLI

Copilot CLI has a status line of its own that takes the same command, and erikterm sets it up the same way: the bar
when Copilot runs without it, **Set Up Agent Status Lines…**, or `erikterm cli install-statusline --agent copilot`. It
goes in `~/.copilot/settings.json` (or under `COPILOT_HOME`), and Copilot CLI 1.0.121 needs no feature flag for it.
By hand:

```json
{ "statusLine": { "type": "command", "command": "erikterm cli statusline" } }
```

To keep a status line script of your own, use
`erikterm cli statusline --passthrough 'bash ~/.copilot/statusline.sh'`. Copilot runs the command when its state
changes, under `/bin/sh` and on Windows under `cmd.exe` (see the quoting [above](#cost-and-context)); `copilot help
config` lists the other `statusLine` settings.

The status box and Agent Usage show context use as for Claude Code, and Agent Usage the model too.
Instead of a cost, Copilot reports AI credits (usage-based billing). erikterm shows them as an estimated cost, marked
with `~` (*gpt-5.4 · ~$0.42 · 38% ctx*), and adds it to the daily cost totals like Claude Code's. Premium-request
billing, which older annual plans still use, isn't supported: such a session shows no cost.

The estimate assumes that one AIU in Copilot's status line is one AI credit, at $0.01 a credit. GitHub doesn't document
these fields, so it is a guide, not your bill. Copilot reports no usage windows, so Usage limits stays empty for it.

Copilot's cost per model comes from the session's `events.jsonl` (in `~/.copilot/session-state`, or under
`COPILOT_HOME`): see [Usage per model](#usage-per-model). After Copilot Fusion switched to another model, the expanded
status box shows its last switch (*Fusion → GPT-5.4 · 09:12*), and the session details list the last few under
*Switches*.

## Staying awake while agents work

The computer doesn't go to sleep by itself during an agent's turn, so a long one is still running when you come back.
The screen turns off and locks as usual. A minute after the last agent is done, the computer may sleep again.

```toml
stay_awake = "plugged-in"    # not while on battery (default); "always": also on battery; "off"
```

- An agent that waits for your answer doesn't keep the computer awake. Neither does one that has printed nothing for half
  an hour, or that has been at one turn for eight hours.
- It needs `agent_status`, and only sees agents in erikterm's own panes.
- Linux: through `systemd-inhibit`, which has to be there. While an agent works, *Suspend* in a menu may be refused too
  (`systemctl suspend -i` does it anyway, and `systemd-inhibit --list` shows who is asking); closing a laptop's lid still
  suspends, unless logind is set up otherwise. macOS: `caffeinate`. Windows: the system's own request.

## Sending text to an agent

**Send to Agent…** (palette, `SendToAgent`, or *Send Selection to Agent…* in the context menu) pastes the selection,
or a prompt you type, into an agent in any window. `Enter` jumps there so you can finish it; `Ctrl+Enter` also
presses Enter and keeps you where you are.

**Send Command to Agent…** (palette, `SendCommandToAgent`, or *Send to Agent…* when you right-click a command's mark in
the gutter) does the same with a whole command: its command line, exit status, folder and output. Of a long output it
sends the end, at most 200 lines. Read it before you press Enter: output can hold secrets, or text that tells the agent
what to do.

A pull request's failed checks go to the pane's agent from its [status box](developer-tools.md#sending-ci-failures-to-the-agent):
`s` in the expanded box, **CI: Send Failures to Agent** in the palette, or **Send to agent** on the *CI failed* toast.
erikterm reads the failed logs, shows the message with its line count, and sends it on `Enter`.

## Teaching agents to use panes

A coding agent in an erikterm pane can open a split for a dev server, read what it prints and close it again, through
[`erikterm cli`](scripting.md#erikterm-cli). It has to know that it can. erikterm teaches it with a *skill*, a small file
the agent reads when a task calls for it:

- When an agent runs in a pane without the skill, a bar offers to add it: *Install*, *Not Now* (not again until erikterm
  quits) or *Don't Ask Again* (for that agent; kept in `preferences.json` in erikterm's state folder). It never asks while
  the agent waits for you, for an agent in a container or over ssh, or right after the
  [status line offer](#cost-and-context): then it waits for an agent you start later. `agent_skill_offer = false` turns
  the offer off.
- **Set Up Agent Skills…** in the palette (action `SetUpAgentSkills`) shows which agents have it and asks before adding or
  updating it. **Remove Agent Skills…** (`RemoveAgentSkills`) takes it out again; it is there when a skill is installed.
- `erikterm cli install-skill` does it from a shell, without a running erikterm:

```sh
erikterm cli install-skill                   # shows the file and where it goes, then asks
erikterm cli install-skill --agent claude    # or codex, copilot, gemini, droid; without it, all of them
erikterm cli install-skill --dry-run         # only show
erikterm cli install-skill --uninstall       # take it out again
```

`--yes` skips the question, for scripts.

| Agent | File |
|---|---|
| Claude Code | `~/.claude/skills/erikterm/SKILL.md`, or under `CLAUDE_CONFIG_DIR` |
| Codex, Copilot CLI, Gemini CLI, Droid | `~/.agents/skills/erikterm/SKILL.md`: one file they all read, so adding or removing it for one does it for all |

It works in all your projects. OpenCode reads both folders, so either file covers it. Claude Code and Codex notice a new
skill by themselves; in a Copilot CLI or Gemini CLI session that is already running, enter `/skills reload`.

The file only says when to use erikterm (inside one of its panes) and to run `erikterm cli skill`, which prints the full
guide. The guide is part of the program, so after an update it matches the new version. Run it yourself to see
what agents are told: open few panes and reuse them, give the focus back, close what they opened, and leave your other
panes alone unless you ask.

The skill gives an agent no new rights. [`remote_control`](scripting.md#who-may-read-and-type-into-a-pane) still decides
which panes it may read and type into, and the agent's own permission prompts stay as they are. With
`remote_control = "off"` the commands can't work, so erikterm neither offers the skill nor lists it in the palette, except
to remove it.

erikterm replaces or removes the file only as it wrote it. If you changed it, or the file or its `erikterm` folder is a
link, it is left alone, and erikterm says so. When the `skills` folder or the one above it is a link, erikterm follows it
and shows where it leads before it asks. If a new erikterm needs another text in the file, it updates an unchanged one by
itself when the agent next runs, unless the offer is off.

## Running commands where you can see them

An agent can run a build, the tests or a dev server in a pane next to its own instead of out of sight, and still get
the real exit status. An agent with [erikterm's skill](#teaching-agents-to-use-panes) does this for commands that take
longer than about ten seconds. If yours forgets it, or has no skill, say it in its instructions file, for example:

```text
Run tests and builds with: erikterm cli run --wait -- COMMAND
Start servers with: erikterm cli run -- COMMAND   (prints a pane id)
and wait for them with: erikterm cli wait --pane-id ID --text "ready" --timeout 30s
Read a pane's output with: erikterm cli get-text --pane-id ID
```

The pane closes by itself after success and stays after a failure ([both can be changed](scripting.md#run-and-wait)). An agent, its subagents included, has one such pane on
screen at a time; what it runs next to that shows as a pill below the agent's pane, and a click opens it. The runs of an
agent-team teammate that is a pill itself stay hidden with it. [Scripting](scripting.md#run-and-wait) has the
details and the exit statuses.

### A todo list beside the agent

For a longer task an agent can keep its steps in a pane next to its own: what is done, what it works on and what waits
for you. An agent with [erikterm's skill](#teaching-agents-to-use-panes) does so for a task of
three steps or more, or when you ask it to *show a todo list*. You can hide or close the list yourself, from the palette or
with `M` and `Esc`. [Scripting](scripting.md#todo) has the format.

The list also keeps what you should review: links and files you open with a click and tick off. An agent can put a web page
with questions there too. Your answers go back to it when you press *Send to agent*: see [ask](scripting.md#ask).

## What did this agent change?

Each time an agent starts a turn (it goes from idle or done to working), erikterm records the files of the pane's git
working tree in the background: tracked files with their uncommitted changes, and untracked files that aren't ignored.
So the files you changed before the turn don't count as the agent's.

| Palette (focused agent pane) | |
|---|---|
| **Show What This Agent Changed** | opens a `changes: Claude` tab: the turn's files on the left, side by side on the right, the turn's start against the working tree now |
| **Show What This Agent Changed Since the Turn Before** | the same, over its last two turns |
| **Undo This Turn…** | puts back the files the turn changed |

Right-clicking the agent's status box offers the same three. The changes tab is the [branch review](compare-and-merge.md#reviewing-a-branch)
with the branch parts off: `]`/`[` steps through changes, `r` refreshes, and `a` and `s` comment and send the comments
back to the agent. From a shell it's `erikterm review --turn <tree>`. The branch review (**Git: Compare with main**)
also shows the review threads of the branch's GitHub pull request, and `s` sends them to the agent with your own
comments (see [Pull request comments from GitHub](compare-and-merge.md#pull-request-comments-from-github)).

**Undo This Turn…** first asks on the info bar, listing the files (*Undo this turn's 3 files? restore a.txt,
gone.txt · delete new.txt*), and waits for **Undo**. Files the turn changed or deleted go back to how they were when it
started; files it added are deleted. Only those files: anything else, the index (what's staged), branches and commits
stay as they are, so a commit the agent made stays too, and nothing is forced. It is refused while the agent is still
working or waiting.

Good to know:

- The snapshot is taken when erikterm sees the turn start: with Claude Code and Codex (which report their state) that's
  when you send the prompt; for agents recognised from their screen it can be a moment later.
- Ignored files (`.gitignore`) aren't recorded, so changes to them don't show and aren't undone.
- Outside a git repository the palette entry says *not a git repository* and does nothing.
- Snapshots are git trees under `refs/erikterm/turns/`, so `git gc` keeps them; the last five per pane are kept and
  they're removed when the pane closes. Refs left by an erikterm that crashed are removed the next time a turn starts in
  that repository. They never appear in `git log`, `git branch` or `git status`.

## New Agent Worktree

`Ctrl+Shift+G` (*New Agent Worktree…*) starts an agent on a new branch in a new git worktree of the focused pane's
repository.

| Field | |
|---|---|
| **Prompt** | What to do. Empty just opens the agent. `#123` starts from an [issue or pull request](#from-an-issue-or-pull-request). |
| **Agent** | Claude Code, GitHub Copilot, Codex, or a `[worktree_agents.NAME]`, if on `PATH`. `Tab` cycles. |
| **Model** | *default* (no flag: the agent's own choice) or one of the agent's `models`. `Tab` or `←` / `→` cycle it while the row has the focus. Claude Code offers sonnet, opus and haiku; GitHub Copilot auto, claude-sonnet-5.6, claude-opus-5.6, claude-sonnet-5.5, claude-opus-5.5, gpt-6.3-astra, gpt-6.2-sol and gemini-4-neon. Hidden when the agent has none. |
| **Effort** | *default* or one of the agent's `efforts`, the same way. Claude Code offers low, medium, high, xhigh and max (`--effort`); GitHub Copilot low, medium, high and xhigh (`--reasoning-effort`; which ones work depends on the model). Hidden when the agent has none. |
| **Arguments** | Extra arguments for this launch (`--model "x y"`). The label turns yellow with a warning when they bypass permission checks. |
| **Branch** | Made from the prompt, or a name like `floating-boat-lift-a23fd`. |
| **Base** | The default branch. Not fetched first. |

The command line under the form shows the flags the Model and Effort fields add (`claude --model opus --effort high
-- '…'`). The form remembers each agent's last model and effort, as it remembers its arguments; a choice that is no
longer offered falls back to *default*.

`Enter` creates it and switches to it; `Ctrl+Enter` creates it in the background and keeps the form open;
`Alt+Enter` opens it in a split instead of a tab (or the other way round); `Ctrl+Alt+Enter` does both; `↑` / `↓`
move between fields; `Esc` cancels. The form shows the exact command first, and git's message if it fails. An
existing directory or branch stops it.

The new tab gets a color of its own and runs `git_worktree_setup` (if set), then the agent, then your shell. If the
setup fails, the agent doesn't start. The prompt is for that one launch: *Restart Pane* and a restored session give
you a shell in the worktree. On Windows, agents installed with npm are offered too (see below).

```toml
git_worktree_dir = "../{repo}.worktrees/{name}"   # relative to the main worktree; ~/ works
git_worktree_setup = "pnpm install"               # or a table per repository name, "*" for the rest
worktree_open_in = "tab"                          # or "split"

[worktree_agents.claude]
args = ["--verbose"]                              # fills the Arguments field

[worktree_agents.copilot]
models = ["auto", "gpt-6.2-sol"]                  # replaces the built-in choices; model_flag stays "--model"

[worktree_agents.aider]                           # your own agent: name, command, args, prompt_args, models, …
command = "aider"
prompt_args = ["--message", "{prompt}"]           # how it takes a first prompt; [] when it can't
models = ["sonnet", "gpt-4o"]
model_flag = "--model"                            # the value follows the flag; "--model=" joins it on
efforts = ["low", "high"]
effort_flag = "--reasoning-effort"                # model_flag = "" hides a built-in agent's Model field
```

Each choice is passed as one argument: it can't hold spaces or start with `-`. Copilot's built-in models are a short
list; its models change with the service, and `copilot help config` lists the ones your version takes.

Flags aren't translated between agents; a wrong one fails visibly in the pane.

### npm-installed agents on Windows

`npm install -g @github/copilot` (or Codex, Gemini CLI, …) puts three launchers in npm's folder (`%APPDATA%\npm`):
`copilot.cmd`, `copilot.ps1` and a `copilot` script for Git Bash, but no `copilot.exe`. A `.cmd` runs through
`cmd.exe`, which would read the prompt again as a command line: a `&`, `|`, `%` or quote in it could cut it short or
run something else. So erikterm doesn't run the `.cmd`: it reads it (never runs it) and, when it is the launcher npm
wrote, starts what that would start, the `node.exe` beside it or else the one on `PATH`, with the package's script and
your arguments exactly as they are. This holds for New Agent Worktree, `erikterm cli new-worktree`,
[scheduled runs](#scheduled-agent-runs), resuming a session, and any pane command that names an npm-installed program.
Node has to be a `node.exe` (a `node.cmd` wrapper isn't used). A `.cmd` that npm didn't write isn't offered as an
agent.

### From an issue or pull request

Type `#123` at the start of the prompt to start from GitHub issue or pull request 123. erikterm looks it up with
`gh` a moment after you stop typing, or when you press `Tab`, move to another field or press `Enter`. A spinner shows
while it looks, then a line under the prompt such as `✓ #123 Crash when the config file is empty`. Text after the
number stays: `#123 and also add a test` adds "and also add a test" to the end of the prompt.

- **An issue** fills the prompt with `Fix #123:`, the title and the body. The body is cut at 1,500 characters, and
  its line breaks become spaces, since the prompt is one line. The branch becomes `123-crash-when-the-config-file-is-empty`,
  unless you typed one yourself.
- **A pull request** checks out its branch instead of creating a new one, so the Base field doesn't apply. erikterm
  fetches the branch from the remote that points at the pull request's repository, then checks it out in the new
  worktree, tracking that remote, so a push updates the pull request. A local branch with that name is used as it is.
  Pull requests from forks aren't supported: use `gh pr checkout` for those.

If `gh` isn't installed or signed in, the repository has no GitHub remote, or there is no such number, a quiet line
says so and the prompt stays as you typed it. `Enter` then launches it as it is. erikterm runs only `gh api
repos/{owner}/{repo}/issues/N` and, for a pull request, `gh pr view N`. It never reads gh's token.

## Scheduled agent runs

An `[[automation]]` starts an agent on a schedule: when it is due, erikterm does what New Agent Worktree does, with a
new worktree and branch from the repository's default branch and the agent with your prompt in a **background tab**.
The notification bar says when the agent waits for you, finishes or exits, and the Agents list (`Ctrl+Shift+A`)
has an **Automations** section with each one's schedule, next run, last run (when, how it went, and its cost when
the agent reports one) and whether it is enabled.

**Runs happen only while erikterm is running.** erikterm is not a background service: nothing runs while it is closed
or the computer sleeps. A run missed that way is not made up when erikterm starts again: the list shows
*missed* with its time, and the next run is the next one on the schedule. With `catch_up = true` the latest missed
run happens once, 30 seconds after erikterm starts or the computer wakes (never one per missed slot). A run that is still going (or waiting for
you) when the next one is due skips that one, with a notification, so runs of one automation never overlap, also
across erikterm processes.

```toml
[[automation]]
name = "nightly-deps"                    # letters, digits, . _ -; part of the branch name
schedule = "weekdays 07:30"
repo = "~/src/shop"                      # an absolute path or ~/…
agent = "claude"                         # claude, copilot, codex or a [worktree_agents.NAME]
prompt = "Update the dependencies, run the tests and summarise what changed"
branch_prefix = "auto/{name}-{date}"     # optional; this is the default
model = "sonnet"                         # optional, as the form's Model field
effort = "medium"                        # optional, as the form's Effort field
enabled = true                           # optional
prompt_input = "type"                    # optional: "type" (default) or "argument"
profile = "~/.claude-work"               # optional: CLAUDE_CONFIG_DIR (Claude Code) or COPILOT_HOME (Copilot CLI)
skip_above = 80                          # optional: skip while a usage limit is at 80% or more
max_cost = 2                             # optional: stop a run that costs $2 or more
max_cost_month = 30                      # optional: no runs once this month's cost reaches $30
cleanup = true                           # optional: remove a run that changed nothing
when_over = "skip"                       # optional: "wait" runs it once the limit is below skip_above
catch_up = false                         # optional: run a missed slot once, after erikterm starts or the computer wakes
on_change = "none"                       # optional: "push" or "draft-pr" for a run that changed something
```

| Key | |
|---|---|
| `name` | Required. Up to 48 letters, digits, `.`, `_` and `-`. |
| `schedule` | When it runs; see below. Required unless it has a `trigger`. |
| `trigger` | `review-requested`: a run for each new pull request in this repository that asks for your review; `assigned`: for each issue newly assigned to you. See *Triggers* below. Default: none. |
| `repo` | Required. The repository's directory. It must exist and be a git repository when the run starts, else the run is skipped with a notification. |
| `agent` | Required. The agent's key, as in the form. It must be on `PATH`. |
| `prompt` | The agent's first prompt; a multi-line TOML string works. Required unless `prompt_file` is set. |
| `prompt_file` | A markdown (or text) file holding the prompt instead: `prompt_file = "prompts/telemetry.md"`. A relative path is relative to the folder of your config file (so `~/.config/erikterm/prompts/telemetry.md`); an absolute path or `~/…` works too. It is read when each run starts, so an edit counts from the next run without a reload; the variables below work in it. When it is missing, empty or can't be read, the run is skipped and the notification says which file. |
| `branch_prefix` | The branch: `{name}`, `{date}` (2026-12-07) and `{time}` (0730) are filled in. Without any `{…}` it is a prefix: `bots/` gives `bots/nightly-deps-2026-12-07`. A taken name gets `-2`, `-3`, …. Default `auto/{name}-{date}`. |
| `model`, `effort` | Passed with the agent's `model_flag` / `effort_flag`, as the form does. Default: none. |
| `enabled` | `false` keeps it in the list without running it. Default `true`. |
| `prompt_input` | `type` (default): start the agent on its own and type the prompt into its input box, as you would, once it is ready: it runs in the foreground, asks nothing, and its screen has been still for a moment. This works with every agent, also one without `prompt_args`. If the agent asks something first (trusting the folder, signing in), nothing is typed: you get the usual *is waiting* notification, and the prompt goes in once you've answered. An agent that shows no input box within 3 minutes ends the run with *prompt not sent*, its tab left open. `argument`: pass the prompt on the command line with the agent's `prompt_args`, as New Agent Worktree does. |
| `profile` | The agent's folder for the run, for a second subscription: Claude Code starts with `CLAUDE_CONFIG_DIR` set to it, GitHub Copilot CLI with `COPILOT_HOME`, so it signs in, bills and counts toward the limits of that profile (Agent Usage shows it as that profile or account). An absolute path or `~/…`. Other agents can't take one: the run fails and says so. Default: the agent's own. |
| `skip_above` | A percentage, 1–100: when a run is due and the profile's 5-hour or weekly window (as its status line last reported it) is used that much or more, the run is skipped. The notification says so once, not every slot while it stays over. Default: never skipped for this. |
| `max_cost` | Dollars: a run whose cost reaches this is stopped (Esc to the agent), marked *stopped* with an urgent notification, and its tab is left open. Needs an agent that reports its cost (Claude Code's status line). Default: no limit. |
| `max_cost_month` | Dollars: once this automation's runs have cost this much in the calendar month, a running run is stopped as with `max_cost` and the next ones are skipped until the month ends. Default: no limit. |
| `cleanup` | A run that ends **done** (or with the agent exited) and changed nothing (no changed or new file in its worktree, no commit that isn't on another branch) is removed 20 seconds later: its tab closes, `git worktree remove` and the branch are deleted, and the notification says *nothing to do*. Start typing in the tab within those 20 seconds and it is kept. A run that changed something, or needed you, always stays. `false` keeps every run. Default `true`. |
| `when_over` | `skip` (default): a run due while `skip_above` is reached is skipped. `wait`: it waits, and runs as soon as the window is below `skip_above` again (said once with a notification; the list shows *waiting*). One waiting run covers the slots that pass meanwhile; after 24 hours it is skipped after all. |
| `catch_up` | `true`: the latest slot missed while erikterm was closed or the computer slept runs once, 30 seconds after it starts or wakes. Default `false`. |
| `on_change` | For a run that ends **done** having changed something: `push` commits what it left uncommitted and pushes its branch to `origin`; `draft-pr` also opens a draft pull request with `gh` in origin's repository (never in the one a fork came from), titled with the agent's last message, with the prompt in its description, and the notification links to it. Start typing in the tab within 20 seconds and nothing is pushed. The repository's git hooks don't run for this commit and push; the hooks of your own git configuration do, and can refuse them (see `on_change_hooks`). A signed commit needs a key loaded in ssh-agent or gpg-agent, since nothing can ask for its passphrase; a refusal is said with an urgent notification and the tab stays. Default `none`. |
| `on_change_hooks` | Which git hooks the commit and push of `on_change` run. Default `false`: the repository's hooks don't run (`.git/hooks`, a `core.hooksPath` in the repository's own config, a husky folder in the worktree, a hook the repository's config names with `hook.….command`). The agent has just edited that tree unattended, and a hook script, or a file a hook reads (a lint or commit-message configuration), may be among what it changed: running it would let an agent that may only edit files run programs. Hooks from your own git configuration still run, and a refusal stops the commit or the push: when your global (or system) git config sets `core.hooksPath` to a folder outside the worktree, that folder's pre-commit, commit-msg and pre-push hooks are used, so a push guard you installed there holds for automations too. (If your own hooks call the repository's, those run with them.) `true`: git picks the hooks as it does when you type the command, the repository's included; for a repository whose hooks you rely on (a formatter, a commit-message check) and whose agent you would let run commands anyway. |
| `on_change_output` | `true`: the draft pull request's description also quotes the last 30 lines the agent's screen showed. Default `false`: nobody has read those lines before they are published. |
| `max_triggered_day` | For a `trigger`: at most this many runs start from it in a day (your local date). Further items that day are skipped, said once and logged with their link (`erikterm cli automation log`), and don't run later. `0`: no limit. Scheduled runs and Run Now don't count. Default `10`. |

**Schedules** are in local time:

| Schedule | Runs |
|---|---|
| `daily 09:30` | every day at 09:30; several times with commas: `daily 09:00,17:30` |
| `weekdays 07:30` / `weekends 10:00` | Monday to Friday / Saturday and Sunday |
| `mon,wed 18:00`, `mon-fri 08:00` | those days (three-letter or full names, ranges wrap round the week end) |
| `every 2h`, `every 30m` | counted from midnight: `every 2h` is 00:00, 02:00, …; at least every 5 minutes, at most every 24 hours |
| `30 9 * * 1-5` | a cron line: minute, hour, day of the month, month, day of the week, with `*`, lists, ranges, steps and names; also `@hourly`, `@daily`, `@weekly`, `@monthly`, `@yearly` |

When the clocks go forward, a time that doesn't exist that day runs as much later (02:30 becomes 03:30); when they go
back, a time that happens twice runs once.

**Prompt variables.** These are filled in when a run starts; any other `{…}` stays as you wrote it:

| Variable | |
|---|---|
| `{since}` | When the previous run started, as `2026-12-19T14:00:00+01:00`; 24 hours ago for the first run. *"Check for exceptions since {since}"* doesn't report the same ones every hour. |
| `{last_run}` | The same, as `2026-12-19 14:00`, or `never`. |
| `{last_result}` | How the previous run went: `nothing to do`, `done: Opened a draft PR`, `failed: …`, or `none`. |
| `{date}`, `{time}`, `{name}`, `{repo}`, `{branch}` | Today (`2026-12-19`), now (`14:00`), the automation, its repository, the run's branch. |
| `{item_url}`, `{item_title}`, `{item_number}`, `{item_repo}` | A triggered run's pull request or issue. |

**Triggers.** `trigger = "review-requested"` starts a run for each new pull request in the repository (its GitHub
remote) that asks for your review; `trigger = "assigned"` for each issue newly assigned to you. erikterm asks GitHub
through `gh` every 3 minutes while it runs. The items already there when it first looks don't start runs, nor do
those that arrive while it is disabled; each item runs once. With several new items they run one after the other.
`{item}` in `branch_prefix` is the item's number. A trigger and a schedule can be combined. The items are created by
other people, so their number isn't yours to choose: `max_triggered_day` (10 unless you set it) is the most runs a
trigger starts in a day, next to `max_cost_month` for what they may cost.

```toml
[[automation]]
name = "review"
trigger = "review-requested"
repo = "~/src/shop"
agent = "claude"
prompt = "Review {item_url}: check out its branch, run the tests, and write your findings as a review comment draft"
branch_prefix = "review/{item}"
```

An hourly check that only stays around when it finds something: with `cleanup` (the default) a run that changes
nothing closes its tab and removes its worktree, so you only see the runs with a fix to look at.

```toml
[[automation]]
name = "telemetry"
schedule = "@hourly"
repo = "~/src/shop"
agent = "claude"
prompt = "Look in Application Insights for new exceptions since {since}. If one needs a fix, fix it and commit; otherwise change nothing."
on_change = "draft-pr"
max_cost_month = 10
```

**For all automations** (top-level settings):

```toml
automation_max_running = 2           # at most 2 runs at once; a due one waits for room (0: no limit)
automation_quiet_hours = "22:00-07:00"  # scheduled runs in this range are skipped (not a trigger's or Run Now)
automation_on_battery = false        # skip scheduled runs while on battery
automation_digest = "08:00"          # one notification a day summing up the runs since the day before
```

Runs skipped for quiet hours or battery are logged but not announced. The digest comes at that time, or as soon as
erikterm runs after it that day, once across erikterm processes: *5 runs: 3 nothing to do, 1 opened a pull request,
1 done · 2 skipped · $0.84*, then a line for each pull request and failure.

A tab that a run opened has a **robot** before its title, also after the run is over. In it, **Automation: This
Tab's Run…** (palette) lists what the run was: the automation, agent, schedule, when it started, the branch and the
prompt, each copied when you pick it, with **Copy Prompt** and **Type Prompt Again** first to redo it by hand.

**The Automations tab.** Pick an automation in the Agents list, or **Automation: Open…** in the palette, for a tab with your
config file in your editor on the left (`$VISUAL`, `$EDITOR`, else Neovim) and all your automations on the right, with a
diagram of the chosen one: when it runs, what can hold it back, the agent and its prompt, and what happens to the work.
Save the file and the diagram follows. A mistake in the file is shown above it with its line, and the diagram stays as it
was. `↑` and `↓` choose another one, and Neovim goes along to it. While one runs, the step it is at lights up, with its
time and cost; click it, or press `Enter`, to go to its tab. **Automation: New…** adds an example to the config file,
switched off, and shows it there.

In the palette, **Automation: Run Now…** starts one at once (also a disabled one) and **Automation: Enable or
Disable…** turns one off or on until you change its `enabled` in the config. erikterm keeps the last run and these
choices in `automations.json` next to its other state (`$XDG_STATE_HOME/erikterm`, `%LOCALAPPDATA%\erikterm`).

**The run log.** Every run that ends, and every skipped one, is added to `automation-runs.jsonl` in the same folder,
one JSON object per line: the automation, when it was due, started and ended, how it went and why, its cost, agent,
profile and branch, whether it was cleaned up, the prompt, and the last lines the agent's pane showed (about 6,000
characters). Only you can read it; past 8 MB the older half goes. **Automation: Run History…** (palette) lists the
runs, newest first, and picking one lists its output, prompt, result, branch and cost, each copied when you pick it.

From a shell:

```sh
erikterm cli automation list                 # schedule, next and last run (--format json)
erikterm cli automation run nightly-deps     # run it now
erikterm cli automation disable nightly-deps # or enable, until enabled changes in the config
erikterm cli automation log                  # recent runs; works without a running erikterm
erikterm cli automation log nightly-deps --limit 5 --full   # with prompts and output
erikterm cli automation digest               # the last 24 hours in a few lines
erikterm cli automation diagram nightly-deps # it as a Mermaid diagram (agentflow), made from the config file
```

**Safety.** Automations run only from your config file: `--set`, `:set` and a launch handed to a running erikterm
can't add or change one (the four `automation_…` settings can only hold runs back), and `erikterm cli automation`
can only list, run, enable, disable and show them. The agent runs with the same permissions
as when you start it from the form: an automation can't answer its permission prompts, so set them up in the agent
itself if it should work unattended. A run's branch and worktree stay until you finish or clean them up, unless `cleanup` removed a run that changed nothing. `on_change` pushes only the run's own branch, and only after a
run that ended on its own and that you didn't take over, without running the repository's hooks (unless
`on_change_hooks`; the hooks of your own git configuration always run). Nobody is there to ask during a run, so it
commits only in a repository whose own git configuration is plain or that you trusted beforehand (a signing program
or an ssh command the repository names is reason enough not to), and only when the run's worktree is still the one
git made for it; otherwise nothing is committed and the run's log and notification say why
([Repositories erikterm asks about](developer-tools.md#repositories-erikterm-asks-about)). A trigger starts at most
`max_triggered_day` runs a day.

## Worktrees

`Ctrl+Shift+H` (*Git: Worktrees…*) lists the repository's worktrees with their branch, changes, ahead/behind, PR and
CI state, and agent.

| Key | |
|---|---|
| `Enter` | go to a tab in that worktree, or open one |
| `n` / `f` / `c` | New Agent Worktree / Finish / Clean up |
| `d` | open the Aspire dashboard |
| `r` | refresh |

**Ports.** Programs started in a worktree get `ERIKTERM_PORT_BASE` and `ERIKTERM_PORT_COUNT`: 20 ports between 23000
and 31999 that belong to that worktree, across restarts. They are set when the program starts; `cd` doesn't change
them. [Running Servers…](developer-tools.md#running-servers) lists which ports are in use, and in which tab.

**Aspire.** A running AppHost shows as an `aspire :PORT` pill in its row. To run AppHosts from several worktrees at
once, use `aspire run --isolated` (which also separates user secrets). A port a host process binds itself should come
from `ERIKTERM_PORT_BASE`.

## Finishing and cleaning up

**Finish Worktree** (*Git: Finish Worktree…*) shows the commits and files that would land on the default branch, and
whether they would conflict (needs git 2.38). Pick **Squash merge** (default), **Merge**, **Rebase** or **Open PR**
with `←` / `→`. For a squash, `Tab` edits the message and `Ctrl+Enter` runs it. The message is filled from the branch's
commits, without co-author lines naming a coding agent. If the main worktree is dirty, on another branch or
mid-merge, it stops and says why. Afterwards it offers to remove the worktree and branch.

**Clean Up** (*Git: Clean Up Worktrees…*) lists worktrees whose work has landed, including squash merges and merged
PRs. Worktrees with uncommitted changes, a running agent or an open tab are kept.

**Nothing runs without a confirmation** showing the exact commands. They run in a visible split, so hooks and signing
work, and a failed step offers **Retry**. Nothing is forced, except deleting a squash-merged branch, which is checked
again first. An agent still running in the worktree stops it.

While a repository is mid-merge, rebase, cherry-pick or revert, the bar under the tab bar says so
(*Rebasing 3/7 · 2 conflicts*) with **Next conflict**, **Continue** and **Abort**. See also
[Compare and merge](compare-and-merge.md).

```toml
git_conflict_check = true   # warn on a tab when the branch would conflict with the default branch
```

## How erikterm knows

1. **Program status:** Claude Code 2.1+ and Codex report their state directly. Your own programs
   [can too](#report-a-status-from-your-own-program).
2. **Hooks**, where that can't arrive (for example inside tmux): merge
   [`contrib/claude/hooks.json`](../../contrib/claude/hooks.json) into `~/.claude/settings.json`. It runs
   `erikterm cli set-agent-status --state waiting|working|done|idle|clear [--message TEXT] [--kind permission|question|auth] [--hook-input]`,
   which sets the state of its own pane and does nothing outside erikterm.
3. **Notifications:** an agent's notification or bell means "waiting". For Claude Code, pick *kitty* or *iTerm2* as
   the notification channel in `/config`.
4. **The screen:** each agent's own prompts and spinners.

Agent states aren't saved with the session.

### Report a status from your own program

Any program or script can say what it is doing by printing OSC 7501, the
[Program Status Protocol](https://www.superlogical.com/rex/docs/build/program-status) (revision 0.4). Its pane then gets
a dot and a status box, like an agent's:

```sh
text=$(printf 'Running the slow tests' | base64)
printf '\033]7501;app=nightly:state=working:progress=60:msg=%s\033\\' "$text"
./slow-tests.sh
printf '\033]7501;app=nightly:state=done\033\\'
```

| Key | Value |
|---|---|
| `state` | `idle`, `working`, `blocked` (needs you), `done` or `error`; `clear` takes the status away |
| `kind` | what `blocked` waits for: `permission`, `question` or `auth` |
| `progress` | 0 to 100, with `working` or `blocked` |
| `app` | the program's name: up to 32 letters, digits and `_ . + -` |
| `title`, `msg` | one line of text in base64, up to 192 and 2048 bytes |
| `id` | for a program with several tasks: the task this is about |

- Every report replaces the previous one with the same `id`, so repeat what should stay.
- Ids can be paths: `build/test` belongs to `build`. Clearing `build` clears `build/test` too, and a task without an
  `app` has the one of the task above it, or else of the report without an `id`.
- `working` and `blocked` end when the shell's prompt returns ([shell integration](shell-integration.md)) or the
  pane's program exits. `done` and `error` stay until they are replaced or cleared.
- A report with an invalid `id`, text with control characters (a line break, a tab) or a value that is too long is
  ignored completely.
- A pane keeps 64 tasks. After that, a new one replaces the one that was updated longest ago.
