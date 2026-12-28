# Developer tools

erikterm works with git, the GitHub CLI, Neovim and dev containers when they are installed: file and commit links
open where you want them, and tabs show the branch, changes and CI state.

## File links

Paths in output are links when the file exists: `path:line[:col]`, compiler errors like `File.cs(12,5): error …`,
.NET stack frames, Python tracebacks, plain paths, and the `a/` / `b/` paths of `git diff`. Relative paths are looked
up from the pane's directory, then the repository root.

`Ctrl+click` opens the file at that line in the Neovim running in the same tab, and focuses it. Without one, it opens
`nvim +line` (or `$VISUAL` / `$EDITOR`) in a split. Right-click for *Open in Neovim*, *Open in New Split* and *Copy
path:line*.

Only text opens in the editor. An image, a PDF, an archive or any other file that isn't text opens in the app your system
has for it (`xdg-open` on Linux, so `xdg-mime default imv.desktop image/png` changes which). The file's content decides,
not its name. An SVG opens as an image, unless the path has a line number. *Open in New Split* always uses the editor.

```toml
editor_open = "nvim"   # or "split", "system", "none"
```

`file://` hyperlinks a program prints (OSC 8) open the same way, at the line their fragment gives (`#L12`). See
[Hyperlinks](shell-integration.md#hyperlinks-osc-8). Files that would run as programs are never handed to
an app. A file whose name holds a control character opens in a split of its own, never in the running Neovim, and on
Windows a path on a network server (`\\server\share\…`) is not a link: see
[Link security](shell-integration.md#link-security).

For the running Neovim to be found, load `contrib/nvim/erikterm.lua` (see
[Scripting](scripting.md#neovim-smart-splitsnvim-across-neovim-splits-and-erikterm-panes)).

## Git status

Each pane's repository shows as a badge on its tab: branch, `↑ahead ↓behind` and `●changes`. For a few seconds after
it changes, a pill in the pane's corner shows the breakdown: `+` staged, `` changed, `` untracked, `!` in conflict. There's no
badge outside a work tree, in a bare repository, or when `git status` is too slow (a huge repository).

The palette has *Git: Status*, *Git: Diff* and *Git: Log* (in a split, through `delta` when installed), *lazygit* and
*tig* when installed, *Refresh Status* and *Copy HEAD Commit Hash*.

```toml
git_status = true
```

### What erikterm's own git never runs

erikterm runs git on its own, in whatever folder a pane is in: for this badge, the [prompt](prompt.md), the
worktree lists and the conflict warning. A repository's configuration can name programs for git to run, and a
folder you only unpacked or cloned is not yours to trust yet. So the git that erikterm starts itself never runs a
hook (one in the hooks folder or one named in the configuration), a file system monitor, a signature checker or a
remote's helper from the repository's configuration, doesn't fetch missing objects, doesn't pass files through
content filters when it tries out a merge for the conflict warning, and doesn't take a folder inside a checkout that
merely looks like a git directory for the repository. It doesn't run git inside submodules either, whatever a
submodule's own `ignore` setting says: one with uncommitted changes inside doesn't count as changed, one on another
commit does (also one that `.gitmodules` marks `ignore = all`). What you start yourself is not affected: a command
you type, the palette's Git entries, a new worktree, a checkout or a fetch from Issues & PRs run with your hooks as
always.

### Repositories erikterm asks about

Not everything can be switched off like that: a content filter, a merge driver, a signing program, an ssh command,
and whatever the next git adds. So erikterm doesn't keep a list of dangerous settings. It reads the repository's own
configuration (its `.git/config` and `config.worktree`, not your global one, and nothing those files include) and
runs `git status`, `git diff` and the like there on its own only when every setting in it is one it knows to be
harmless:

| Plain | For example |
|---|---|
| What `git init` and `git clone` write | `core.bare`, `core.filemode`, `core.ignorecase`, `extensions.worktreeConfig`, a partial clone's `promisor` |
| Remotes and branches | `remote.….url` and `fetch`, `branch.….remote`, `merge` and `rebase`, what VS Code and `gh` note per branch |
| Who you are and how you commit | `user.name`, `user.email`, `user.signingkey`, `commit.gpgsign`, `pull.rebase`, `merge.ff`, `rerere.enabled` |
| How git treats files | `core.autocrlf`, `core.sparseCheckout`, `core.untrackedCache`, `gc.auto`, `color.…`, `advice.…` |
| Submodules | `submodule.….url` and `active`, and `core.worktree` in a submodule's own git directory |
| What erikterm overrides anyway | `core.hooksPath`, `core.fsmonitor`, `log.showSignature`, `merge.renormalize` |
| git-lfs and git-crypt in their standard form | `filter.lfs.clean = git-lfs clean -- %f`, `lfs.….access`, `filter.git-crypt.…`, a merge driver `true` |

That covers an ordinary repository, which gets its full status with nothing asked. Anything else, known to git or
not, makes the repository one erikterm asks about: an `include`, `core.sshCommand`, `core.pager`, a filter such as
nbstripout, `lfs.storage`, a credential helper, a URL rewrite. There the badge and the prompt show the branch only,
the pill says *no status: git configuration not trusted*, the conflict warning is off, agent turns aren't recorded,
the review compares what is committed and leaves uncommitted changes out (its note line says so), and the info bar
asks once:

```text
⚠ Trust this repository?  filter.strip.clean → tools/strip-secrets.sh and 2 more in its git config.   [Trust] [Show all] [Keep branch only]
```

- **Trust**: the full status from then on, for this repository and its worktrees.
- **Show all**: every setting that isn't plain, as a list inside erikterm. Nothing is opened in an editor and no
  git runs for it; `Enter` copies a line.
- **Keep branch only**: stays as it is and isn't asked again.
- **✕**: no answer; it is asked again after the next start.

The question comes once per repository, however many panes, tabs and windows are in it, never while another
question is on the bar, and it takes neither the keyboard nor the focus. What it lists comes from the repository's
file: it is shown as one plain line each, cut when long, with control characters removed and characters that reorder
or hide text shown as `�`.

To change your mind, right-click the pane's git pill, or use the palette: *Git: Trust This Repository*, *Git: Keep
Branch Only for This Repository*, *Git: Stop Trusting This Repository* and *Git: Show the Settings That Aren't
Plain…*. In erikterm's [prompt](prompt.md) a small lock stands where the counts would be; point at it for the reason
and click it to get the question back. The click types nothing.

Two kinds of repository are trusted without the question:

```toml
git_trusted_folders = ["~/src/work", "~/Repository/notebooks"]   # default: none
git_trust_after_command = true                                    # default
```

- **`git_trusted_folders`**: the folders you list, with everything below them. There erikterm's git also looks
  inside submodules again. This is also the way for the prompt in another terminal, which has no bar to ask on.
- **`git_trust_after_command`**: a repository in which you ran a git command yourself. Once you typed `git status`
  there, erikterm running git there adds nothing. It counts only what is certain: a command line the pane's own
  shell reported with [its key](shell-integration.md#your-shells-key), that is one plain `git` command (`status`,
  `diff`, `log`, `add`, `commit`, `switch`, `pull`, `push` and the like, no `;`, `|` or `&&`, no `-C`, `-c` or
  `--git-dir`), run in a folder of the repository, and that didn't fail. Looking a repository over with `git config
  --list` doesn't count. *Keep branch only* and *Stop Trusting* outrank it: a command typed later doesn't bring the
  trust back. Set it to `false` and only the folders and your answers count.

The answers are kept in `git-trust` in erikterm's state folder (`~/.local/state/erikterm`, on Windows
`%LOCALAPPDATA%\erikterm`), a file only you can read, one line per repository. A repository is its `.git` folder by
its real path, so an answer holds for all its worktrees. It is not tied to what the configuration held when you
answered: git changes that file with every remote and branch you add. Another repository put at the same path later
inherits the answer until you stop trusting it.

One more case shows the branch only, without a question: erikterm asks git where the repository is before it reads
the configuration, and if git names another one than erikterm found from the folder's `.git`, or can't read the
file, the pill says *no status: git config unreadable*.

Nobody can be asked during a [scheduled run](coding-agents.md#scheduled-agent-runs). Its `on_change` commits and pushes only
in a repository whose configuration is plain or that you trusted beforehand, and only when the worktree is still
the one git made for the run; otherwise nothing is committed, and the run's log and its notification say why.

## GitHub

With `gh` installed and logged in, and a github.com remote, the badge adds the branch's pull request and its checks
(a spinner while pending, ✓ or ✗), or the latest workflow run when there's no PR. erikterm never reads your token.
When checks finish while you're looking elsewhere, a toast says *CI passed* or *CI failed* with an *Open* button.

The palette has *GitHub: Open PR in Browser*, *View Checks*, *Watch Run* (in a split, with a toast when it ends) and
*Open Repository*.

When the branch has a pull request, the pane's [status box](coding-agents.md#the-status-box) also gets a
[CI part](#ci-in-the-status-box), with or without an agent in the pane.

```toml
github_status = true
```

### Issues & PRs

*Issues & PRs…* (`Ctrl+Shift+I`, action `Inbox`; the older name `GitHubInbox` still works) lists what's waiting for
you on GitHub and Azure DevOps: open pull requests that ask for your review (also through your team), your own open
pull requests with their checks (passed, failed or running), and open issues and work items assigned to you. They come
in groups, each with its count. An item is in exactly one: *This repository* comes first, then *Bot updates*, then your
vote decides.

- **This repository**: pull requests of the repository of the pane you opened the list from (by its remote), whoever
  asked whom. Only there when it has any.
- **Needs my vote**: review requests you haven't voted on yet, a team's (marked *team*) included.
- **Bot updates**: pull requests whose source branch matches `inbox_bot_branches` (see below). One bot's pull
  requests with the same title apart from version numbers (*Update dependency vite to v6.0.1* and *… to v6.0.2*) fold
  into one row, *×2*, that unfolds to them.
- **Approved by me, not merged**: you approved (on Azure DevOps also *approved with suggestions*).
- **Waiting for author**: you voted *waiting for author* or *rejected*, or requested changes on GitHub.
- **Drafts**: draft pull requests, yours and others'.
- **My pull requests**: your own, with the reviewers' decision.
- **Work items & issues**: what is assigned to you.

The header counts what waits, for example *60 to review · 18 need you · 31 bots*. Both hosts' items are mixed in each
group, newest first; each row says where it is: *acme/app #46* on GitHub, *web/shop !128* for an Azure DevOps pull
request, *web · Bug #4211* for a work item, with its type. On a review request, *approved* means your own vote; when you
haven't voted, the others' show as *others: approved*. Azure DevOps doesn't say when a pull request last changed, so its
rows show when it was opened (*opened 2d*).

Which pull requests are bots' goes by their source branch, not their author, as a list of patterns without
`refs/heads/`: `*` matches within one part of the branch name (between slashes), `**` any number of parts. Dependabot's
branches have more than one part (`dependabot/npm_and_yarn/lodash-4.17.21`), hence the `**` in the default. An empty
list turns the group off.

```toml
inbox_bot_branches = ["renovate/**", "dependabot/**", "ai-agent/*"]   # default: ["renovate/**", "dependabot/**"]
```

It looks in the GitHub repositories of the panes open in any window, plus the ones you list in `inbox_repos`:

```toml
inbox_repos = ["owner/name", "owner/other"]
```

Working with only one of the two? Turn the other off, and it isn't asked at all (no `gh` or `az` call, no line about
it, and `erikterm cli inbox` leaves it out too):

```toml
inbox_show_github = true          # GitHub pull requests and issues
inbox_show_azure_devops = false   # Azure DevOps pull requests and work items
```

| Key | |
|---|---|
| `↑` / `↓` | Move over the groups' headings and the rows (also `j` / `k`, the mouse wheel) |
| `←` / `→` | Fold / unfold the group, or the bot fold, under the cursor; on a row, `←` folds what it is in. `Space` toggles. Folds stay as you leave them while the window is open. |
| `→` / `Space` on a pull request | Its [details](#the-details-of-a-pull-request) |
| `1`–`9` | Jump to the first to ninth group's heading |
| `/` | Filter: every word must match the title, repository or project, `#number` or `!number`, a work item's type, the author, the source branch, the vote (*approved*), *team*, *bot*, *draft*, or the group (*needs*, *waiting*) or section's name. While filtering every group and fold is open. `Esc` clears it. |
| `Enter` | On a heading or a bot fold: fold or unfold it. A pull request: erikterm's [review](compare-and-merge.md): of the worktree that has its branch checked out, else of the pull request fetched into a checkout of its repository on this computer ([below](#reviewing-a-pull-request-in-your-checkout)), else its page in the browser. An issue or work item: [New Agent Worktree](coding-agents.md#from-an-issue-or-pull-request) in a checkout of that repository (GitHub, with `#N` typed in) or project (Azure DevOps, with `AB#N`, the type and the title). |
| `n` | New Agent Worktree, for a pull request too (on GitHub it checks out its branch) |
| `o` | Open the page in the browser; the list stays open |
| `r` | Refresh |
| `Esc` | Close |

Each host is asked in the background, side by side, with a spinner while either runs; GitHub's list comes from one
`gh api graphql` call. erikterm keeps each answer for a minute, so opening the list again shows it at once. New Agent
Worktree needs a pane in a checkout of the repository (or, for a work item, of any repository of its project); for a
repository you only listed in `inbox_repos`, `o` opens the page instead. When `gh` or `az` isn't installed or signed
in, or a host doesn't answer, one quiet line per host says so and the other host's items stay. From a script,
`erikterm cli inbox` prints the same list (see [Scripting](scripting.md#inbox)).

#### The details of a pull request

On a pull request's row, `→` or `Space` opens its details; `←` or `Esc` goes back to the list, on the same row. When
the window is wide enough for the list and the details together (100 times the UI font size plus a margin: about
1,660 pixels at the default `command_palette_font_size` of 12 pt and 100% scaling), the details sit to the right of
the list and the overlay grows wider; otherwise they take the list's place. They show, from the top:

- the title, *acme/app #46* or *web/shop !128*, the author and *source → target* branch, when it was opened and
  updated (Azure DevOps only says when it was opened), *draft*, whether it would merge now (*no conflicts*,
  *conflicts with main*, *behind main*, *blocked: review required*), and auto-merge or auto-complete when it is on;
- the reviewers with their votes, the required ones marked *required* (Azure DevOps), teams *team*, and you *(you)*;
  on GitHub, each reviewer's latest review and the reviews still requested;
- the checks (GitHub) or policies (Azure DevOps) as the [status box](#ci-in-the-status-box) shows them, failing
  first;
- the issues it closes (GitHub) or its linked work items (Azure DevOps);
- the comment threads, open and resolved (and on GitHub the conversation's comments);
- the description, as plain text: the Markdown as written, images as *[image: …]*, HTML comments and tags left out.

| Key | |
|---|---|
| `↑` / `↓`, `PgUp` / `PgDn` | Scroll (also `j` / `k`, `Home` / `End`, the mouse wheel) |
| `Enter` | Review it, as `Enter` in the list does |
| `o` | Open the page in the browser |
| `r` | Fetch the details again |
| `←` / `Esc` | Back to the list |

The details are fetched only when you open them, never while you move through the list, in the background with a
spinner. Opening them again shows them at once while the pull request's head commit is the one the list shows; `r`,
or a list that shows a new head, fetches them again. A part that couldn't be fetched says so in its place (*couldn't
load policies: …*) and the rest still shows.

| | Calls, side by side |
|---|---|
| GitHub | `gh pr view N -R owner/name --json …` and one `gh api graphql` for the review threads, the comment count and your login |
| Azure DevOps | `az repos pr show`, `az repos pr policy list`, `az repos pr work-item list` and `az devops invoke --area git --resource pullRequestThreads`, each with `--org` and `--detect false` |

Nothing is written: no vote, no comment. GitHub doesn't say which reviewers are required without reading the branch's
protection rules, so there only Azure DevOps marks them.

#### Reviewing a pull request in your checkout

When no worktree has the pull request's branch checked out, `Enter` looks for a checkout of its repository on this
computer and reviews the pull request there, without touching your working tree or your branches. It looks, in this
order, in the repository of the pane you opened the list from, the repositories of the other open panes, the folders
your panes were in lately (the recent directories, while `remember_commands` is on), and the repositories one level
under `repos_root`. A checkout counts when one of its remotes points at the pull request's repository: the same GitHub
`owner/name`, or the same Azure DevOps organization, project and repository, in any URL form (https, ssh, the old
`visualstudio.com` addresses), ignoring case. `origin` wins over `upstream`, which wins over any other remote.

Then, and only then (erikterm never fetches on its own otherwise), it fetches the pull request into a ref of its own,
with a toast while it runs, and opens the review in a tab named *review: acme/app #42*:

| | Head | Target |
|---|---|---|
| GitHub | `git fetch --no-tags -- REMOTE +refs/pull/N/head:refs/erikterm/pr/N` (also a fork's) | `+refs/heads/TARGET:refs/remotes/REMOTE/TARGET`, in the same fetch |
| Azure DevOps | the source branch: `+refs/heads/SOURCE:refs/erikterm/pr/N` | the same |

Azure DevOps has no ref like GitHub's `refs/pull/N/head`; its `refs/pull/N/merge` is a trial merge into the target,
which has no commits of its own and is missing while the pull request conflicts. The source branch, compared from its
merge base with the target, shows what the pull request's own *Files* page shows. A pull request from an Azure DevOps
fork opens in the browser, as its branch isn't in the repository you have.

`Enter` on the same pull request again fetches again and goes back to its tab. Refs under `refs/erikterm/pr/` belong to
erikterm: each fetch deletes those of the repository's pull requests that are no longer in the list.

With no checkout anywhere, and `repos_root` set, the info bar offers to clone the repository into `repos_root/NAME`,
showing the command (`gh repo clone owner/name DIR` on GitHub, `git clone -- https://dev.azure.com/… DIR` on Azure
DevOps), then fetches and reviews as above. Without `repos_root`, the page opens in the browser.

```toml
repos_root = "~/Repository"   # where your checkouts are, one level deep; not set by default
```

#### Voting from the review

The list itself never votes. In a pull request's review, after looking at its changes:

| Key | |
|---|---|
| `A` | Approve |
| `W` | GitHub: request changes, with a message you type first (GitHub needs one). Azure DevOps: wait for the author |
| `X` | Reject (Azure DevOps only) |
| `w` | A worktree of the pull request's branch in that checkout, opened in a new tab (a fork's as a branch `pr-N`) |

A vote doesn't run from the review: erikterm's info bar asks first, with the exact command, and runs it in the
background only when you click its button. A toast says how it went, and the list shows your vote on the item:

```sh
gh pr review 42 -R acme/app --approve
gh pr review 42 -R acme/app --request-changes -b "Please add a test"
az repos pr set-vote --id 128 --vote approve --org https://dev.azure.com/contoso --detect false   # or wait-for-author, reject
```

Nothing else is ever run for you: no merge, and never an admin or policy bypass. Only `gh` and `az` run, signed in as
you; erikterm doesn't read their tokens.

#### Azure DevOps in Issues & PRs

With `az` set up as for the [status box](#azure-devops), the Azure DevOps projects of the open panes (from their
remotes, while `azure_devops_status` is on) are in the list too. Add others, and the team whose review requests and
work items you also want to see, with one `[[inbox_azure_devops]]` table per project:

```toml
[[inbox_azure_devops]]
organization = "contoso"     # dev.azure.com/contoso
project = "web"
team = "web Team"            # optional

[[inbox_azure_devops]]
organization = "contoso"
project = "mobile"
```

Per project it shows:

- **Review requested**: active pull requests with you as a reviewer, and with a `team`, those the team is a reviewer
  of, marked *team*.
- **My pull requests**: the active pull requests you created, with their build policies as the checks (passed, failed
  or running) and the reviewers' votes: *approved*, *waiting for author* or *rejected*.
- **Assigned issues & work items**: open work items assigned to you (`[System.AssignedTo] = @Me`, not Closed, Done or
  Removed), and with a `team`, the team's open work items in its area paths and current iteration, marked *team* and
  with whom they're assigned to (at most 50; none twice).

erikterm runs `az repos pr list`, `az boards query`, `az repos pr policy list`, and for a team `az devops team show`,
`az boards area team list` and `az boards iteration team list --timeframe current`, always with `--org` and
`--project`, so `az devops configure` defaults don't matter. "You" is the identity `az` signs in with, from the
connection data (`az devops invoke --area Location --resource connectionData`), which needs no extra permission. It
never reads a token: it only runs `az`.

## Azure DevOps

With `az` installed, its `azure-devops` extension added (`az extension add --name azure-devops`) and `az login` done,
a branch of a repository on Azure DevOps gets its pull request in the [status box](#ci-in-the-status-box): its
pipeline runs and branch policies (build validation, required reviewers "1 of 2", linked work items, comments
resolved). erikterm finds the organization, project and repository in the remote URL (`dev.azure.com/org/project/_git/repo`,
`ssh.dev.azure.com:v3/org/project/repo` or `org.visualstudio.com/project/_git/repo`) and passes them to `az`
explicitly, so `az devops configure` defaults don't matter. It never reads a token: it only runs `az`. Azure DevOps
numbers pull requests with a `!` (*!128*). Your pull requests and work items are in
[Issues & PRs](#azure-devops-in-issues--prs) too.

```toml
azure_devops_status = true
```

## CI in the status box

A pane whose branch has a pull request gets a CI part in its top-right [status box](coding-agents.md#the-status-box),
after the agent's cost, or in a box of its own in a plain shell pane. Without a pull request there is none.
Collapsed it says how the checks are doing:

| Collapsed | |
|---|---|
| *◐ 3/5* | running: how many of the checks have finished (*◐ 3/5 #44* without an agent) |
| *✓ #44* | all passed |
| *✗ 2 failed* | failed; the box turns red (without the waiting glow) |

**Agent Status: Expand or Collapse**, or a click on the box, expands it into two tabs: the pull request and its base
branch (*main*), each with its own mark. The pull request's tab has its title, branch → base, how long ago it was
updated, the agent if there is one, the checks (failing first, then running, then passed, each with how long it ran),
then GitHub's reviews or Azure DevOps' policies. The base branch's tab has its latest build. While the box is
expanded it has the keyboard:

| Key | |
|---|---|
| `←` `→`, `h` `l`, `1` `2` | switch tabs |
| `↑` `↓`, `k` `j` | move through the checks |
| `Enter` | the selected check's log in a split (`gh run view --log-failed` for a failed one); Azure DevOps opens it in the browser |
| `o` | open it (or the pull request) in the browser |
| `s` | send the failures to the pane's agent (see [below](#sending-ci-failures-to-the-agent)); only when an agent runs in the pane |
| `w` | watch the pull request until it merges, or stop watching it (see [below](#watching-a-pull-request-until-it-merges)) |
| `x` | stop following a merge's build |
| `Esc` | collapse the box and give the keyboard back to the pane |

Any other key goes to the pane. A click picks a tab or a check; clicking the selected check opens it.

After the pull request merges, the box follows the build the merge started on the base branch, found by the merge
commit (on Azure DevOps a batched build that took several merges counts too: the box says *+2* for the others). It
shows *◐ main 2/4 #44* and stays after you check out main, until the build ends. Then a toast says *main passed* or
*main failed* if you were looking elsewhere. A passed build leaves the box after a few seconds on screen; a failed one
stays until you've opened the box or its log. A merge that starts no build (`[skip ci]`) shows *merged · no CI* for a
moment.

erikterm polls: every 30 seconds while something is running and the tab is in front, every 3 minutes once everything
has finished, slower in a background window, and backing off after errors. It also looks again two seconds after a
`git push` (or `gh pr create`, `gh pr merge`) finishes in a pane, which it knows from [shell
integration](shell-integration.md). Offline, the box keeps the last state, dimmed, with its age. When `gh` or `az`
isn't signed in, a one-time toast says what to run.

### Sending CI failures to the agent

When an agent runs in the pane, `s` in the expanded box hands it the failures: the selected check when it failed,
else every failed check on the tab (on the base branch's tab, the failed jobs of the merge's build). Reviews and
policies are never sent. erikterm reads the failed steps' logs (`gh run view <run> --log-failed`), keeps the last
150 lines of each job and 400 in all, without timestamps or colours, and builds one message:

````text
CI failed on PR #44 (fix/sonar-reliability): test (windows), SonarCloud quality gate. Fix it and push.

test (windows) (last 150 lines of the failed steps' log):
```
…
```

SonarCloud quality gate: no log here, see https://sonarcloud.io/…
````

A check without a log (a commit status like SonarCloud's) goes as its name and link. Before anything is sent the box
asks: *Send 2 failed checks to Claude Code?* with the message's line count, its first lines, and a note when a log
couldn't be read. `Enter` pastes it into the agent's input and presses Enter, like **Send to Agent…** with
`Ctrl+Enter` ([Sending text to an agent](coding-agents.md#sending-text-to-an-agent)), then collapses the box; `Esc`
keeps the box without sending. It isn't sent while the agent has a question open: answer it first.

On Azure DevOps there is no log command, so erikterm reads the build's timeline and each failed task's log through
`az devops invoke` (`--area build --resource timeline`, then `--resource logs`). When az doesn't hand a log out, that
task (or the whole run) goes as its name and link, and the message and the question say so.

The palette's **CI: Send Failures to Agent** does the same for the focused pane: it opens the box on the tab with the
failures and asks. When checks fail while you look elsewhere, the *CI failed* toast has a **Send to agent** button
beside **Open** if the pane runs an agent.

An agent's own `git push` isn't a command the pane sees finish, so after a send the box polls every 30 seconds for
twenty minutes while the failure still shows. The new run's checks then show up as running, and the box follows them
as usual.

### Watching a pull request until it merges

**Watch PR Until Merged** (`w` in the expanded box, or **CI: Watch PR #44 Until Merged…** in the palette) takes a pull
request the rest of the way: it sends failed checks to the pane's agent, waits for the fix, and merges once the checks
pass and the host allows it. First it asks in the notification bar, showing the exact merge command:

```text
Watch #44 until it merges?  Failed checks and merge conflicts go to Claude Code, up to 3 times. When the checks
pass and GitHub allows the merge, erikterm runs: gh pr merge 44 --squash --match-head-commit <the commit that passed>.
```

Nothing merges until you click **Watch and Merge**. While it watches, the collapsed box says *watch* (*watch 1/3* after
a fix round) and the expanded box has a *Watching until merged* line with what it's doing:

- **Checks running**: it waits. After a push it first waits for the new checks to start (up to five minutes), so the
  old commit's results don't count.
- **Checks failed**: once the agent is between turns (not working, no question open) erikterm sends the failures
  by itself, the same message as [`s`](#sending-ci-failures-to-the-agent), and waits for the push. Each failing
  commit gets one round, up to `pr_watch_fix_rounds` (3) in all.
- **Merge conflicts**, or a branch that must be **up to date** with the base branch: the agent is asked to bring it
  up to date with the base branch, check the build and tests, and push. This counts as a round too.
- **Checks passed, waiting for a review** or another rule (a draft, branch protection, an Azure DevOps policy): it
  waits and says what for. The watch never votes: a vote is only ever cast by you, from a pull request's review
  ([Voting](#voting-from-the-review)), after you confirm its command.
- **Checks passed and the host allows the merge**: it runs the merge command in the background. On GitHub,
  `--match-head-commit` makes gh refuse when the head moved on since the checks passed. When the merge goes
  through, a *Merged #44* toast shows and the box follows the base branch's build, as after any merge.

The watch stops, with a toast that says why, when the rounds run out, when no agent runs in the pane to fix a
failure, when the agent finishes its turn without pushing (after three minutes) or doesn't push within twenty
minutes, when the merge command fails, or when the pull request is closed. `w` again, or **CI: Stop Watching PR #44**,
stops it yourself.

How it merges is `pr_merge_method`:

```toml
pr_merge_method = "auto"     # auto, squash, merge or rebase
pr_watch_fix_rounds = 3      # 0: never send to the agent; failures stop the watch
```

- **GitHub**: `gh pr merge N --squash` (or `--merge`, `--rebase`) with `--match-head-commit`. `auto` asks gh which
  methods the repository allows (`gh repo view`) and takes squash, else a merge commit, else rebase. The branch isn't
  deleted: `--delete-branch` would switch your checkout to the base branch. Turn on *Automatically delete head
  branches* in the repository's settings for that.
- **Azure DevOps**: `az repos pr update --id N --status completed`, with `--squash true` or `--squash false`
  unless `auto` (the project's default). `rebase` isn't offered by az.

A watch lasts only while erikterm runs and isn't saved: after a restart, start it again. It belongs to the pane that
started it, whose agent gets the fixes.

## Running servers

**Running Servers…** (palette; the `RunningServers` action, unbound by default) lists the TCP ports that programs in
your panes are listening on, in every window and tab of this erikterm: the program, its port, its tab and its
directory, which tells the dev servers of several [worktrees](coding-agents.md#worktrees) apart.

| Key | |
|---|---|
| `Enter` or a click | open `http://localhost:PORT` in the browser |
| `g` | go to the pane it runs in |
| `c` | copy the address |
| `↑` `↓`, `j` `k`, `Tab` | move through the list |
| `r` | look again now |
| `Esc` | close |

```toml
[keys]
"CTRL+ALT+p" = "RunningServers"
```

**all interfaces** on the right means that other computers on your network may reach the server too (a firewall can
still stop them); an address there means that it listens on that address. Without either, only this computer can. A
server that isn't on `localhost` is opened and copied with its own address, such as `http://192.0.2.5:8080`; a
link-local IPv6 address can only be copied, as browsers can't open one.

The list looks when you open it and every two seconds until you close it, never in the background. It shows ports of
programs that run on this computer, as your user, and that were started in a pane:

- A server that detached itself completely (a daemon: a session of its own, and the process that started it is gone)
  no longer belongs to a pane and isn't listed. With `setsid`, `npm run` or a process manager that still runs in
  between, it is. On Windows that means: on the pane's console, or started by a program that is.
- Servers on the other side of `ssh`, in a container or in WSL aren't listed, nor are ports docker publishes. A port
  that `ssh -L` forwards is: `ssh` itself listens on it, here.
- Servers started with `sudo` run as another user and aren't listed.
- The browser is always sent to `http://`; for a server that speaks only HTTPS, change the address there.

## Commits and issues

In a git repository, commit hashes are links: `Ctrl+click` opens `git show` in a split (through `delta` when
installed), and right-click offers *Copy Full Hash*. In a GitHub repository, `#123` opens the issue or PR in your
browser. In quick select, `Ctrl`+label opens the match instead of copying it.

## Dev containers

`erikterm devcontainer` opens a shell in a folder's [dev container](https://containers.dev), with docker or podman:

```sh
erikterm devcontainer                      # the dev container of the folder you're in
erikterm devcontainer up --rebuild         # build it again first
erikterm devcontainer -- dotnet test       # run one command in it
```

The folder is the nearest one with a `.devcontainer/devcontainer.json`, from where you are up to the root of the git
repository (else that root). The search stops there: a configuration in a folder above the repository isn't used, and
outside a repository only the folder you are in counts. For another folder, name it with `--workspace-folder`.
erikterm finds the container by the label the devcontainer CLI and VS Code put on it, starts it when it's stopped, and
creates it with
`devcontainer up` when there is none yet (that needs the [devcontainer CLI](https://github.com/devcontainers/cli):
`npm install -g @devcontainers/cli`). The shell runs as the container's `remoteUser`, in the directory you were in when
a bind mount holds it. Options: `--workspace-folder`, `--container`, `--engine docker|podman` (default: docker, else
podman), `--user`, `--workdir`; `erikterm devcontainer --help` lists them all. On Windows erikterm doesn't run npm's
`devcontainer.cmd` through `cmd.exe`: it starts the `node.exe` and script that launcher would, as it does for
[npm-installed agents](coding-agents.md#npm-installed-agents-on-windows), so a folder like `R&D` arrives unchanged.

### Before a container is built

`devcontainer up` does what the folder's configuration says, and some of that happens on your machine, not in the
container: a command to run first (`initializeCommand`), folders of your machine to give the container (`mounts`),
options and rights for docker or podman (`runArgs`, `privileged`). So before erikterm builds a folder's container for
the first time, it shows what it found and asks, as editors ask whether you trust a folder:

```text
erikterm devcontainer: building the container for /home/you/project follows that folder's own configuration:
    /home/you/project/.devcontainer/devcontainer.json
On this machine it would:
  - run a command on this machine, outside the container: make setup
  - give the container folders or files of this machine from outside the project: ${localEnv:HOME}/.ssh
  - start the container with extra options: --privileged
The image it names can ask for folders and rights as well, which erikterm cannot see.
Build it only if you trust what is in this folder. Build and start the container? [y/N]
```

- Only `y` or `yes` builds. Anything else builds nothing, and you are asked again next time.
- A yes is remembered for the folder, in `$XDG_STATE_HOME/erikterm/devcontainer-trust` (default `~/.local/state`;
  Windows: `%LOCALAPPDATA%\erikterm`). You are asked again when the listed parts or the image change; other edits to the
  configuration don't ask. Delete the folder's line there to be asked again.
- The list also names what erikterm doesn't read: a compose file, and features, which can ask for folders and rights of
  their own. It is a reading aid. The image can add mounts and rights through its own labels, so the question comes
  even when the list is empty; read the configuration of a project you don't know.
- Without a terminal to ask in (a script, a pipe) nothing is built. `--trust` builds without the question, for scripts,
  once you have read the configuration; it doesn't store an answer.
- A container that exists already is started and entered without a question: nothing is built then. A split, a new
  tab or a restored session in a container never builds either.

The first time a container is used, erikterm copies its shell integration and terminfo entry into
`/usr/local/share/erikterm-…` there (with `docker cp` / `podman cp`, so the image needs nothing extra) and compiles
the entry with `tic`. Without `tic` in the image, `TERM` is `xterm-256color`.

Once a pane's shell runs in a container, whether you started it this way or typed `docker exec -it …`,
`podman exec -it …`, `docker compose exec …` / `podman compose exec …` (or `docker-compose` / `podman-compose`) or
`devcontainer exec …`, erikterm treats the pane as being in the container:

- Its tab shows a cube before the title, and the title is the directory inside the container.
- Splits, new tabs and new windows open another shell in the same container and directory.
- Paths printed in the container (`/workspaces/app/src/x.cs:12`) are links to the file on your machine, through the
  container's bind mounts, and the git badge follows the repository on your machine.
- A restored session opens the shell in the container again. If the container is gone, you get a shell on your machine
  instead.

To learn about the container, erikterm asks the `docker` or `podman` on its own `PATH`, whatever path the command in
the pane was started by, and only for a program that runs under your own account. Of the options before `exec` it uses
a named context or connection again (`docker --context NAME`, `podman --connection NAME`, `podman --remote`). An exec
with an option that names a host, a file or a folder (`-H`, `--host`, `--url`, `--config`, `--identity`, `--root`,
the TLS options) still runs as you typed it, but the pane isn't treated as a container pane. To work on another
machine's containers, name it in a context (`docker context create`, `podman system connection add`), or set
`DOCKER_HOST` / `DOCKER_CONTEXT` (podman: `CONTAINER_HOST` / `CONTAINER_CONNECTION`) in the environment erikterm starts
with. An engine that isn't on `PATH` can be given to `erikterm devcontainer --engine /path/to/docker`; add its folder to
`PATH` as well if its panes should be recognised.

The palette offers *Dev Container: Open … in Its Container* when the focused pane is in a folder with a dev container
configuration, and *Rebuild …'s Container*. Both open a tab that runs `erikterm devcontainer`, so the
[question before a build](#before-a-container-is-built) is asked in that tab; when you don't answer yes, the tab becomes
a shell on your machine.

## Drag and drop

Dropping files on a pane pastes their paths, shell-quoted and space-separated, without pressing Enter. Claude Code
turns dropped image paths into attachments.

```toml
drop_files = true
```

## Drop-down terminal (Hyprland)

`contrib/hyprland/` has a window rule, a `SUPER+F12` binding and a toggle script that run erikterm with
`--class erikterm-dropdown` on a special workspace that slides down from the top. It keeps its own
[session](sessions.md).
