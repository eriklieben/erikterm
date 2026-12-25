# Security

## Supported versions

Security fixes go into the next release only: update to the latest release to get them.

| Version | Supported |
| --- | --- |
| latest release | yes |
| older releases | no |

## Reporting a vulnerability

Please **don't open a public issue** for a security problem. Report it privately through GitHub:
[Report a vulnerability](https://github.com/eriklieben/erikterm/security/advisories/new) (Security tab →
"Report a vulnerability").

Include what you can of:

- the erikterm version (`erikterm --version`), or the diagnostics from *Help › About erikterm* (`Ctrl+C` copies them);
- the operating system, and on Linux the compositor or window manager;
- steps to reproduce or a proof of concept, and the impact you see. For erikterm that's usually something printed in
  a terminal that does more than show text: reads a file, sets or reads the clipboard, types a command, or reaches
  the control socket.

You'll get an acknowledgement within a week. Once a fix is ready, it is released and a GitHub security advisory is
published, crediting you unless you prefer otherwise.

## What erikterm protects against

erikterm runs the programs you start, as your user. The text it shows comes from anywhere: a remote host, a file you
`cat`, a log, a web page you `curl`. So the rule is that output can't act for you. The design notes behind that:

- **Clipboard (OSC 52).** A program can ask to set the clipboard; erikterm asks you first by default. Programs can
  never read it. [Clipboard from programs](docs/guide/shell-integration.md#clipboard-from-programs).
- **Pasting.** Escape sequences and control characters other than Tab and Enter are removed from every paste, drag
  and drop, quick select and `erikterm cli send-text`, so pasted text can't press keys. Only a line feed, a
  carriage return or the two together are sent as Enter. Several lines from the
  clipboard into a program that doesn't use bracketed paste, where each line would run as it arrives, are pasted only
  after you confirm. [Pasting](docs/guide/shell-integration.md#pasting).
- **Links.** Anything can print a link. A link never starts a program, the hover hint always shows the host it leads
  to, a file name with a control character is never typed into your editor, and on Windows a path on a network
  server is never looked at. [Link security](docs/guide/shell-integration.md#link-security).
- **Command lines and directories (OSC 133, OSC 7).** Shell integration reports which command ran and where the
  shell is, and anything printed can send the same sequences. erikterm keeps a command line (Recent Commands, a saved
  layout) only when the report carries the key it gave the pane's own shell, and uses a reported directory only with
  that key or when it is where the pane really is. *Run again* never runs a line that wasn't shown in full.
  A report without the key still decides what is shown: a command's output can make up its own exit status and the
  command text in hints and notifications. Nothing of that is run, typed or stored.
  [Your shell's key](docs/guide/shell-integration.md#your-shells-key).
- **Git in folders you didn't choose.** erikterm runs git on its own wherever a pane is, and a repository's
  configuration can name programs for git to run. Its own git runs no hook, file system monitor, signature checker
  or fetch, and reads a work tree only where the repository's configuration holds nothing but settings known to be
  harmless. Anywhere else it shows the branch only and asks once whether you trust the repository; a scheduled run,
  which can ask nobody, doesn't commit there. [Repositories erikterm asks
  about](docs/guide/developer-tools.md#repositories-erikterm-asks-about).
- **Kitty images from files.** Images sent as a file path, temp file or shared memory are off by default, or anything
  printed could make erikterm read your local files. When on, only regular, non-empty files are read.
  [Supported protocols](docs/guide/images.md#supported-protocols).
- **Control socket.** `erikterm cli` and the tmux emulation talk to a socket that is mode 0600, in a 0700 directory
  that must be owned by you and must not be a symlink. Anything that reaches it can start programs as you (in a new
  pane, a split, or in place of the program a pane runs), close panes and list them. Reading a pane, typing into one
  and sending text to a coding agent ask you first, unless the request comes from that pane itself, a pane it opened
  or its agent team (`remote_control = "ask"`, the default; `"full"` never asks). So keep the socket out of sandboxes
  and containers that shouldn't be able to start programs outside them. [Who may read and type into a
  pane](docs/guide/scripting.md#who-may-read-and-type-into-a-pane), [Control
  socket](docs/development/README.md#how-things-work-inside).
- **The prompt's socket.** The prompt's clickable parts carry a key per pane, given only to a shell that runs in
  that pane. A shell asks a socket for its prompt only when the socket is your own, in a folder that is yours alone
  (Linux, macOS).
- **Dev containers and ssh.** `erikterm devcontainer` runs the devcontainer CLI for a folder only after you answered
  yes to a question that lists what the folder's configuration does on your machine (a command outside the
  container, folders from outside the project, engine options and rights). The list covers the configuration file
  only: the image, a Dockerfile, a compose file and features can ask for more, so answer yes only for a project you
  trust. The answer is kept per folder until those parts change. `erikterm ssh` and `erikterm devcontainer` remove
  the pane's shell key from their environment before they start any program.
- **Files erikterm writes.** The session, command history, crash logs, review comments, recordings and the exports
  vim mode opens in an editor are created for your user alone (mode 0600 on Linux and macOS; on Windows they get
  their folder's permissions, like any file there), and so is the state folder they are in (mode 0700), whichever
  part of erikterm makes it first. Temporary working copies go into a folder of their own that only you can open.
  The merge tool writes a resolved file only inside the work tree, never where a linked folder leads.
- **Notifications.** Text from programs is escaped and length-capped, and desktop notifications are rate-limited.
  [How things work inside](docs/development/README.md#how-things-work-inside).
- **Theme catalogue.** Downloaded with a shallow HTTPS clone with hooks, redirects and symlinks off, size caps, and a
  check of every file. [How things work inside](docs/development/README.md#how-things-work-inside).
- **Limits.** Decoded images are capped at 320 MB per terminal and 50 megapixels per image, and an image may have at
  most 16384 pixels for every byte that was sent for it (1024 for a JPEG), so a header can't claim a size its data
  doesn't pay for. Input waiting for a program that stops reading is capped at 16 MB, so output can't exhaust memory.
  Output held for a synchronized update is released at 8 MB or after 150 ms, a read (64 KiB) at a time with the
  window free to draw and take input in between; an image placement of any height scrolls no more than one screen;
  and a repeat sequence writes a screenful at most, a row at a time.

## Privacy

erikterm sends no telemetry: no analytics, no crash reports, no update checks. It has no HTTP client. Crash logs and
the saved session stay on your machine. It only uses the network through programs you installed, for a feature that
needs them: `gh` for the GitHub status of your branch (`github_status = false` turns it off), `git` when you download
color schemes, fetch in the review screen or push a worktree, `ssh` for `erikterm ssh`, and docker or podman for
`erikterm devcontainer`. [FAQ](docs/faq.md#does-erikterm-collect-telemetry) has the details.

## Checking a download

Every file of a release is built by this repository's release workflow and has a signed attestation that says so.
[Check a download](README.md#check-a-download) has the command; the pacman package is signed, and Scoop and winget
check a hash.

## What is not a vulnerability

- **Code you run.** A program you start in erikterm can do what your user can do, including driving erikterm through
  its control socket. A program in one pane can start programs in new panes and close the others; with
  `remote_control = "ask"` it has to ask before it reads or types into them. That question is a check on programs
  that behave, not a wall: a program running as you can change your settings, too. On Windows this holds more
  broadly: a program running as you at the same integrity level can read and change the memory of your other
  programs, erikterm included, so there the question stops programs that behave and programs that are restricted
  (a sandbox, a lower integrity level, another account), not one that sets out to get around it.
- **A program inside a sandbox that was given the control socket.** It can start programs outside the sandbox. Don't
  share the socket's folder with it.
- **erikterm run as administrator on Windows.** The control socket and the tmux emulation's folder are in
  `%LOCALAPPDATA%\erikterm`, which your programs that don't run as administrator can write to as well, so they can
  ask an elevated erikterm to start a program. Don't run erikterm elevated; start the elevated shell inside it
  instead.
- **Settings you turn on.** `osc52 = "allow"`, `paste_sanitize = false`, `paste_confirm_multiline = false`,
  `allow_kitty_file_transmission = true` and a folder in `git_trusted_folders` switch a protection off on purpose.
- **A repository you trusted.** After *Trust*, in a folder of `git_trusted_folders`, or once you ran git in it
  yourself, erikterm's git runs what the repository's configuration names, as your own git does there.
- **Git variables erikterm was started with.** `GIT_DIR`, `GIT_WORK_TREE` and the like in erikterm's own environment
  reach the git it starts, as they reach every program started from there. A repository or a program in a pane
  can't set them; don't start erikterm from a shell that has them (inside a git hook, say).
- **The pane's key, seen by programs in the pane.** The key that marks a shell's reports is in the pane's
  environment until an integration script takes it out, and stays there where none runs (a shell erikterm has no
  script for, `shell_integration` off). A shell's trace (`set -x`) prints it, and a recording of the pane then holds
  it. Text that is only printed can't learn it.
- **A file type the system opener runs that erikterm doesn't know.** With `editor_open = "system"` or `"none"` a
  file link goes to the system's opener unless its type is on erikterm's list of types that start a program. That
  list can't know every type a machine has a program registered for (a script type tied to an interpreter, say).
  On Windows, how the file manager reads such a path when it has a comma in it has not been tried. With the
  default, `editor_open = "nvim"`, a file opens in your editor instead.

Found a way around one of the protections above? Please report it as described above.
