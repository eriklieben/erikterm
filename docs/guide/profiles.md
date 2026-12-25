# Shell profiles

A profile is a named way to start a pane: zsh or fish, PowerShell or Command Prompt, an Ubuntu in WSL, or a shell of
your own with its folder, variables and colors. erikterm finds the shells on your machine and adds the profiles from
your config; you open a tab or a split with any of them.

## Opening a tab or split with a profile

- **Right-click the tab bar's +** for the list of profiles. The default one is marked; *New Tab with Profile…* at the
  bottom opens the same list in the palette. A left click on + still opens a tab with the default.
- **The palette** (`Ctrl+Shift+P`) has *New Tab: NAME*, *Split Right: NAME* and *Split Down: NAME* for each profile.
  The detail shows what it runs.
- **Key bindings** take a profile's name:

  ```toml
  [keys]
  "CTRL+ALT+u" = "NewTabWithProfile(WSL: Ubuntu)"
  "CTRL+ALT+p" = "SplitHorizontalWithProfile(PowerShell)"   # a split to the right
  "CTRL+ALT+f" = "SplitVerticalWithProfile(fish)"           # a split below
  "CTRL+SHIFT+SPACE" = "NewTabWithProfile"                  # no name: pick one
  "CTRL+ALT+s" = "SwitchPaneProfile"                        # this pane becomes another profile (below)
  ```

- **The command line:** `erikterm --profile NAME` opens a window running that profile. With `single_instance` (the
  default) and erikterm already running, the running process opens the window. A start that restores your session
  opens the profile as a new tab after the restored ones.

A new tab or split with a profile starts in the profile's `cwd` when it has one, else where the focused pane is, like
any new tab.

## Switching a pane to another profile

*Switch Pane To: NAME* in the palette (or `SwitchPaneProfile(NAME)` in `[keys]`; no name shows the list) replaces
the focused pane's shell with the profile's, in place: the pane keeps its spot and size. The pane's current profile
isn't offered.

- When only the shell runs in the pane, it switches at once. When a program runs (Neovim, a build, a coding agent),
  the same bar as closing a busy pane asks first: Enter switches, Esc cancels.
- The output stays: the new shell starts below it, after a dim line "— switched to NAME —". Scrollback is kept.
- It stays in the pane's folder when the new profile can use it, even when the profile has a `cwd` of its own (that
  one is for new tabs and splits); else it starts in the profile's `cwd`, else the default.
  On Windows, across the WSL boundary:
  - PowerShell or cmd to WSL: the Windows folder is passed as `wsl.exe -d NAME --cd C:\Users\x\src`, which WSL
    opens as `/mnt/c/Users/x/src`. A `\\wsl$\NAME\home\x` folder of that distribution becomes `/home/x`.
  - WSL to a Windows shell: `/mnt/c/Users/x` becomes `C:\Users\x`, and `/home/x` becomes `\\wsl$\NAME\home\x`.
    The WSL folder is only known when the shell inside reports it (OSC 7; erikterm's shell integration isn't
    loaded inside WSL).
  - Between two distributions only `/mnt/…` drives carry over; otherwise WSL starts in its own default folder.
  - A WSL profile's own `--cd` or `~` is replaced by the pane's folder; without a usable folder it is kept.
- The pane remembers the new profile: its colors and tab icon change, *Restart Pane* starts it again, and sessions and
  layouts save it. The tab keeps its color.

## Found shells

| Platform | Profiles |
|---|---|
| Linux, macOS | The login shells in `/etc/shells` that exist, named by their program (`zsh`, `bash`, `fish`), your own shell (`$SHELL`) first. `/bin/zsh` and `/usr/bin/zsh`, or a link to a shell already listed, count once. macOS starts them as login shells. |
| Windows | `PowerShell` (PowerShell 7), `Windows PowerShell`, `Command Prompt`, `Git Bash` when Git for Windows is installed, and `WSL: NAME` for each WSL distribution (started with `wsl.exe -d NAME`; Docker Desktop's own distributions are left out). |

The shells are looked up once per run. WSL's list comes from `wsl.exe` in the background, so a distribution can take a
moment to show up in the menus right after erikterm starts.

## Your own profiles

`[[profile]]` tables in the config add profiles, or change the found one with the same name:

```toml
default_profile = "WSL: Ubuntu"      # what new tabs and panes start

[[profile]]
name = "Ubuntu (work)"
command = ["wsl.exe", "-d", "Ubuntu", "--cd", "~"]
color_scheme = "Tokyo Night"
icon = "🐧"
color = "yellow"

[[profile]]
name = "zsh"                         # the found zsh, with its own folder and variables
cwd = "~/src"
env = { EDITOR = "nvim" }

[[profile]]
name = "Command Prompt"
hidden = true                        # not offered
```

| Field | What it does |
|---|---|
| `name` | Required. What the menus show and what `default_profile`, `--profile` and the key bindings use (any case). |
| `command` | What it runs: a list of words as is, or a command line (`"pwsh -NoLogo"`, double quotes group words). A path with spaces that exists may be written as one string. Optional when it changes a found shell. |
| `cwd` | Where its tabs and splits start (`~` works). Default: where a new tab would start anyway. |
| `env` | Variables for its panes, on top of `set_environment_variables`. |
| `color_scheme` | Colors for its panes only; the rest of the window keeps the window's scheme. One name: a profile doesn't follow the system's dark and light mode. |
| `icon` | A short text, such as an emoji or a Nerd Font glyph, before the tab's title while one of its panes has focus. |
| `color` | The color of a tab it opens, like *Set Tab Color…* (a color name or `#rrggbb`). |
| `hidden` | `true` hides the found shell with this name. |

Your profiles come first in the menus, in the config's order, then the found shells.

## The default profile

`default_profile = "NAME"` picks the profile that `Ctrl+Shift+T`, the splits, a new window and the + button start.
Without it, erikterm runs `default_prog`, else your login shell, exactly as before profiles existed. A name that
matches no profile gives one message and the same fallback.

## What else follows the profile

- **Shell integration** loads for a profile's zsh, bash, fish or PowerShell as it does for the default shell (see
  [shell integration](shell-integration.md)); *Restart Pane* starts the profile again with it.
- **Sessions:** a restored pane opens with its profile again, so WSL comes back as WSL. A profile that is gone from the
  config gives the default instead. See [Sessions](sessions.md).
- **Project layouts:** a pane's profile is saved as `profile = "NAME"` in the [layout file](layouts.md#the-file).
