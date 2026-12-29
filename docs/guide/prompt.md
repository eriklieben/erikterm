# Shell prompt

`erikterm prompt` draws your shell's prompt: the folder, the git branch with its state, how long the last command ran,
the Azure subscription, and the Angular, .NET SDK and Node.js versions the folder uses. It works in zsh, bash, fish and
PowerShell, inside erikterm and in any other terminal, a plain console or over ssh.

Every colour is one of the terminal's 16 ANSI colours, never a fixed RGB value. The prompt follows whatever colour
scheme the terminal has: switch the scheme and the prompt recolours with it.
Inside erikterm the dark blocks are a mix of the scheme's text and background colours, so they show in every scheme;
other terminals draw them in their ANSI black.

## Setting it up

Add one line to your shell's startup file:

| Shell | File | Line |
|---|---|---|
| zsh | `~/.zshrc` | `source "${XDG_CACHE_HOME:-$HOME/.cache}/erikterm/prompt-init.zsh" 2>/dev/null \|\| eval "$(erikterm prompt init zsh)"` |
| bash | `~/.bashrc` | `source "${XDG_CACHE_HOME:-$HOME/.cache}/erikterm/prompt-init.bash" 2>/dev/null \|\| eval "$(erikterm prompt init bash)"` |
| fish | `~/.config/fish/config.fish` | `erikterm prompt init fish \| source` |
| PowerShell 7 and Windows PowerShell 5.1 | `$PROFILE` | `if ([IO.File]::Exists(($__ErikTermInit = [IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'), 'erikterm', 'prompt-init.ps1')))) { . $__ErikTermInit } else { erikterm prompt init pwsh \| Out-String \| Invoke-Expression }` |

Remove any other line in that file that sets the prompt. `erikterm prompt --help` prints the same lines.

### zsh, step by step

1. Open `~/.zshrc` in an editor (it's in your home folder; create it if it isn't there):

   ```sh
   nvim ~/.zshrc
   ```

2. Remove or comment out any other line that sets the prompt (a `PROMPT=` or `PS1=` line, or a theme a plugin
   manager loads).
3. Add this line at the end, after any plugin manager, so nothing sets the prompt again after it:

   ```sh
   source "${XDG_CACHE_HOME:-$HOME/.cache}/erikterm/prompt-init.zsh" 2>/dev/null || eval "$(erikterm prompt init zsh)"
   ```

4. Save, and open a new tab, or reload in the current one:

   ```sh
   exec zsh
   ```

The first shell runs `erikterm prompt init zsh` and writes the cached script; every shell after that loads the file.
`erikterm` has to be on your `PATH` (the packages put it there).

### PowerShell, step by step

The same steps work for PowerShell 7 (`pwsh`) and Windows PowerShell 5.1, on Windows, Linux and macOS. Each has its own
profile file, so repeat them in each one you use.

1. Create the profile file if it doesn't exist yet, and open it:

   ```powershell
   if (-not (Test-Path $PROFILE)) { New-Item -ItemType File -Path $PROFILE -Force | Out-Null }
   notepad $PROFILE
   ```

   `$PROFILE` is the path of the file, for example `Documents\PowerShell\Microsoft.PowerShell_profile.ps1` on Windows
   or `~/.config/powershell/Microsoft.PowerShell_profile.ps1` on Linux and macOS. Use any editor instead of `notepad`.
2. Remove or comment out any other line that sets the prompt (a `function prompt`, or a line that loads a prompt
   theme).
3. Add this line at the end:

   ```powershell
   if ([IO.File]::Exists(($__ErikTermInit = [IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'), 'erikterm', 'prompt-init.ps1')))) { . $__ErikTermInit } else { erikterm prompt init pwsh | Out-String | Invoke-Expression }
   ```

4. Save, and open a new tab, or reload in the current one:

   ```powershell
   . $PROFILE
   ```

**If Windows refuses to run the profile** ("running scripts is disabled on this system"), allow your own scripts once:

