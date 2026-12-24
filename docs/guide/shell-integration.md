# Links and shell integration

Shell integration tells erikterm where each prompt, command and its output are, so you can jump between prompts, copy
a command's output, and get notified when a long command ends. This page also covers links, the clipboard, pasting,
recent commands and snippets.

## Shell integration

It works out of the box for zsh, bash, fish and PowerShell. When erikterm starts your default shell, a
`default_prog` naming one of them, or a [profile](profiles.md) that runs one, it loads the integration itself. Nothing is installed and your dotfiles aren't
changed.

```toml
shell_integration = "auto"   # "off": leave the shell alone (you can still source the scripts by hand)
```

With it you can:

- jump between prompts with `Shift+↑` / `Shift+↓` (`ScrollToPrompt(-1|1)`)
- see failed commands as a red bar in the left margin
- hover the margin to outline a command's output, and click to select it
- use *Select Command Output* / *Copy Command Output* (palette, context menu) on the command under the cursor or the
  last one that printed something
- be [notified](notifications.md) when a command that ran longer than `notify_command_duration` finishes out of sight
- click in the command you are typing to put the cursor there (see below)
- see how long a running command has been running, and when a finished one ended (see below)
- run recent commands again and go to recent directories from the palette (see below)
- see which command you're reading while scrolled back through its output (see below)

It only applies to an interactive shell erikterm starts itself, not to `-e`, agent panes, or a shell given `-c`, a
script, `--norc`, `--rcfile`, or PowerShell's `-NoProfile`, `-Command` or `-File`. On Windows only PowerShell is
supported, not cmd. Your prompt, themed or your own, keeps working, and if it already sends the marks itself (a
prompt theme with its own OSC 133 support, fish 4), nothing is marked twice.
erikterm also has a prompt of its own: see [Shell prompt](prompt.md).

### Sourcing the scripts by hand

For a shell erikterm doesn't start, source the script **after** your prompt setup (after whatever line in
your startup file sets up your prompt). In `~/.zshrc`:

```sh
[[ $TERM_PROGRAM == erikterm ]] && source ~/path/to/erikterm/contrib/shell/erikterm.zsh
```

At the end of PowerShell's `$PROFILE`:

```powershell
if ($env:TERM_PROGRAM -eq 'erikterm') { . /path/to/contrib/shell/erikterm.ps1 }
```

`contrib/shell/erikterm.bash` (in `~/.bashrc`) and `erikterm.fish` work the same way. The scripts do nothing inside
tmux, and bash-preexec keeps working.

To use other keys for prompts, rebind them, for example `"CTRL+SHIFT+k" = "ScrollToPrompt(-1)"`.

### Sticky command header

When you scroll back through a long command's output and its prompt has gone off the top of the pane, a slim bar at
the top of the pane shows that command: how it ended (✓, or ✗ and its exit status), the command line and how long it
ran. It follows the scroll, always showing the command whose output is at the top. Click it to go to the prompt;
`Shift+↑` (`ScrollToPrompt(-1)`) does the same from the keyboard.

It isn't shown at the live view, while the prompt itself is on screen, on the alternate screen (vim, less), in vim
mode, or without shell integration. How long a command ran is known for the last 64 commands of a pane; a command
that's still running says so.

```toml
sticky_command_header = true   # false: never show it
```

### The command line and the running command

**A click moves the cursor.** While you type a command at a prompt, a plain click on it puts the shell's cursor on the
character you clicked: erikterm knows where the prompt ends and sends the arrow keys the distance takes. A click past
the end goes to the end. It works across the rows of a command that wraps, not while a program takes the mouse, and
the click that gives a pane the focus only does that. Dragging still selects.

**How long it has been running.** A command that has run for two seconds shows a clock and its time (`0:42`) at the
right end of the row it was entered on, counting up; when that row has scrolled out of view, at the right end of the
pane's last row. It is drawn over the text grid, never into it, and only where the row is empty. Hovering the margin
beside a finished command says when it ended and how long it took (`dotnet test · 12 lines · exit 1 · 14:02 · took
48.2s`), for the last 64 commands of a pane.

```toml
click_moves_cursor = true   # false: a click on the command line is an ordinary click
command_timer = true        # false: no running time
```

Folding a command's output away isn't offered: erikterm's scrolling, selection, search, links and images all count
on screen rows being history lines one after another, so hiding some of them would have to be taught to each of
those.

