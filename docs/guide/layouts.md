# Project layouts

A layout is a tab you set up once and open again in one go: Claude Code on the left, `npm run dev` top right, a shell
bottom right, each in its folder. It is a small TOML file you can edit and keep in git.

## Saving a tab

Arrange the tab, start what each pane should run, then pick *Save Tab as Layout…* in the palette (`Ctrl+Shift+P`).

1. Give it a name. The field starts with the project's folder name; Enter saves it to `layouts/NAME.toml` next to your
   config file (normally `~/.config/erikterm/layouts`; on Windows `%APPDATA%\erikterm\layouts`). An existing layout
   of that name is only replaced after you confirm.
2. When every pane is inside one git repository, choose how folders are saved:
   - *Relative to the project*: folders are written relative to the repository (`.`, `frontend`), so the layout opens
     in whichever clone or worktree you open it from.
   - *These folders*: the folders as they are (`~` for your home folder).

The line under the name field lists the commands the layout will start, and so does the toast that confirms the
save, which has an *Edit* button that opens the file in your editor.

What each pane runs is taken from what it runs at that moment:

- A shell at its prompt runs nothing: the pane opens a shell.
- A coding agent (Claude Code, Codex, Gemini, …) is saved as its plain command, such as `claude`: the layout starts a
  **fresh** agent, never a resumed session and never the prompt it was started with. To resume a session instead, edit
  the file (`command = "claude --resume <id>"`). Resuming after a restart is the session's job: see
  [Resuming coding agents](sessions.md#resuming-coding-agents).
- Any other program is saved as the command line your shell reported for it (with [shell integration](shell-integration.md)),
  else as the program's arguments. Only the pane's own shell counts for that ([its key](shell-integration.md#your-shells-key)):
  a command line printed by the program itself, such as by a remote host while `ssh` is in front, is never saved.

Agent-team teammates are left out, as in the [session](sessions.md). A shell inside a dev container isn't reopened in
the container: its pane gets a plain shell.

## Opening a layout

- *Open Layout…* in the palette lists the saved layouts with their pane count; Enter opens one in a new tab.
- `erikterm --layout NAME` opens it from a terminal or a launcher. With `single_instance` (the default) and erikterm
  already running, the layout becomes a new tab of its focused window; otherwise a window starts with your restored
  session (if any) and the layout as a new tab, or with only the layout.
- In `[keys]`: `OpenLayout(NAME)` opens one directly, `OpenLayout` shows the list, and `SaveLayout` and `DeleteLayout`
  are the other two palette entries.

A relative layout opens in the git repository of the folder you open it from: the focused pane's for the palette, the
current directory for `--layout`. Outside a repository it opens in its `root`. Each pane's command runs as the pane's
own program, the same way a [worktree](coding-agents.md) starts its agent, and your shell takes over when it exits, so
quitting `npm run dev` leaves you at a prompt in that folder. *Restart Pane* gives a shell there, not the command again.

When a folder is gone, the pane opens in the layout's base folder, and a program given as a list that isn't on `PATH`
leaves a shell; a toast lists what didn't go as planned. A command line that fails prints why, and the shell takes over.

*Delete Layout…* removes a layout's file, after you confirm.

## The file

```toml
relative = true          # folders are relative to the project you open it from (else root)
root = "~/src/web"       # where it was saved: used outside a git repository
title = "web"            # the tab's name; leave it out for automatic titles
color = "blue"           # optional tab color

[layout]                 # the tab: a split…
split = "horizontal"     # "horizontal": first and second side by side; "vertical": stacked
ratio = 0.5              # first's share

[layout.first]           # …or a pane
cwd = "."
command = "claude"

[layout.second]
split = "vertical"
ratio = 0.6

[layout.second.first]
cwd = "frontend"
command = "npm run dev"

[layout.second.second]
cwd = "."                # no command: a shell
profile = "fish"         # optional: the shell profile it opens with
```

- `command = "npm run dev"` runs through `sh -c` (`cmd /c` on Windows), so `&&`, pipes and variables work; your
  shell's aliases and functions don't. A list, `command = ["nvim", "notes.md"]`, starts the program directly.
- `cwd` may start with `~`; a relative one is relative to the project (or `root`). Without `cwd` the pane opens in the
  base folder.
- `profile` names a [shell profile](profiles.md): the pane's shell, its variables and colors (*Save Tab as Layout…*
  records it for panes opened with one). A profile that doesn't exist gives the default shell, with a note in the toast.
- A tab holds at most 32 panes. A file that can't be used opens nothing and says why, with the line:
  `erikterm --layout` prints it, the palette shows it in the list and in a toast. Unknown keys are only reported.

Layouts are separate from the [session](sessions.md): the session brings back what you had open after a restart, a
layout is a tab you open on purpose.