```powershell
Set-ExecutionPolicy -Scope CurrentUser RemoteSigned
```

**To undo it** in either shell, remove the line from the file and open a new shell. Delete the cached script too if you
like (paths below); the prompt service, if one is running, stops by itself after 30 minutes.

**The cached script.** `erikterm prompt init` also writes the script it prints to a file:

- zsh and bash: `~/.cache/erikterm/prompt-init.zsh` or `.bash` (`$XDG_CACHE_HOME` when set)
- PowerShell: `prompt-init.ps1` in the `erikterm` folder of the local application data: `%LOCALAPPDATA%` on Windows,
  `~/.local/share` (or `$XDG_DATA_HOME`) on Linux, `~/Library/Application Support` on macOS

The setup line loads that file, so a new shell starts without starting erikterm. The file begins with a check of the
erikterm binary's time and size: after an update it runs `erikterm prompt init` once and writes the file again. A
change to `[prompt]` in the config needs no new file, because the script only asks for the prompt. The older one-line
setup (`eval "$(erikterm prompt init zsh)"` and so on) still works; it starts erikterm for every new shell.

erikterm's [shell integration](shell-integration.md) keeps working with it. The prompt is set before the integration
marks it, so these carry on as before:

- jumping between prompts
- copying a command's output
- the sticky command header

**In other terminals**, the init line loads the same integration script, embedded in erikterm, so the prompt marks
(OSC 133) are there too. Terminals that read them use them to jump between commands and to select a command's output.
When `WT_SESSION` is set, the prompt also tells the terminal the folder (OSC 9;9), so duplicating a tab opens in the
same place. Under WSL it uses `wslpath` for that, and only when the folder changes.

## What it shows

The default, in a repository with changes: where you are on the left, the rest on the right.

```
 ~/Repository/erikterm   main ≡ +1  2  1                               1.2s  󰪮 11.0.100  󰎙 26.10.0

❯
```

