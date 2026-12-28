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
- right-click the margin beside a command for its menu: run it again, copy it or its output, search in it, open its
  output in your editor (see below)
- use *Select Command Output* / *Copy Command Output* (palette, context menu) on the command under the cursor or the
  last one that printed something
- search in one command only with *Search in Command…* (see [The search bar](keys.md#the-search-bar))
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

### Your shell's key

The marks are plain text in the pane's output, so anything printed there can send them: a file you `cat`, a log, a
remote host in an `ssh` session. A mark can also say which command line ran and which directory the shell is in, and
erikterm keeps those: in *Recent Commands*, in a saved [layout](layouts.md), as the folder of the next split. So
erikterm only takes that from the pane's own shell.

When erikterm starts a pane's shell, it puts a random key in the shell's environment (`ERIKTERM_MARK_KEY`, a new one
for every pane). The scripts send the key back with the command line and the directory, and take it out of the
environment, so the programs you start don't get it. A report that carries the key is your shell's own word. One
without it still marks where a prompt, a command and its output are, so jumping between prompts and copying a
command's output work as before, but:

- its command line is not used: erikterm shows the text that is on the screen after the prompt instead, and the
  command is not added to *Recent Commands*, nor saved in a layout;
- its directory is used only when it is where the pane's shell, or the program in front, really is. Any other is
  ignored, and a split opens in the real directory.

That is what happens in a shell you start inside your shell (`bash`, `sudo -s`, `nix develop`), inside tmux, over
`ssh` and in a container: those shells don't have the key, and `erikterm ssh` and `erikterm devcontainer` never pass
it on to anything they start, also not with [shell integration over ssh](#shell-integration-over-ssh). It is also what
happens with a copy of the scripts from before the key existed: replace a copy you source by hand with the current
one. For another shell, your own integration can send the key the same way: `OSC 133 ; C ; key=$ERIKTERM_MARK_KEY ;
cmdline_url=…` and `OSC 7 ; file://host/path ; key=$ERIKTERM_MARK_KEY`, then unset the variable.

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
tmux, and bash-preexec keeps working. In a pane whose shell erikterm started they use [its key](#your-shells-key); in
any other shell they send the marks without one.

To use other keys for prompts, rebind them, for example `"CTRL+SHIFT+k" = "ScrollToPrompt(-1)"`.

### Shell integration over ssh

`erikterm ssh` can give the shell on the other machine the integration too, so jumping between prompts, exit statuses,
the command menus and long-command notices work there. It is off by default:

```toml
ssh_shell_integration = true   # for every `erikterm ssh`
```

or for one connection, before ssh's own options (`--no-shell-integration` turns it off for one):

```sh
erikterm ssh --shell-integration user@host
```

- It works for bash, zsh and fish, when you log in without a command from inside erikterm on Linux or macOS. On Windows
  `erikterm ssh` doesn't do it yet and works as without the setting. The setting is read from the config file, so a
  change counts from the next `erikterm ssh`.
- **Nothing is installed there and your dotfiles aren't changed.** The scripts travel with the connection you make
  anyway (no extra connection, no extra password). They are in a private temporary folder until your shell has read
  them, before your login files run, and are then removed.
- **You always get your shell.** Another shell, no `mktemp`, `gzip` or `base64`, or no room for the temporary folder:
  you get your ordinary login shell without the integration. A host where `erikterm ssh` couldn't install its terminfo
  entry (a read-only home folder, a Windows host) gets plain ssh.
- ssh is left alone when you give a command, with `-N`, `-T`, `-W`, `-s`, `-f` or `-n`, when its input or output isn't
  the terminal, and when your ssh configuration sets a `RemoteCommand` or `RequestTTY no` for the host.
- The remote shell doesn't get [your shell's key](#your-shells-key), so erikterm trusts it no more than any other
  output: its commands don't go into *Recent Commands* or a layout. It doesn't report its directory either: a split
  opens in the folder you ran `erikterm ssh` in.
- ssh runs the shell through a command, and sshd then leaves out its "Last login" line. The message of the day is
  shown (unless you have a `~/.hushlogin`). Files that every shell reads, such as `~/.zshenv` and fish's `config.fish`,
  run twice.
- In tmux on the remote host the marks don't get through, as in a local tmux.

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
the click that gives a pane the focus only does that. Dragging still selects. One click moves the cursor by at most
512 characters; a click further away is an ordinary click.

**How long it has been running.** A command that has run for two seconds shows a clock and its time (`0:42`) at the
right end of the row it was entered on, counting up; when that row has scrolled out of view, at the right end of the
pane's last row. It is drawn over the text grid, never into it, and only where the row is empty. Hovering the margin
beside a finished command says when it ended and how long it took (`dotnet test · 12 lines · exit 1 · 14:02 · took
48.2s`), for the last 64 commands of a pane.

```toml
click_moves_cursor = true   # false: a click on the command line is an ordinary click
command_timer = true        # false: no running time
```

### A command's menu

Right-click the left margin beside a command, on its mark or anywhere along its output, for that command's menu:

| Entry | What it does |
|---|---|
| *Run Again* | types the command at the prompt without running it, as *Run again* in the palette does: press `Enter` yourself. Greyed out while a program runs in the pane |
| *Copy Command* | copies the command line |
| *Copy Output* | selects and copies what the command printed |
| *Search in This Command…* | opens the search bar limited to this command (see [The search bar](keys.md#the-search-bar)) |
| *Open Output in Editor* | opens what the command printed as a file in your editor, read-only |

A click with the left button still selects the output.

*Open Command Output in Editor* in the palette (action `OpenCommandOutputInEditor`, unbound) does the last entry for
the command under the selection or, when you scrolled back, in the middle of the pane, else the last one that printed
something. The output goes to the Neovim running in the tab, else to a split with `$VISUAL` / `$EDITOR` (Neovim when
neither is set), as `go` does in [vim mode](vim-mode.md). The file is written to `$XDG_RUNTIME_DIR/erikterm/exports`
(the temp directory where that isn't set), readable only by you. Files older than six hours are removed whenever a
new one is written.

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

Only what a pane's own shell reported is remembered (see [Your shell's key](#your-shells-key)): never a command line
or a directory that something printed. A command is listed the way it runs: runs of spaces are shown as one, and a
line too long for its row has its middle cut out, so its end stays in view. `Shift+Enter` runs a command only when
the row showed all of it; a longer one is typed at the prompt for you to read, with a note that it wasn't run.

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
  link goes. The hint starts with the scheme and the host the link leads to, and a target too long for the pane loses
  its middle, not its end. Of a host too long to show, the end stays whole: the registered name and what follows it. A
  port is shown without zeros in front. A name before an `@` (`https://bank.example@other.example/`) is not the host:
  the hint shows `https://other.example/  (user: bank.example)`. A host with letters from another script is shown the
  way it goes over the wire (`xn--…`), and characters that show nothing or reorder text as `%XX`. The *Opening link*
  toast names the target the same way.
- **A file name with a control character is not a file link.** A `file://` link whose path holds one (written as
  `%1b`, for example) is not opened, and such a file is never opened in the running Neovim by typing its name.
- **Network paths (Windows).** A path that names a server (`\\server\share\…`, `//server/share/…`,
  `file:////server/share/…`) or a device (`\\?\`, `\\.\`) is never a link, printed as a hyperlink or as plain
  text, also not for a relative path in a pane whose directory is one: just looking for such a file makes Windows sign
  you in to that server. A share with a drive letter works as before.
- **Hovering a hyperlink doesn't look at the file.** Whether a `file://` link's file exists is checked when you click
  it or open its menu.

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
from every paste (including drag and drop, quick select and `erikterm cli send-text`), and a toast says so. Enter is
what a line break becomes: a line feed, a carriage return, or the two together. Nothing else is sent as Enter; the
Unicode line and paragraph separators (U+2028, U+2029) stay the characters they are.

```toml
paste_sanitize = true   # false: don't clean pastes into programs that didn't ask for bracketed paste
```

Most shells ask the terminal for bracketed paste, and then a paste arrives as one piece of text to look at before you
press Enter. A program that didn't ask (`sh`, many REPLs, or after something printed switched the mode off) gets
every line break as Enter, so each pasted line runs as it arrives. erikterm asks before it pastes more than one line
from the clipboard or the primary selection into such a program, on the bar under the tab bar:
*Paste 3 lines into sh? Every line break is sent as Enter. First line: …* with **Paste** and **Cancel**. One line,
with or without a line break at its end, is pasted without a question, and so is everything pasted into a program
that uses bracketed paste. Snippets, recent commands, dropped files and `erikterm cli send-text` are not asked about.

```toml
paste_confirm_multiline = true   # false: never ask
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
