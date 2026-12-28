# erikterm documentation

New to erikterm? Start with the [README](../README.md) to install it, then [Panes, menus and keys](guide/keys.md).

## Using erikterm

- [Platform notes](guide/platforms.md): Linux, macOS and Windows specifics.
- [Panes, menus and keys](guide/keys.md): every default key, panes, tabs and menus.
- [Vim mode](guide/vim-mode.md): move, select, search and copy through the scrollback with vim keys.
- [Multiple windows](guide/windows.md): several windows in one process, and moving tabs between them.
- [Sessions](guide/sessions.md): restoring windows, tabs, panes and agents after a restart.
- [Project layouts](guide/layouts.md): saving a tab's panes and their commands, and opening them again in one go.
- [Shell profiles](guide/profiles.md): PowerShell, WSL, fish and your own shells, from the + button, the palette or a key.
- [Links and shell integration](guide/shell-integration.md): prompt marks, hyperlinks, quick select, file links and snippets.
- [Shell prompt](guide/prompt.md): `erikterm prompt`, a prompt for zsh, bash, fish and PowerShell in your scheme's colours.
- [Developer tools](guide/developer-tools.md): git and GitHub status, Neovim, running servers, dev containers, drag and drop.
- [Compare and merge](guide/compare-and-merge.md): side-by-side review and conflict resolution.
- [Recording panes](guide/recording.md): record a pane to an asciicast file and play it back, for demos and bug reports.
- [Coding agents](guide/coding-agents.md): agent status, permission prompts, commands in visible panes, the erikterm skill, staying awake, worktrees and resuming.
- [Notifications](guide/notifications.md): info bars, the notification panel and desktop notifications.
- [Images](guide/images.md): kitty graphics, iTerm2 and sixel images.
- [Terminal type and terminfo](guide/terminfo.md): TERM and the terminfo entry.
- [Configuration](guide/configuration.md): the config file and its options.
- [Color schemes](guide/themes/README.md): the built-in schemes, their origins, accents and contrast.
- [Scripting](guide/scripting.md): `erikterm cli`, running a command and waiting for it, the tmux emulation and Neovim splits.
- [Compatibility](guide/compatibility.md): the escape sequences and protocols erikterm supports.
- [Accessibility](guide/accessibility.md): contrast, text size, motion and the cursor; screen readers on Windows (new).
- [FAQ](faq.md): ssh and TERM, how erikterm compares, where settings live, resetting, telemetry (none).

## Working on erikterm

- [Developing erikterm](development/README.md): architecture, building and debugging.
- [Testing and benchmarking](../bench/README.md): the test suite, benchmarks and the Windows and macOS test plan.
- [Code analysis](development/code-analysis.md): CodeQL, OpenSSF Scorecard, SonarQube Cloud and dependency updates.
- [Fuzzing](development/fuzzing.md): what is fuzzed, the weekly CI run, how findings stay private, running it locally.
- [The Windows console host](development/windows-console-host.md): why erikterm ships its own ConPTY, and what it taught us about performance.