## Recent commands and directories

With shell integration, the commands you ran and the directories you visited, in every pane and window, show in the
palette, most recent first. More are under *Recent Commands…* and *Recent Directories…*.

| Palette entry | `Enter` | With a modifier |
|---|---|---|
| *Run again › cmd* | types the command into the focused pane without running it | `Shift+Enter`: runs it too |
| *Go to › dir* | runs `cd` to it in the pane's shell | `Alt+Enter`: opens a new tab there |

*Go to* opens a new tab when something other than a shell runs in the pane. What your shell keeps out of its
history (such as a command typed with a leading space) stays out of this list too, and multi-line commands aren't
kept. *Clear Recent Commands and Directories* deletes the list.

```toml
remember_commands = true   # false: record, show and save nothing
```

## Links

Hovering a URL underlines it. Hold `Ctrl` and click to open it with `xdg-open` (`open` on macOS, `explorer` on
Windows). Only http(s), ftp, sftp, ssh, git, mailto and file links open. Right-click a link for *Open Link* and *Copy
Link Address*. In programs that use the mouse (vim, tmux), use `Ctrl+Shift+click`. Links a program prints with OSC 8
show their target at the bottom of the pane. `Ctrl+click` is the only way to open a link: a plain click never does.

For file paths, commit hashes and issue numbers, see [Developer tools](developer-tools.md).

### Hyperlinks (OSC 8)

Programs can print text that links somewhere else, the way `ls --hyperlink`, `rg --hyperlink-format`, eza, delta and
the erikterm prompt do. erikterm opens them by what they point at:

- **`file://` links to this machine** open in your editor, like a detected file path: the Neovim running in the tab,
  else a split, as `editor_open` says (see [File links](developer-tools.md#file-links)). A line in the fragment
  (`#L12`, `#L12C5`, `#12`) or at the end of the path (`file:///src/app.c:12:5`) opens the file at that line. A link to
  a directory opens your file manager. With `editor_open = "none"`, files go to the system opener.
- **`file://` links that name another computer** (`file://buildhost/…`) are never opened: the file isn't here.

### Link security

Anything can print a link: a program, a file you `cat`, a remote host over `ssh`, an agent's output. So:

- **Programs never start from a link.** erikterm won't hand the system opener a file that would run: executables,
  scripts and installers on Windows (`.exe`, `.bat`, `.cmd`, `.ps1`, `.com`, `.scr`, `.msi`, `.lnk`, … and everything
  in `PATHEXT`); on Linux and macOS, files with an execute bit, `.desktop` entries, app bundles and Terminal scripts.
  A toast says why instead. This holds for `editor_open = "system"` too.
- **Hover shows the real target** of `https` and `file` links, so text that looks like a prompt can't hide where a
  link goes.

## Clipboard from programs

Programs can set the clipboard or primary selection (OSC 52), which is handy for Neovim or tmux over SSH. Anything
printed in a pane can try this, so by default erikterm asks first on the bar under the tab bar:
*nvim wants to set the clipboard (42 characters)* with **Allow**, **Deny** and **Always for this pane**. An
unanswered request goes away after 10 seconds. Programs can never read the clipboard.

```toml
osc52 = "ask"   # "allow": always, "deny": never
```

The older `enable_osc52 = true` / `false` still works and means `"allow"` / `"deny"`.

## Pasting

Pasted text can't press keys for you: escape sequences and control characters other than Tab and Enter are removed
from every paste (including drag and drop, quick select and `erikterm cli send-text`), and a toast says so.

```toml
paste_sanitize = true   # false: don't clean pastes into programs that didn't ask for bracketed paste
```

## Snippets

Snippets are named pieces of text from your config. They show in the palette as *Snippet › name*, and you can bind
them with `SendSnippet(name)`.

```toml
[snippets]
gs = "git status"
deploy = { text = "make deploy DIR={{cwd}}", description = "Deploy from here" }

# or as an array of tables:
# [[snippets]]
# name = "gs"
# text = "git status"
# description = "optional"
```

`{{cwd}}` is the pane's directory and `{{selection}}` the selected text, inserted as they are, without quoting.
Write `{{{{` for a literal `{{`. A snippet is pasted into the focused pane; `Shift+Enter` in the palette also presses
Enter.
