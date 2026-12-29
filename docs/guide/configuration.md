# Configuration

erikterm reads its settings from `~/.config/erikterm/erikterm.toml`. Setting names match wezterm's, and saving the
file applies changes right away. [`erikterm.example.toml`](../../erikterm.example.toml) lists every option with its
default.

## The settings page

`Ctrl+,` (or **Settings** in the palette) opens every setting in a tab of its own, grouped, each with what it does
and its default. Arrow keys change a value and save it right away, so the open windows show it at once; `r` puts a
setting back to its default, `u` undoes the last change and `/` searches. Tables such as `[colors]` and `[keys]` open
in your editor. The page changes only the line of the setting, so your comments and the order of the file stay as
they were. It also runs on its own: `erikterm settings`.

## The config file

Use `--config-file PATH` or `$ERIKTERM_CONFIG_FILE` to read another file. If that file does not exist, erikterm says so
(on stderr and in a toast) and starts with the built-in settings. A small example:

```toml
color_scheme = "Catppuccin Macchiato"
window_background_opacity = 0.75   # transparent window; blur is up to the compositor
window_unfocused_opacity = 1.0     # solid while another window has the keyboard
window_decorations = "NONE"
default_cursor_style = "BlinkingBar"
cursor_blink_style = "phase"       # a smooth, breathing blink instead of on/off
cursor_thickness = "1.5px"         # a thinner bar (points, or "0.1cell")
font = "JetBrainsMono Nerd Font"
font_size = 11
line_height = 1.25
inactive_pane_hsb = { saturation = 0.9, brightness = 0.35 }
command_palette_bg_color = "#1e2030"

[colors]
split = "#b7bdf8"
```

If a setting is unknown or has a bad value, erikterm reports it with its line number (and a "did you mean" for near
misses) and skips it; the rest of the file still applies. A font that isn't installed is reported too. The first
problem shows as a toast, and *Show Config Problems* in the palette lists them all, each with its line number;
`Enter` on one opens the file at that line. If you save a file with a syntax error, every window keeps its current
settings.

## Overriding settings for one run

