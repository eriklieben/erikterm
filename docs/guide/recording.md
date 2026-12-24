# Recording panes

erikterm can record a pane to an [asciicast v2](https://docs.asciinema.org/manual/asciicast/v2/) file and play it back,
for demos and bug reports without a screen recorder. A recording is text: small, and anyone with erikterm or
[asciinema](https://asciinema.org) can play it.

## Recording

*Start Recording Pane* in the palette (or `Ctrl+Shift+Alt+R`, `ToggleRecording`) records the focused pane. The first
time in a session, a bar asks first: a recording saves everything the pane prints, including anything secret that
shows up on screen. Press *Start Recording* to go on.

While it records, a red *● REC 0:42* pill sits in the pane's top-right corner. Click it, press the key again or pick
*Stop Recording* to stop. A toast then names the file, with *Play* and *Open Folder*. A recording also stops when the
pane's program exits, and is finished when the pane closes.

The recording starts with the screen as it is, then everything the program writes, with its timing, and the pane's
size changes. What you type isn't recorded (it includes passwords), unless you ask for it:

```toml
recording_folder = "~/Videos/erikterm"   # unset: the videos folder's erikterm/, else ~/erikterm-recordings
recording_idle_limit = 2.0               # seconds: longer pauses are cut to this; 0 keeps every pause
recording_input = false                  # true: also keep what you type ("i" events)
```

Files are named after the start time and the pane's title: `2026-12-05-143012-make-test.cast`. The videos folder is
`XDG_VIDEOS_DIR` (usually `~/Videos`) on Linux, `~/Movies` on macOS and *Videos* on Windows. On Linux and macOS only
you can read a recording (mode 0600), and a folder erikterm makes for them is yours alone; a folder that already
exists keeps its permissions. Change a file's mode when you want to share it.

Recording never slows the terminal down: output is handed to a writer thread of its own. If the disk can't keep up,
output is left out of the file instead of making the pane wait; the file gets a marker where that happened, and the
toast says how much was dropped.

## Playing back

*Play Recording…* (`PlayRecording`) lists the recordings in the folder, newest first, and plays the one you pick in a
new tab. From a shell:

```sh
erikterm play 2026-12-05-143012-make-test.cast
```

| Key | |
| --- | --- |
| `Space` | Pause / resume |
| `←` / `→` | Back / forward 5 seconds |
| `+` / `-` | Faster / slower (¼× to 16×) |
| `q` | Quit |

The recording draws on the whole screen, so the player shows where it is in the window title: *▶ make-test · 0:42 /
2:05 · 2×*. Going back resets the terminal and replays from the start at once. Pauses longer than the recording's
`idle_time_limit` play as that limit. The pane isn't resized: when the recording was made at another size, the title
says so (*recorded at 120×40, pane is 100×30*), and lines may wrap differently.

`erikterm play` also plays asciicast v2 files from asciinema. Version 1 and version 3 files are refused with how to
convert them (`asciinema convert -f asciicast-v2 IN OUT`), and a broken file names the line that's wrong. A last line
cut off half way, as when erikterm or the machine stopped during a recording, is left out.
