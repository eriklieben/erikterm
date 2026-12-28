<p align="center">
  <img src="assets/icon/erikterm.svg" width="96" height="96" alt="erikterm icon">
</p>

<h1 align="center">erikterm</h1>

<p align="center">
  <strong>A fast, native terminal built in C# for me, Erik. And maybe for you?</strong><br>
  GPU-rendered, one small binary, and aware of the tools you run in it.
</p>

<p align="center">
  <a href="https://github.com/eriklieben/erikterm/actions/workflows/build.yml"><img src="https://github.com/eriklieben/erikterm/actions/workflows/build.yml/badge.svg?branch=main&amp;event=push" alt="Build status"></a>
  <a href="https://github.com/eriklieben/erikterm/releases"><img src="https://img.shields.io/github/v/release/eriklieben/erikterm?sort=semver&label=release" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/platforms-Linux%20%7C%20Windows%20%7C%20macOS-555" alt="Linux, Windows and macOS">
  <img src="https://img.shields.io/badge/.NET%2011-Native%20AOT-512BD4?logo=dotnet" alt=".NET 11, Native AOT">
  <a href="https://github.com/semantic-release/semantic-release"><img src="https://img.shields.io/badge/semantic--release-angular-e10079?logo=semantic-release" alt="semantic-release: angular"></a>
</p>

<p align="center">
  <a href="https://sonarcloud.io/summary/new_code?id=eriklieben_erikterm"><img src="https://sonarcloud.io/api/project_badges/measure?project=eriklieben_erikterm&metric=alert_status" alt="Quality Gate Status"></a>
  <a href="https://sonarcloud.io/summary/new_code?id=eriklieben_erikterm"><img src="https://sonarcloud.io/api/project_badges/measure?project=eriklieben_erikterm&metric=coverage" alt="Coverage"></a>
  <a href="https://sonarcloud.io/summary/new_code?id=eriklieben_erikterm"><img src="https://sonarcloud.io/api/project_badges/measure?project=eriklieben_erikterm&metric=reliability_rating" alt="Reliability Rating"></a>
  <a href="https://sonarcloud.io/summary/new_code?id=eriklieben_erikterm"><img src="https://sonarcloud.io/api/project_badges/measure?project=eriklieben_erikterm&metric=security_rating" alt="Security Rating"></a>
  <a href="https://sonarcloud.io/summary/new_code?id=eriklieben_erikterm"><img src="https://sonarcloud.io/api/project_badges/measure?project=eriklieben_erikterm&metric=sqale_rating" alt="Maintainability Rating"></a>
  <a href="https://github.com/eriklieben/erikterm/actions/workflows/codeql.yml"><img src="https://github.com/eriklieben/erikterm/actions/workflows/codeql.yml/badge.svg?branch=main" alt="CodeQL"></a>
  <a href="https://scorecard.dev/viewer/?uri=github.com/eriklieben/erikterm"><img src="https://api.scorecard.dev/projects/github.com/eriklieben/erikterm/badge" alt="OpenSSF Scorecard"></a>
</p>

<p align="center">
  <img src="docs/media/hero.webp" width="900" alt="erikterm with Neovim, a test run and a coding agent in split panes, and a build with a progress line in a second tab">
</p>

erikterm is a terminal emulator for Linux, Windows and macOS. It is compiled with Native AOT into a single binary of
about 12 MB, starts in tens of milliseconds, and draws nothing while it's idle. Beyond tabs and splits, it understands
what runs inside it: git and GitHub, Neovim, and coding agents such as Claude Code and Codex.

## Features

### Find anything in your history

Search the scrollback with `Ctrl+Shift+F`, or every pane in every tab and window at once with `Ctrl+Shift+S`, then
jump straight to the match.

<img src="docs/media/search.webp" width="900" alt="Searching a log for a word, then searching across all panes and jumping into the Neovim tab">

### Copy without the mouse

Quick select (`Ctrl+Shift+Space`) puts a label on every URL, path, commit hash and number on screen. Type the label to
copy it, or hold Shift to paste it straight into the prompt.

<img src="docs/media/quickselect.webp" width="900" alt="Labels appear on hashes, paths and a URL; one commit hash is pasted into git show">

### Keep an eye on your coding agents

erikterm sees which agents are working, finished, or waiting for you, in every tab. `Ctrl+Shift+A` lists them with
the ones that need you first, and `Enter` takes you there. It can also start an agent in a fresh git worktree and
resume your agents after a restart.

<img src="docs/media/agents.webp" width="900" alt="Several coding agents in three tabs change state; the agents overview lists the waiting one first and jumps to it">

### Watch your agents run commands