The folder and git are blocks. The other segments are quiet text at the right end of the first line: the icon in its
colour, the text dim. [Layout](#layout) has the rules.

| Segment | Shows | When |
|---|---|---|
| `path` | the folder, your home as `~`; the repository's folder and the last folder are bold. Folder names between the first and the last that are longer than `max_folder_length` (30) become `..` | always |
| `git` | the branch and its state (below) | in a repository |
| `diff` | lines added and removed since the last commit (`+2468 -69`) | in a repository with changes |
| `duration` | how long the last command ran (`820ms`, `1.2s`, `2m 3s`, `1h 2m`) | after a command that ran at least `duration_min` (500 ms) |
| `exit` | how the last command ended (`✘ 1`) | after a failed command |
| `time` | the time | always |
| `az` | the default Azure subscription (from `~/.azure/azureProfile.json`, or `$AZURE_CONFIG_DIR`), cut to 20 characters | when `az` has one |
| `angular` | the Angular version installed (`node_modules/@angular/core`) | an `angular.json` in the folder or a parent up to the repository's root |
| `dotnet` | the .NET SDK `dotnet` would use here (`missing` in red when global.json asks for one that isn't installed) | a `*.csproj`, `*.fsproj`, `*.sln`, `*.slnx`, `global.json` or `Directory.Build.props` in the folder or a parent up to the repository's root |
| `node` | the Node.js version the `node` on your PATH is (with fnm, nvm, volta, asdf or mise, the one this folder gets). Without a `node` on PATH, the version the project asks for, dim, marked *wanted* | a `package.json` in the folder or a parent up to the repository's root |
| `agents` | coding agent sessions started here (`󱚩 2 · 3h ago`): how many Claude Code and GitHub Copilot CLI sessions were started in the repository's root (outside a repository: in the folder), and when the latest was last active | when there is one; not in the default list |
| `aspire` | the repository's Aspire AppHost (` Shop.AppHost`), and `· running` (green) while its program runs | a project using `Aspire.AppHost.Sdk` or `Aspire.Hosting.AppHost` in the repository's root or up to two folders below it; not in the default list |
| `elevated` | a red ` root` block (Windows: `admin`) | when the shell runs as root or as an elevated administrator; not in the default list |
| `session` | ` user@host` | over ssh (`SSH_CONNECTION` or `SSH_TTY`), in a container or in a Codespace; not in the default list |
| `shell` | the system's icon and the shell: ` zsh` (Arch, Ubuntu, Debian and Fedora have their own icon, other Linux systems the Linux one; Windows and macOS theirs). Without Nerd Font glyphs, the system's name (`arch zsh`) | always; not in the default list |

### Where the shell runs

The path block also shows where the shell runs (`context`, on by default). The most important case wins:

| Where | Path block |
|---|---|
| root, or an elevated administrator | a red `` before the path; the block keeps its colour (the git block after it can be red too). Without Nerd Font glyphs: a red `#` |
| a dev container (`REMOTE_CONTAINERS`, `/.dockerenv`, `/run/.containerenv`) | a magenta block with `󰏗` |
| a GitHub Codespace (`CODESPACES=true`) | a magenta block with `` |
| ssh (`SSH_CONNECTION` or `SSH_TTY`) | a cyan block with `` |
| anywhere else | the usual block and folder icon |

In the `plain` preset the path text takes the colour instead. `context = false` in `[prompt.segment.path]` turns this
off. What the shell is (root, ssh, a container, its system) comes from the shell's side: `erikterm prompt print` reads
its own environment, and for zsh, `erikterm prompt init zsh` reads it once and the hook sends it with each prompt. So
a prompt erikterm draws describes the shell, not erikterm.

The marker on the input line (`❯`) is dim, and red after a failed command. What stays in the scrollback once the
prompt has shrunk is always dim: red would sit beside the next command, not the one that failed (erikterm marks that
one in the margin). An empty line comes before each prompt (not the first); inside erikterm only after a command that
printed something, so commands without output follow each other without gaps (`blank_line`, below).

### The git segment

The git segment shows, in this order:

| Part | Shows |
|---|---|
| worktree | `` in a linked worktree |
| host | off by default (`show_upstream_icon`): the upstream's host: GitHub ``, GitLab ``, Bitbucket ``, Azure DevOps ``, Codeberg ``, others `` |
| HEAD | ` main`; past `branch_max_length` the middle of the name is left out (`feature/che…lidation`). A detached HEAD shows its tag (` v1.2.0`) or commit (` 9a3f2c1`) |
| HEAD during an operation | rebase: ` feat onto  main 2/5`; merge: ` main ← feat/login`; cherry-pick: ` 9a3f2c1 onto  main`; revert: ` 9a3f2c1 onto  main`; bisect: `bisect  main` |
| branch status | `↑1 ↓3` ahead and behind, `≡` in step with the upstream, `≢` when the upstream branch is gone, nothing without an upstream |
| changes | `+1  2  1 !1`: files staged, changed in the work tree (a pencil), untracked (a new file) and in conflict; without Nerd Font glyphs `+1 ●2 ?1 !1`. The same signs as the git pill in the pane's corner |
| checks | the pull request's checks: `✓` passed, `✗` failed, `○` running. Inside erikterm only, from its own CI tracking (no extra network calls); left out when that data is stale |
| drift | `· main −12`: commits on origin's default branch (what `origin/HEAD` points at, else `main` or `master`) that the branch doesn't have. Not on the default branch itself |
| stash | ` 2` |
| merged | `󰃢 merged`, in a linked worktree whose branch is done with: its upstream is gone, or it was pushed and the default branch has all of it and moved on. Time to remove the worktree |
| worktrees | ` 3`: how many linked worktrees the repository has |

Counts that are zero are left out.

The block is blue. It turns:

- red with conflicts
- yellow with changes
- red when the branch is behind its upstream
- green when it is ahead

The checks never change the colour.

The state comes from the work tree's own git directory, so each worktree shows its own rebase or merge. The stash
comes from `git status --show-stash` (older git: the stash's reflog). The drift and the merged hint use local refs only:
nothing is fetched, so they are as current as your last fetch.

### .NET and Node.js

| Part | Shows |
|---|---|
| version | the SDK, or the Node.js version (above) |
| target | `→ net10`: the framework the project targets, only when it isn't the SDK's major version. A project with several targets shows the newest and how many more (`→ net10 +2`). From the project file's `TargetFramework(s)`, else `Directory.Build.props` |
| `` | the packages need a restore (.NET) or an install (Node.js). Without Nerd Font glyphs: `⟳` |

**When ⟳ shows for .NET:** the project is the nearest folder with a `*.csproj`, `*.fsproj` or `*.vbproj`, from the
current one up to the repository's root. ⟳ shows when `obj/project.assets.json` is missing, or when one of these is
newer than it:

- a project file
- `Directory.Packages.props` or `Directory.Build.props`
- `global.json`
- `NuGet.config`

A restore that finds nothing to do doesn't write the assets file, so after a change to a project file that doesn't
touch packages, ⟳ stays until the next real restore.

**When ⟳ shows for Node.js:** `package.json` or its lock file (`package-lock.json`, `pnpm-lock.yaml`, `yarn.lock`) is
newer than what the package manager last wrote in `node_modules` (`.package-lock.json` for npm, `.modules.yaml` for
pnpm, `.yarn-state.yml` for yarn). It also shows when `node_modules` is missing and `package.json` has dependencies.

These checks compare file times only: they never run `dotnet` or `npm`.

### Versions without starting tools

The .NET and Node versions are worked out without starting `dotnet` or `node`. Starting them would cost from 3 to over
100 ms on every prompt.

**.NET.** erikterm reads the nearest `global.json` up from the folder. It applies its `version`, `rollForward`
(`latestPatch` when it isn't set) and `allowPrerelease` to the SDKs installed next to the `dotnet` on your PATH, as
`dotnet` itself does. Without a `global.json` it is the newest SDK.

**Node.** erikterm follows the `node` on the shell's PATH to where it is installed and reads the version from there:

- fnm's `node-versions/v26.10.0`
- nvm's `versions/node/v22.1.0`
- volta's pick for the project
- `include/node/node_version.h` of a system install

With no `node` on PATH it shows what the project asks for in `.nvmrc`, `.node-version` or `package.json`'s
`engines.node`, marked *wanted*.

## Layout

**Left and right.** The folder and git (and `diff`, `elevated`, `session`) are on the left. Everything else describes
the surroundings and rarely changes, so it goes to the right end of the first line as quiet text: the duration and
exit status of the last command, the time, Azure, the versions, the agent sessions and the shell. To have a segment
back as a block on the left, give it `align = "left"`.

**A crowded right side gives way one segment at a time.** When the left side is long, the segment that matters least
goes first: the shell, the time, Azure, Angular, then .NET and Node.js, the agent sessions and the AppHost, the
duration, a missing SDK, and the exit status last. A version whose packages need a restore or an install doesn't go at
once: it shrinks to its icon and ⟳ first, because that is the part with something to do.

**Blocks never break in the middle.** When the blocks are wider than the terminal, a block that doesn't fit starts a
row of its own, whole. Only a block that is wider than the terminal by itself is cut: the path leaves out folders
after the first (`~/…/checkout/components`), git leaves out the middle of the branch name.

**Following the terminal's width.** In zsh the prompt is asked again and drawn in place when the terminal changes
size (a split, a resize), so the right side and the rows fit the new width. erikterm erases the old prompt first and
keeps its rows, which is what makes the redraw land in the right place; other terminals that do the same (kitty,
Ghostty) behave alike. The script uses `TRAPWINCH` for this; one of your own that is defined before the prompt's
line keeps running.

bash, fish and PowerShell can't draw a prompt again in place, and no shell can for a prompt that has scrolled up. In
erikterm those bars stay whole as well: the prompt tells the terminal where its right side starts, and the terminal
moves that side to the new right edge when the width changes. In a pane too narrow for both sides, the right side
goes to a row of its own, and comes back when the pane is wide enough again. In other terminals such a bar wraps
like any other line.

**Frame and filler** (off by default) tie the two lines together and lead the eye to the right side:

```
╭─ ~/Repository/erikterm   main ≡ ·································· 1.2s  󰎙 26.10.0
╰─❯
```

```toml
[prompt]
frame = true
filler = "·"     # one character, repeated; "─" draws a line
```

## Pointing at the prompt and clicking it

Inside erikterm the prompt on screen isn't a picture. Point at a part and the pane's hint says what it is; a plain
click does the obvious thing:

| Part | Click |
|---|---|
| a folder of the path | goes there (`cd`); only while nothing is typed yet and the shell itself is in front |
| the last folder | copies the path |
| the branch | types `git switch ` |
| `↑2` / `↓1` | types `git push` / `git pull` |
| `+1  2  1 !1` | types `git status` |
| `· main −12` | types `git log --oneline HEAD..origin/main` |
| the stash and worktree counts | types `git stash list` / `git worktree list` |
| ⟳ after a version | types `dotnet restore`, or `npm install` (`pnpm install`, `yarn install` by the lock file) |
| the Azure subscription | types `az account set --subscription ` |
| the duration, a version, the checks | nothing: the hint says when the command ended, where the version comes from, how the checks stand |

Commands are typed, not run, the way *Run again* does it: a click never does more than you can read first. Going to
a folder is the exception, so it asks for more: with `ssh`, a REPL or any other program in front of the shell, a click
on a folder of an older prompt says "Not while a program is running" and types nothing, as *Go to folder* does.

The parts are hyperlinks (OSC 8) with a scheme of erikterm's own, signed with a key that belongs to the pane and is
new for each run of erikterm. Text a program prints can't forge one: without the pane's key it is a link to a scheme
nothing opens, and a link drawn for one pane does nothing in another. erikterm puts the key only into a prompt it
draws for a shell that runs in one of its own panes; it goes by the process that asks, not by what the request says.
So these get the same prompt without the links: other terminals, the prompt service outside erikterm, a shell inside
tmux or a container, a shell of another user in the pane (`sudo -s`), and any program that asks erikterm's socket for
a prompt from outside its panes. `actions = false` turns them off.

## Presets and caps

```toml
[prompt]
preset = "powerline"
caps = "round"
```

**Presets:**

| Preset | Look |
|---|---|
| `powerline` (default) | Blocks with an arrow into the next. The path and diff sit on a dark surface; git and any other coloured block is soft inside erikterm (a quarter of its colour behind text in the full colour) and solid elsewhere (`fill`, below). |
| `chevrons` | Notched blocks with a gap of the terminal's background between them. The first has a flat left edge. The path is a cyan block with a yellow folder icon. |
| `pills` | Each segment in a capsule of its own. |
| `plain` | Coloured text separated by dots, no special glyphs. |
| `compact` | Like plain, on one line with the input. |

**Caps** (the ends of the blocks):

| `caps` | powerline | pills |
|---|---|---|
| `round` (default) | a half circle before the first block and after the last | half circles on both ends |
| `sharp` | no cap before; arrows only | an arrow after each |
| `none` | flat ends; arrows only between blocks | flat ends |

erikterm draws the powerline glyphs (U+E0B0–E0BF) itself, so they fill the cell exactly. Other terminals take them from
the font, and in some the round caps sit a little off the blocks' height. `caps = "sharp"` avoids that,
because the arrows line up in every font.

The powerline and pill shapes and the icons need a [Nerd Font](https://www.nerdfonts.com) in terminals other than
erikterm, which has its own symbol fallback. Without one, use `glyphs = "plain"`: the same segments, with text in place
of the icons (`stash 2`, `wt`, `rebase`, `⟳`).

### Transient prompt

With `transient = true` (the default), once you press Enter the prompt you typed at shrinks to its marker. The
scrollback then shows `❯ git status` rather than the whole prompt for every command. The prompt marks stay, so jumping
between commands still works.

| Shell | Transient prompt |
|---|---|
| zsh | yes (`zle-line-finish`) |
| PowerShell | yes (PSReadLine's Enter key, bound when the prompt script loads: an Enter binding of your own later in `$PROFILE` wins) |
| fish | from 4.1 (`fish_transient_prompt`) |
| bash | no: bash can't redraw the prompt without a line editor of its own, such as ble.sh |

## Settings

Order is list order. A segment that isn't in `segments` is never looked up, so it costs nothing.

```toml
[prompt]
preset = "powerline"          # "powerline", "chevrons", "pills", "plain" or "compact"
segments = ["path", "git", "duration", "az", "angular", "dotnet", "node"]   # also "diff", "exit", "time", "agents",
                                                                            # "aspire", "elevated", "session", "shell"
caps = "round"                # "round", "sharp" or "none"
glyphs = "nerd"               # or "plain"
duration_min = "500ms"        # "2s", "1m", or a number of seconds
newline = true                # the input on a line of its own (compact: false)
blank_line = "after_output"   # an empty line before a prompt: inside erikterm only after a command that printed
                              # something (elsewhere always); true: always, false: never
transient = true              # the prompt shrinks to the marker after Enter
fill = "soft"                 # coloured blocks inside erikterm: a quarter of the colour behind text in the full
                              # colour; "solid": the colour, with the background's as text (as in other terminals)
live = true                   # the prompt on screen follows its repository (zsh, PowerShell 7)
actions = true                # inside erikterm: point at a part for what it is, click it to act
frame = false                 # a connector before both lines: ╭─ and ╰─
filler = ""                   # between the left and the right side: one character, repeated ("·", "─")
marker = "❯"                  # where you type; "…", ">" or anything up to 8 characters
marker_color = "bright_black"
marker_error_color = "red"    # after a failed command
lead = ""                     # drawn before the segments, e.g. "󱞫"
lead_color = "blue"
title = "terminal in {folder}"   # the window title; {folder} and {path}. "" leaves it alone

[prompt.segment.path]
path_style = "short"          # "short", "full", "folder" (the last folder only) or "fit" (a third of the width)
max_folder_length = 30        # short: longer folder names between the first and the last become ..
icon = true                   # a folder icon in front (chevrons: on by default)
icon_color = "yellow"
context = true                # the icon and colour show root, a dev container, a Codespace or ssh

[prompt.segment.git]
show_status = true            # ↑↓ ≡ ≢
show_working = true
show_staging = true
show_untracked = true
show_stash = true
show_worktree = true
show_worktree_count = true
show_upstream_icon = false    # the GitHub, Azure DevOps, GitLab... icon
show_state = true             # rebase, merge, cherry-pick, revert, bisect
show_ci = true                # ✓ ✗ ● (inside erikterm)
show_drift = true             # · main −12
show_cleanup = true           # merged, in a linked worktree
branch_max_length = 50

[prompt.segment.dotnet]
show_target = true            # → net10
show_restore = true           # ⟳

[prompt.segment.node]
show_install = true           # ⟳

[prompt.segment.time]
style = "plain"               # "block", "plain" (coloured text) or "pill"
align = "right"               # "left" or "right" (the end of the first line)
color = "bright_black"
```

**Options any segment can take:**

| Option | Values | Default |
|---|---|---|
| `style` | `block`, `plain` (text in the segment's colour), `quiet` (the icon in colour, the text dim) or `pill` | `exit` and `time` are `plain`; the other right-hand segments are `quiet`; on the left they are `block` |
| `align` | `left` or `right` | `path`, `git`, `diff`, `elevated` and `session` are `left`; the rest are `right` |
| `color` | an ANSI colour | the segment's own; on a dark-surface block it also makes the block solid |

Colours are ANSI names: `black`, `red`, `green`, `yellow`, `blue`, `magenta`, `cyan`, `white`, each also as
`bright_…` (`gray` is `bright_black`), or a palette index from 0 to 15.

The right-hand segments end at the right edge of the first line. On a one-line prompt, zsh and fish put them at the
right of the input line (`RPROMPT`, `fish_right_prompt`); bash and PowerShell put them after the left-hand segments.

**Where the settings come from:**

- Outside erikterm, the prompt reads `[prompt]` from the config file: `--config-file`, `$ERIKTERM_CONFIG_FILE` or the
  usual place.
- Inside erikterm, it uses the running instance's settings, so a change applies at the next prompt.

## Example

Two lines with git, the last command's duration, Azure, Angular, .NET and Node.js, and the window title:

```toml
[prompt]
preset = "powerline"
segments = ["path", "git", "duration", "az", "angular", "dotnet", "node"]
title = "terminal in {folder}"
```

The look from before 1.11: every segment a solid block in one row, an empty line before every prompt:

```toml
[prompt]
fill = "solid"
blank_line = true

[prompt.segment.duration]
align = "left"

[prompt.segment.az]
align = "left"
# and the same for angular, dotnet and node
```

Notched blocks, an icon before them and a blue `…` to type at:

```toml
[prompt]
preset = "chevrons"
lead = "󱞫"
marker = "…"
marker_color = "blue"
```

## How it stays fast

**Inside erikterm**, the shell asks the running erikterm, which keeps what it found out about each folder and
repository:

- zsh and PowerShell 7 talk to erikterm's socket themselves, without starting a process (about 1 ms a prompt).
- bash, fish and Windows PowerShell 5.1 run `erikterm prompt print` (a few ms).

erikterm answers with what git said last time, then runs git again in the background just after the prompt. It runs
git at most once per repository at a time, so a large repository doesn't slow the prompt down. The same prompt in the
same state (folder, exit code, width, git's HEAD and index unchanged) is answered with the text it sent before, and
checked after.

After a command that changed the repository's state (a commit, checkout, `git add`, a fetch), the prompt waits for git
a moment, so it is current: up to 15 ms in zsh and PowerShell 7, which draw it again in place when git takes longer, and
up to 60 ms in the other shells. Whether the Aspire AppHost runs is looked up the same way: in the background, at
most every 3 seconds, from the process list (nothing is started). If erikterm doesn't answer within 100 ms, the prompt
is drawn the other way.

**Outside erikterm**, the shell asks the **prompt service** instead: `erikterm prompt serve`, one erikterm process per
user that answers prompts only, with the same caching as erikterm itself.

- It starts by itself: the first prompt that finds none draws the prompt the slow way (`erikterm prompt print`) and
  starts the service for the prompts after it.
- Its socket is `prompt-<id>.sock` in erikterm's runtime folder (`$XDG_RUNTIME_DIR/erikterm` on Linux, a folder only
  you can open). On Linux and macOS it answers only processes of the same user.
- It follows changes to `[prompt]` in the config file, and leaves after 30 minutes without a prompt.
- After an update it answers once more and leaves; the next prompt starts the new version.
- zsh and PowerShell 7 ask it over its socket; bash and fish run `erikterm prompt print`, which asks it.

**Which socket a prompt asks.** On Linux and macOS a prompt asks a socket, erikterm's or the service's, only when the
socket is your own (the socket itself, not a link to one) and sits in a folder that is yours alone: a real folder,
owned by you, closed to everyone else. That is how erikterm makes these folders, and it matters where there is no
`$XDG_RUNTIME_DIR` and the folder is under the shared temp directory. zsh checks this itself before each prompt, and
`erikterm prompt print` checks it for bash, fish and Windows PowerShell 5.1. PowerShell 7 asks who owns the socket and
its folder when it first uses a socket and again when the folder was replaced, since asking takes it milliseconds;
before every prompt it checks only that the socket is there and is not a link. On Windows the folder is inside your
own profile (`%LOCALAPPDATA%\erikterm`) and only a link is refused. A socket that fails the check is not asked: the
prompt is drawn by `erikterm prompt print` instead, a few milliseconds slower and otherwise the same. A root shell in
a pane (`sudo -s`) is such a case: the socket belongs to you, not to root, so root's prompt is drawn by root.

When the service can't start, `erikterm prompt print` does it all itself, giving git at most 300 ms. Past that it shows
only the branch, read from `.git/HEAD`.

**What git runs.** `git status --porcelain=v2 --branch --show-stash`, and beside it `git diff --numstat HEAD` when the
`diff` segment is on. erikterm and the prompt service share one answer per repository between all prompts and status
lines: they leave the lines out only in a repository of some 5,000 files or more, and only when none of them has shown
`diff` for ten minutes. In a repository of that size a `git ls-files --others` counts the untracked files beside
`git status --untracked-files=no`: the same numbers, sooner. That is left out for a look at a prompt that is already on
the screen, and when git's configuration sets `status.showUntrackedFiles`, `core.untrackedCache` or
`feature.manyFiles`, or the index has git's cache of untracked files.

The prompt also shows the branch only in a repository whose own configuration holds more than plain settings (a
content filter that isn't git-lfs or git-crypt, an ssh command, an include) and that you haven't trusted, because
`git status` could run what it names. A small lock (`⊘` without Nerd Font glyphs) stands where the counts would be.
Inside erikterm, pointing at it says why and a click brings the question back on the window's bar; the click types
nothing. In another terminal there is nobody to ask: list the folder in `git_trusted_folders` to get the full status
there. See [Repositories erikterm asks about](developer-tools.md#repositories-erikterm-asks-about).
Outside `git_trusted_folders` a submodule with uncommitted changes inside doesn't count as a change (one on another
commit does), because looking inside would run git with the submodule's own configuration.
The project files the prompt reads (`global.json`, `package.json`, `.nvmrc`, project files) count only when they
are ordinary files of at most 1 MB.

**Never out of date.** The prompt shows what git said last time. When git's run for this prompt finishes and changes
what the prompt shows (a new file, a branch now ahead), the prompt is redrawn in place. After that it follows its
repository for as long as it is on screen (`live`): a commit, checkout or `git add` by another pane or an agent shows
within two seconds, an edited or new file within two to thirty (git runs again after 2, 4, 8, 16 and then every 30
seconds while nothing changes, once per repository however many prompts show it).

| Shell | Redraw after git |
|---|---|
| zsh | yes, every change, also while you type: what you typed stays as it is |
| PowerShell 7 | the first change, from the second prompt of a session and while nothing is typed yet (PSReadLine doesn't redraw a line being edited from an event) |
| fish, bash, Windows PowerShell 5.1 | no: the next prompt shows it |

The redraw stops as soon as a command starts, so nothing is drawn over its output.

**Either way:**

- The rebase, merge, worktree, tag and remote details are read from files in the git directory.
- The drift from the default branch is one more `git rev-list` in the same background run as `git status`.
- The agent sessions are a directory listing and file times, kept for a few seconds.
- The .NET, Node, Angular and Azure lookups, ⟳ and the target framework read a few files, cached until they change.
- Drawing the line itself takes a few microseconds.
- git runs without the repository's own fsmonitor hook (`-c core.fsmonitor=`), as everywhere in erikterm.

## Notes

- **PowerShell:** put the line in `$PROFILE`. Windows PowerShell 5.1 and PowerShell 7 both work, in erikterm and in
  other terminals. The two-line prompt tells PSReadLine about its extra line.
- **bash:** command time is measured from bash 4.4 on (`PS0`); older versions show no duration.
- **fish:** fish 3 and 4 both work, with or without erikterm's shell integration. The transient prompt needs 4.1.
- **Loose annotated tags:** a tag created with `git tag -a` and not yet packed is not resolved from its tag object, so a
  detached HEAD on it shows the commit. `git pack-refs` or a fetch packs it.
- **Agent status line:** the status line for Claude Code and GitHub Copilot CLI uses the same presets and segment
  options. See [Coding agents](coding-agents.md#status-line-presets).