`--set KEY=VALUE` applies a setting on top of the file, for this window and the windows it opens, and survives config
reloads. You can repeat it; `--config KEY=VALUE` (wezterm's spelling) works too. The value is TOML, and anything that
isn't valid TOML is taken as a string, so quotes are optional:

```sh
erikterm --set font_size=13 --set color_scheme=Tokyo Night
erikterm --set 'color_scheme="Tokyo Night"' --set colors.split='#b7bdf8' --set 'window_padding={ left = 2 }'
```

A dotted key (`colors.split`) changes one entry of a table; an inline table replaces the whole value. In
[vim mode](vim-mode.md), `:set` does the same for the running session.

## Readable text

`minimum_contrast` makes text at least that readable against its background, by moving its color toward white or
black only as far as needed, so it keeps its hue.

```toml
minimum_contrast = 4.5   # 1 = off; 4.5 is WCAG AA, 7 is AAA
```

When you don't set it, the color scheme decides: the built-in schemes bring 4.5, so text in a prompt or statusline
block stays readable in every one of them, and keep text at 3:1 in an inactive pane after `inactive_pane_hsb` dims it;
a scheme file brings none (1). Whatever you set wins, so `minimum_contrast = 1` turns it off for the built-in schemes
too, and a value of your own leaves inactive panes dimmed as they are.

Hidden text stays hidden, and images, color emoji, box drawing and powerline glyphs keep their colors.

## Following the system's accessibility settings

erikterm reads three settings from your system and acts on them. You don't need to change the config for this:

```toml
reduce_motion = "auto"   # "on" / "off" override the system
high_contrast = "auto"   # "on" / "off" override the system
text_scale = "auto"      # "off" keeps the font sizes as set
```

They work on top of your other settings. Reduce motion makes erikterm behave as if `animation_duration_ms = 0`, but
your `animation_duration_ms` stays in the file, and it's used again when reduce motion goes off.
[Accessibility](accessibility.md#following-the-system) says which system setting each one follows.

## Padding

`window_padding` is the room between the window's edge and the text, in pixels: one number, or a table.

```toml
window_padding = { left = 6, right = 6, top = 6, bottom = 6 }
window_padding_color = "background"   # "extend": the color of the program next to it
```

A program that paints its own background, such as Neovim with a color scheme that isn't your terminal's, btop or
lazygit, sits in a frame of the terminal's background: the padding, plus the few pixels at the right and bottom where
no whole cell fits. With `window_padding_color = "extend"` that room takes the program's color instead: every row
carries the background of its first and last cell out to the sides, and the first and last row carry theirs up and
down, so a status line reaches the window's edge in its own color. Only a row that is painted at both ends counts.
A full-screen program paints every cell; a line of shell output with a colored word ends in the terminal's own
background and leaves the padding as it was. The gap between two panes always stays, and above the panes the color
reaches the window's edge only while no tab bar is showing.

## Screensaver

`screensaver_after` sets how many minutes a window waits without a key, click, wheel or mouse move before digital
rain covers it. It's off by default (`0`); the settings page has it under Window, and **Start Screensaver** in the
command palette shows it right away.

```toml
screensaver_after = 15
```

Output from programs doesn't count as activity, so a long build or a working agent doesn't hold it back. All windows
share one idle time: the rain starts in all of them together, and a key, click, wheel or mouse move in any window ends
it everywhere. That input isn't passed on to the program underneath. It doesn't start, and it ends, while an agent
waits for you or a question bar is showing. News such as "Claude finished" doesn't stop it: the rain shows it
itself (below). Reduce motion turns it off.

The rain falls over your color scheme's own background, in whichever of the scheme's two greens stands out more
against it, so it suits dark and light schemes alike. More settings change it:

```toml
screensaver_color = "#a6e3a1"      # the rain's colour instead of the scheme's green
screensaver_unfocused_only = true  # the window you were typing in never starts it
screensaver_glyphs = "screen"      # katakana (default), binary (0 and 1) or screen: your own text, revealed by the drops
screensaver_clock = true           # the time in the middle of the rain
screensaver_style = "dim"          # no rain: nearly black, with only the clock and the agents' line
```

The rain over a pane whose agent finished a turn turns the "done" blue, so you can see which one is ready. The `dim`
style has no motion at all and redraws once a second: a nearly black window (your theme's background, darkened), with nothing of it showing through and nothing
in a fixed place, only the clock and the agents' line, dimmed, which move a little every minute so no pixel stays lit
for hours (kind to OLED screens). The agents' line names the finished ones: "1 agent · 1 done · ready: Claude in api".

`starfield` flies you through stars, and `aquarium` gives each agent a fish: a working agent's darts about, a finished
one's floats up to the surface and glows. Every style takes its colors from your theme.

The command palette switches between them: **Screensaver: Digital Rain**, **Binary Rain**, **Rain of Your Own Text**,
**Dim**, **Starfield** and **Aquarium** save the choice in your config file and show it right away, and **Screensaver Clock: On / Off** turns
the clock on and off.

While the window has agents, a line near the bottom of the rain says what they are doing, such as
"3 agents · 2 working · 1 done", so you can see from across the room whether one finished. On battery the rain
moves at 10 frames a second instead of 20.

## Color schemes

**Browse Themes…** in the palette (`BrowseThemes`) lists every scheme with live preview: move through the list to
try one, `Enter` keeps it for this session, `Esc` goes back. It includes the built-in schemes, your own files and wezterm's.

[Color schemes](themes/README.md) shows each built-in scheme, where it comes from, its accent and its contrast.

### A scheme for light and one for dark

`color_scheme` can name two schemes, one for when your system is in dark mode and one for light mode:

```toml
color_scheme = { dark = "Catppuccin Macchiato", light = "Catppuccin Latte" }
```

- erikterm starts with the one that fits and switches when the system switches, in every window and pane. Programs
  that asked for it (mode 2031) are told, as after any other change of scheme.
- With only `dark` or only `light`, that scheme is used for both.
- `[colors]` goes on top of both schemes.
- The settings page shows and changes the one in use (started by hand, `erikterm settings` takes
  `--system-theme light` or `dark` for that, and `dark` without it). A theme picked in Browse Themes lasts until the
  system switches.
- Where the mode comes from: the app mode under *Personalization › Colors* on Windows, the appearance on macOS, and
  the desktop's settings portal on Linux (GNOME, KDE and others that have xdg-desktop-portal). When the system doesn't
  say, for example on a Linux desktop without the portal or with no preference set, erikterm uses `dark`.
- A profile's own `color_scheme` is one name.

### Your own scheme files

erikterm loads wezterm-format scheme files from `~/.config/erikterm/colors/*.toml` (Windows:
`%APPDATA%\erikterm\colors`; also `colors/` next to `--config-file`) and from `~/.config/wezterm/colors/*.toml`, so
your wezterm schemes just work.

```toml
[colors]
foreground = "#ebdbb2"
background = "#282828"
cursor_bg = "#fe8019"            # also cursor_fg, cursor_border, selection_bg, selection_fg, split
ansi    = ["#282828", "#cc241d", "#98971a", "#d79921", "#458588", "#b16286", "#689d6a", "#a89984"]
brights = ["#928374", "#fb4934", "#b8bb26", "#fabd2f", "#83a598", "#d3869b", "#8ec07c", "#ebdbb2"]

[metadata]
name = "Gruvbox Dark"            # else the file name
```

- `color_scheme = "Gruvbox Dark"` picks it. A file scheme replaces a built-in one with the same name.
- Saving a scheme file reloads it, like the config. Errors are reported like config errors.
- `selection_fg` colors selected text (without it, text keeps its colors). `cursor_border` is the cursor's outline in
  unfocused panes.
- Your config's own `[colors]` wins over the scheme.
- Other wezterm keys (`tab_bar`, `indexed`, …) are ignored.

### Downloading more schemes

*Download More Color Schemes…* at the top of Browse Themes fetches the
[iTerm2-Color-Schemes](https://github.com/mbadolato/iTerm2-Color-Schemes) catalogue (MIT licensed; its `LICENSE` is
saved with the files). It needs `git`, and nothing touches the network until you press *Download*.

The files go to `~/.config/erikterm/colors/iTerm2-Color-Schemes` (the `colors/` directory next to your config file).
Downloading again updates them, and deleting the directory removes them. Your own scheme files win over a catalogue
scheme with the same name. A catalogue scheme named like a built-in one (Dracula, Nord, …) is left out: the built-in
keeps its accent and contrast. To use the catalogue's version anyway, copy its file into `colors/` yourself.
