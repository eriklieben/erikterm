# Sessions

erikterm saves your windows, tabs and panes and brings them back the next time it starts, so a restart doesn't cost
you your layout. To keep a tab's arrangement for later, with what each pane runs, save it as a
[project layout](layouts.md).

## What is restored

erikterm saves when it exits and shortly after the layout changes. The next start shows "Restored 3 tabs, 5 panes"
and brings back every window's tabs (order, active tab, the names you gave them), splits, zoomed and focused pane,
size, full screen and font zoom. Each pane gets a fresh shell in its directory (the one its shell reported, else the
foreground program's, such as a shell started from it, else its shell's), or the program it was running if that
program is in `restore_programs`. A reported directory counts when it comes from the pane's own shell or is where the
pane really is ([Your shell's key](shell-integration.md#your-shells-key)). A pane opened with a [profile](profiles.md) gets that profile again (a WSL
distribution comes back as WSL).

```toml
restore_session = true                                     # --no-restore skips it once; -e never restores
restore_programs = ["nvim", "btop", "htop", "less", "man"]  # run again when they were in the foreground
restore_scrollback_lines = 0                               # > 0: also keep the last N lines of each pane
```

A restored program runs with its saved arguments, never typed into a shell, and your shell takes over when it exits.
Command lines are only recorded for programs in `restore_programs`. On Windows they are recorded but not run again.

## Where it is saved

The session is in `~/.local/state/erikterm/session.json` (on Windows `%LOCALAPPDATA%\erikterm`), readable only by
you. A window started with another `--class` keeps its own `session-<class>.json`.

- A window you close is dropped from the session; quitting saves what's left.
- Exiting the last shell of the last window, rather than closing it, forgets the session.
- New windows (`Ctrl+Shift+N`) start fresh, and windows started with `-e` aren't saved.
- If two separate processes run, the one that saves last wins.
- The palette has *Save Session Now* and *Forget Saved Session* (which also stops this process from saving).

## Updating without losing your shells

When a new version of erikterm is installed while it runs (a package update replaces `/usr/bin/erikterm`, an install
script points `bin/erikterm` at a new build), the window you come back to says *erikterm was updated* with
**Restart** and **Later**. Restart switches to the new version while every shell, program and coding agent keeps
running: the same processes, the same windows, tabs and splits, the screen and scrollback as they were. Nothing
restarts by itself; Later hides the offer until the next update.

On Hyprland (0.55 and later) every window also goes back to its place: its workspace and monitor, its size, its position
when it floats, and its place among the tiled windows; you stay on the workspace you were on. Wayland gives programs no
way to ask for this, so on other Wayland desktops the window manager decides where the windows open.

The palette's *Restart erikterm (Keep Shells)* does the same at any time (bind it with the `RestartKeepShells` action).

```toml
update_restart = "ask"   # "never": no offer when a new version is installed (the palette entry stays)
```

How it works: erikterm checks that the new binary starts (`--version`) and can take over (`--handoff-format`), then
replaces itself with it in place (exec), so its process id stays and your shells keep their parent. The terminals
are handed over open, together with a private file in erikterm's runtime directory that describes each pane; the
new version reads and deletes it. If the new binary doesn't pass the check, nothing happens beyond an error message.
If a pane can't be taken over, it is closed as if you had closed it and a fresh shell opens in its place; if the
whole handover fails, the session that was saved just before comes back instead.

What comes along: the text, colors and links on the screen and in the scrollback, the cursor, the alternate screen of
a full-screen program, the modes programs set (mouse reporting, bracketed paste, keyboard protocol, …), titles,
shell integration marks, each shell's key and agent status. What doesn't: images, and colors a program changed with OSC 4/10/11. A
full-screen program may redraw once.

Linux and macOS only. On Windows the console sessions of the panes can't be handed to another process, so the offer
and the palette entry aren't there: quit and start erikterm again, and the [saved session](#what-is-restored) brings
the layout back with fresh shells.

## Resuming coding agents

A pane running a coding agent also records the agent's session. After a restart, the window shows a *Resume N agents*
pill.

- **Claude Code** and **GitHub Copilot CLI** need no setup: erikterm reads which session the agent's process has open
  from the files the CLI keeps (`~/.claude/sessions`, `~/.copilot/session-state`, or wherever `CLAUDE_CONFIG_DIR` and
  `COPILOT_HOME` point; on Windows under `%USERPROFILE%`). It looks shortly after the agent starts, when its state
  changes and every 30 seconds, so a `/clear` or `/resume` inside the agent is followed. Each pane is matched by its
  agent's own process (also when a wrapper such as `npx` started it), never by folder, so several agents in one
  folder each keep their own session. An agent erikterm can't see as a local process, inside `ssh` or a container,
  gets none. Only file names, times and the session id are read, never the conversation.
- **Other agents** (Codex, Gemini CLI, …) are recorded once their status line has reported a session (see
  `erikterm cli statusline` in [Coding agents](coding-agents.md)).

When the status line reports a session, that one is used. Panes that had the same session open are offered it once:
the click starts it in one of them and says which it skipped.

**Nothing resumes by itself.** Click the pill to start each agent with its resume command (`claude --resume ID`,
`codex resume ID`, …) in its pane; your shell comes back when it exits. ✕ dismisses the offer. Panes whose directory
is gone, or that run something else by then, are skipped. The agent must be on erikterm's `PATH`; on Windows an
`.exe` or an agent installed with npm ([npm-installed agents on Windows](coding-agents.md#npm-installed-agents-on-windows)).
Aider has no session to resume.

### Browsing past sessions

**Agent Sessions…** (palette; the `AgentSessions` action, unbound by default) lists the Claude Code and GitHub Copilot
CLI sessions on this machine, newest first, also ones erikterm never ran: when each was last active, its title, the
agent, the folder, the model, and the cost when erikterm [recorded it](coding-agents.md#agent-usage).

- **Profiles**: sessions from every profile folder are listed: the agent's own (`CLAUDE_CONFIG_DIR` or `COPILOT_HOME`,
  else `~/.claude` and `~/.copilot`) and the others in your home folder (`~/.claude-work` with a `projects` folder,
  `~/.copilot-work` with a `session-state` folder). A session from another one says so after the agent
  (*Claude Code (claude-work)*) and resumes with that folder set, so the agent finds it.
- **Scope**: the focused pane's repository, its worktrees included (outside a repository: its folder and below).
  `Tab` switches to every folder and back.
- **Title**: the one the agent keeps as metadata: Claude Code's `/rename` title, else the title it generates, else an
  older summary record; Copilot CLI's session name. A session without one is named after its folder.
- **Teammates**: a session Claude Code started for an agent team says *teammate* after the agent, and goes by its name in
  the team when it has no title (with one, the name follows: *teammate reviewer*).
- **Keys**: `↑`/`↓` (and `PgUp`/`PgDn`) move. Typing, or `/` first, filters by title, teammate and folder; `Backspace` edits
  the filter. `d` shows the details (session id, folder, start, last activity, model, cost and file), with each
  model under *By model*, read from the session's files in the background: its colour swatch, its name, a bar for its
  share of the cost, the estimated cost and its tokens in and out, for Claude Code with its answers in the main
  conversation and in subagents (*main: 40 answers · subagents: 3 answers*), for Copilot CLI its calls. After Copilot
  Fusion switched models, *Switches* lists the last ones (*Fusion picked GPT-5.4 at 09:12, MAI Code 2 Flash at 10:05
  (2 switches)*). See [Usage per model](coding-agents.md#usage-per-model). `Esc` closes the details, then the filter, then the list.
- **Resuming**: `Enter` (or a click) starts the agent's resume command (`claude --resume ID`, `copilot --resume=ID`)
  in a new split in the session's folder, `Shift+Enter` in a new tab named after it. Your shell comes back when the
  agent exits. A session that is open in a pane right now (marked *open*) is shown instead of started twice. A
  session whose folder is gone (a removed worktree) is dimmed and can't be resumed there.

The list is read in the background while a spinner turns; the files are read again only when their time or size
changed, so the list opens at once the next time. Of Claude Code's transcripts (`~/.claude/projects/*/ID.jsonl`) only
the first 16 KB and the last 96 KB are read, and of those only the folder, times, title records, a teammate's name and the model; Copilot
CLI's `workspace.yaml` gives the folder, name and times. Filtering searches titles, teammates' names and folders, never the
conversation, which erikterm doesn't read.