With `erikterm cli todo`, an agent keeps its list of steps in a pane beside it.
With `erikterm cli run`, an agent runs the tests or a dev server in a temporary pane beside it and gets the real exit
status. The pane closes by itself after success and stays after a failure, so you can read what went wrong. erikterm
offers to teach Claude Code, Codex, GitHub Copilot CLI and others how to use its panes with a
[small skill](docs/guide/coding-agents.md#teaching-agents-to-use-panes).

<img src="docs/media/run-pane.webp" width="900" alt="A coding session on the left; on the right a pane with a dashed frame shows a failed test run with exit status 1 and the keys to run it again, close it or keep it">

### Review a branch before you merge

`erikterm review` shows a branch's changes side by side, with noise such as whitespace dimmed, and tells you whether
it merges cleanly. Conflicts get a merge view of their own.

<img src="docs/media/review.webp" width="900" alt="erikterm review on a feature branch: file list, side-by-side diff and merge status">

### Every action, one keystroke away

The command palette (`Ctrl+Shift+P`) searches every action. Browsing themes previews each one live on your own
screen, and `Esc` puts everything back.

<img src="docs/media/palette.webp" width="900" alt="The command palette previewing several colour themes live across Neovim and a shell">

### Vim keys for the scrollback

`Ctrl+Shift+X` lets you move, jump between prompts, select and yank through the scrollback with the vim keys you
already know.

<img src="docs/media/vim.webp" width="900" alt="Vim mode jumping to a prompt and yanking a commit message">

### Images in the terminal

Programs can show images inline with the kitty graphics protocol, iTerm2 images or sixel.

<img src="docs/media/images.webp" width="900" alt="A tide chart drawn inline in the terminal, followed by a table">

### And more

- **Tabs, splits and windows:** drag a tab into its own window and back with its programs still running, zoom a pane,
  pick panes by letter, broadcast input, and restore your session after a restart.
- **Shell profiles:** right-click + for a tab with PowerShell, a WSL distribution, fish or a profile of your own, with
  its own folder, variables and colors.
- **Agents, day to day:** send a failed command and its output to an agent from the command's menu, and keep the
  computer awake while an agent works.
- **Shell integration:** jump between prompts, see which commands failed, and click file paths to open them in Neovim
  at the right line, or in your image viewer when it's a picture.
- **Shell prompt:** `erikterm prompt` gives zsh, bash, fish and PowerShell a fast prompt in your scheme's colours,
  with git, .NET and Node.js, in erikterm and in any other terminal. One line in `~/.zshrc` or `$PROFILE` sets it up:
  see [Shell prompt](docs/guide/prompt.md#setting-it-up).
- **Developer tools:** the git branch and status of every pane, and GitHub pull request and CI status, right in the
  tab bar. **Running Servers…** lists the dev servers in your panes with their ports, and opens them in the browser.
  `erikterm devcontainer` opens a shell in a dev container (docker or podman), and splits follow it there.
- **Rendering:** HarfBuzz shaping with ligatures, colour emoji, and box drawing that fills the cell at any line height.
- **Modern protocols:** the kitty keyboard protocol, synchronised output, OSC 8 links, OSC 52 clipboard, styled
  underlines and desktop notifications.
- **Scriptable:** `erikterm cli` controls panes, tabs and windows, runs a command in a pane and waits for it, and a built-in tmux emulation lets Claude Code's
  agent teams open their panes in erikterm.

## Install

### Arch Linux

Trust the repository's signing key once (fingerprint `D184 5ABF B3BA A7E3 A29B A1DA 2E14 70A4 5CE8 F07B`):

```sh
sudo pacman-key --recv-keys D1845ABFB3BAA7E3A29BA1DA2E1470A45CE8F07B
sudo pacman-key --lsign-key D1845ABFB3BAA7E3A29BA1DA2E1470A45CE8F07B
```

Then add the repository to the end of `/etc/pacman.conf`:

```ini
[eriklieben]
Server = https://github.com/eriklieben/packages/releases/download/arch
```

Then install, and later update with your normal `sudo pacman -Syu`:

```sh
sudo pacman -Sy erikterm
```

The packages and the database are signed with that key, so pacman's default `SigLevel` checks them. If the
keyserver can't be reached, add the key from the repository instead:
`curl -fsSL https://raw.githubusercontent.com/eriklieben/packages/main/eriklieben.asc | sudo pacman-key --add -`,
then `--lsign-key` as above. See [eriklieben/packages](https://github.com/eriklieben/packages) for details.

### Windows

With [Scoop](https://scoop.sh):

```powershell
scoop bucket add eriklieben https://github.com/eriklieben/packages
scoop install eriklieben/erikterm
```

Or download `erikterm-win-x64-setup.exe` from the [latest release](https://github.com/eriklieben/erikterm/releases/latest).
It installs into your user profile and needs no administrator rights. It isn't code-signed yet, so Windows may warn
before it runs. Check it first ([how](#check-a-download)):

```powershell
gh attestation verify erikterm-win-x64-setup.exe --repo eriklieben/erikterm --signer-workflow eriklieben/erikterm/.github/workflows/release.yml --source-ref refs/heads/main
```

### Other Linux distributions

Install SDL3, FreeType and HarfBuzz with your package manager, then unpack `erikterm-linux-x64.tar.gz` from the
[latest release](https://github.com/eriklieben/erikterm/releases/latest). Its `share/` folder has the desktop entry,
icons, shell integration and terminfo entry. Check the download first ([how](#check-a-download)):

```sh
gh attestation verify erikterm-linux-x64.tar.gz --repo eriklieben/erikterm --signer-workflow eriklieben/erikterm/.github/workflows/release.yml --source-ref refs/heads/main
```

### macOS

Install the libraries with `brew install sdl3 freetype harfbuzz`, then unpack `erikterm-osx-arm64.tar.gz` (Apple
silicon) or `erikterm-osx-x64.tar.gz` (Intel) from the
[latest release](https://github.com/eriklieben/erikterm/releases/latest), or [build from source](#build-from-source).
The binary isn't notarized yet: run `xattr -dr com.apple.quarantine erikterm` in its folder once. Apple silicon is
built and tested in CI; Intel is built and smoke-tested. Check the download before you remove the quarantine flag
([how](#check-a-download)):

```sh
gh attestation verify erikterm-osx-arm64.tar.gz --repo eriklieben/erikterm --signer-workflow eriklieben/erikterm/.github/workflows/release.yml --source-ref refs/heads/main
```

### Check a download

Every file of a release has a signed attestation that this repository's release workflow built it from `main`.
`gh attestation verify` ([GitHub CLI](https://cli.github.com)) checks it, and fails for a file that was changed or
built somewhere else. Without `gh`, compare the file with `SHA256SUMS` from the same release. That finds a broken
download, but not a release that was replaced as a whole:

```sh
sha256sum -c --ignore-missing SHA256SUMS         # macOS: shasum -a 256 -c --ignore-missing SHA256SUMS
```

```powershell
Select-String -Path SHA256SUMS -Pattern (Get-FileHash erikterm-win-x64-setup.exe).Hash   # prints the file's line when it matches
```

The packages above need none of this: pacman checks a signature, Scoop a hash.
[Verifying a download](docs/releasing.md#verifying-a-download) has the SBOMs and the check without GitHub.

## Build from source

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download), and SDL3, FreeType and HarfBuzz from your system's
package manager (`fontconfig` is used for font lookup on Linux).

```sh
git clone https://github.com/eriklieben/erikterm
cd erikterm
scripts/run.sh                                 # publish with Native AOT and start it
dotnet test --project tests/ErikTerm.Tests     # run the tests
```

The shipped binary uses no NuGet packages: SDL3, FreeType and HarfBuzz are loaded from the system.

## Getting started

| Keys | Action |
|---|---|
| `Ctrl+Shift+P` | Command palette: every action, searchable |
| `Ctrl+Shift+T` | New tab |
| `Ctrl+Shift+\` / `Ctrl+Shift+-` | Split right / down |
| `Ctrl+Shift+←↑→↓` | Move between panes |
| `Ctrl+Shift+F` | Search the scrollback |
| `Ctrl+Shift+S` | Search every pane |
| `Ctrl+Shift+Space` | Quick select: copy a URL, path or hash by its label |
| `Ctrl+Shift+X` | Vim mode for the scrollback |
| `Ctrl+Shift+A` | Coding agents, waiting ones first |

On macOS, Cmd takes the place of Ctrl+Shift. The [guide](docs/guide/keys.md) lists every key.

The first time erikterm starts, while there is no config file yet, a note in the corner of the window names the keys
for the command palette and the settings page (`Ctrl+,`). It shows once and goes away by itself.

Settings live in `~/.config/erikterm/erikterm.toml` and apply as soon as you save. Setting names follow wezterm's,
and [`erikterm.example.toml`](erikterm.example.toml) lists every option.

## Documentation

- [User guide](docs/README.md): keys, panes and tabs, sessions, shell profiles, shell integration, developer tools,
  coding agents, configuration and scripting.
- [FAQ](docs/faq.md): ssh and TERM, how erikterm compares, where settings live, and privacy: erikterm sends no
  telemetry.
- [Developing erikterm](docs/development/README.md): architecture, building and debugging.
- [Testing and benchmarking](bench/README.md): the test suite, benchmarks and the Windows and macOS test plan.
- [Contributing](CONTRIBUTING.md) and [reporting a security problem](SECURITY.md).

## License

erikterm is released under the [MIT License](LICENSE). Third-party components and their licenses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
