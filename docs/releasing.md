# Releasing

Releases are made by [semantic-release](https://github.com/semantic-release/semantic-release) from the commit messages
on `main`: nobody picks a version, edits the changelog or pushes a tag by hand. How to write commits and what each type
releases: [Commit messages and releases](development/README.md#commit-messages-and-releases).

| File | What |
| --- | --- |
| [`release.config.mjs`](../release.config.mjs) | Release branch `main`, tag format `v<version>`, plugins, release notes. |
| [`.github/workflows/release.yml`](../.github/workflows/release.yml) | The release: next version, build, semantic-release, attestations, packages. |
| [`.github/workflows/build-binaries.yml`](../.github/workflows/build-binaries.yml) | The five downloads and their SBOMs; used by CI (development build) and by releases (with the version). |
| [`.github/workflows/packages.yml`](../.github/workflows/packages.yml) | Publishes a release to [eriklieben/packages](https://github.com/eriklieben/packages) (pacman, signed; Scoop). |
| [`packaging/winget/`](../packaging/winget) | The winget manifest templates and `fill.ps1`, used by the Release workflow's `winget` job ([winget](#winget)). |
| [`.github/workflows/commit-messages.yml`](../.github/workflows/commit-messages.yml) | Checks PR titles (and, as a warning, PR commits) with [`commitlint.config.mjs`](../commitlint.config.mjs). |
| [`eng/release-gate.mjs`](../eng/release-gate.mjs) | Whether a green push to `main` releases: the `cut-release` label. |
| [`eng/dependency-commits.mjs`](../eng/dependency-commits.mjs) | Keeps `deps` / `deps-dev` commits (Dependabot's bodies) from making breaking changes or notes. |
| [`eng/first-release.mjs`](../eng/first-release.mjs) | The Release workflow's *First release* option: releases 1.0.0 while there is no release tag yet. |
| [`eng/release-commit.mjs`](../eng/release-commit.mjs) | The `CHANGELOG.md` commit through the GitHub API (signed, *Verified*). |
| [`eng/release-assets.mjs`](../eng/release-assets.mjs) | Hands the version to the build; takes the release files out of the build artifacts by its list; checks the assets; writes `SHA256SUMS`. |
| [`eng/sbom.mjs`](../eng/sbom.mjs) | The SPDX SBOM of a download. |
| [`eng/packages.mjs`](../eng/packages.mjs) | The PKGBUILD, Scoop manifest and README edits, and the commit, in eriklieben/packages. |
| [`eng/pinned-versions.mjs`](../eng/pinned-versions.mjs) | Compares the versions pinned by hand with their upstream (weekly, one issue). |
| [`eng/pr-description.mjs`](../eng/pr-description.mjs) | Fails a pull request whose description would decide the version. |

The scripts in `eng/` have no dependencies and are tested against mocks: `node --test eng/` (CI's *release scripts*
job). The Node tooling in `package.json` (semantic-release, commitlint) is for the repository only; nothing of it ends
up in erikterm.

## How a release works

1. A push to `main` runs CI (`build.yml`). When every job passed (tests on the three systems, code quality, release
   scripts, coverage, build), its last job, `release`, checks for a release label: a pull request merged since the last
   tag must have **`cut-release`** (or `security`). Without one, nothing happens and the commits wait. With one, it
   starts the **Release** workflow for that commit. If `main` has moved on by then, that run releases nothing and the
   newer commit's CI run takes over.
2. **version:** `semantic-release --dry-run` reads the commits since the last tag `v*`. No `feat`, `fix`, `perf`,
   `revert` or breaking change among them: the run stops here. Otherwise it has the next version, e.g. `1.2.1`.
3. **build:** `build-binaries.yml` builds the downloads with that version on Linux, Windows and macOS: `erikterm
   --version` and About show it, so does the installer, and each download gets its SBOM.
4. **attest:** signs what was built: the build provenance of every asset and each download's SBOM
   ([Verifying a download](#verifying-a-download)). It is the only job that may sign as this workflow, has no write
   token and no secrets, and runs none of the npm tooling. It takes the files by name from the four artifacts of the
   build job: the list is `ARTIFACTS` in `eng/release-assets.mjs`, and a file or an artifact that isn't on it, or one
   that is missing, stops the job before anything is signed. A failure here stops the release before a tag exists.
5. **semantic-release:** the real run. It takes the files by the same list, then checks that the next version is still
   the one just built, that every asset, its SBOM and `SHA256SUMS` are there and nothing else is
   (`eng/release-assets.mjs`), and that `SHA256SUMS` is the one the attest job signed; anything off stops the release
   before a tag exists. Then:
   - with the release GitHub App (variable `RELEASE_APP_ID`), it writes the notes into `CHANGELOG.md` and commits it as
     `chore(release): <version> [skip ci]` through the GitHub API, so GitHub signs it (*Verified*); `[skip ci]` keeps it
     from starting CI and another release. **Without the App there is no release commit at all** (never an unverified
     push to `main`): `CHANGELOG.md` stays as it is and the notes are only on the GitHub release;
   - it tags `v<version>` (on the release commit, or without the App on the released commit) and creates the GitHub
     release with the downloads, their SBOMs, `SHA256SUMS` and the provenance bundle: as a draft that is published
     once every file is on it, so nothing is added to a published release
     ([Immutable releases](#immutable-releases)); released pull requests and issues get a comment.
6. **packages:** `packages.yml` puts the release into eriklieben/packages ([Packages](#packages)).
7. **winget:** the installer goes to winget as a pull request on microsoft/winget-pkgs ([winget](#winget)).

The binaries carry the commit they were built from (`erikterm --version`); with the App that's the parent of the
tagged release commit, which only adds `CHANGELOG.md`.

The release commit lands on `main` on GitHub: pull before your next push (`git pull --rebase`), as after any other
commit made there.

## Cutting a release

Pick whichever fits:

- **Commits pushed straight to `main`** (the usual case): **Actions → Release → Run workflow**, branch `main`, untick
  *Dry run*. It releases the head of `main`, which needs a green CI run first. Leave *Dry run* ticked to see the next
  version and its notes without releasing.
- **A pull request:** add the label `cut-release` before merging it. CI on `main` then releases by itself. Forgot the
  label? Add it to the merged pull request and re-run the `release` job of that CI run, or run the workflow by hand.
- **A vulnerability fix:** a pull request with the label `security` releases without `cut-release`.
- **A .NET update:** Dependabot's pull request for the SDK in `global.json` is a `fix(deps)`, because the release is
  built with exactly that SDK and its .NET runtime is compiled into the binary. Give it the label `security` when the
  update fixes a vulnerability and merging it releases a patch; without a label it goes out with the next release.

Only `feat`, `fix`, `perf`, `revert` and breaking changes release. Commits not in this format never
release anything and don't appear in the notes, and neither do `docs`, `chore`, `refactor`, `test`, `ci`, `build` and
`style` commits: a release that has one of the others lists only those.

### The first release

While the repository has no release tag `v*` yet, a green push to `main` releases nothing (there is no tag to count
from). The first release is made by hand: **Actions → Release → Run workflow**, branch `main`, tick *First release*
(and untick *Dry run*, or leave it ticked to see it first). It releases **1.0.0** whatever the commit types are
([`eng/first-release.mjs`](../eng/first-release.mjs), set in both the dry run and the real run), with everything a
normal release has. The option is refused once any `v*` tag exists; after that, leave it unticked.

## Versions

`main` is the release branch, and versions follow [Semantic Versioning](https://semver.org): from the commits since
the last tag, a breaking change releases the next major version (`1.2.1` → `2.0.0`), a `feat` the next minor one
(`1.2.1` → `1.3.0`), a `fix`, `perf` or `revert` the next patch (`1.2.0` → `1.2.1`). The highest one wins: a `feat`
and a `fix` together make a minor release.

There is no version in the source to bump: [`build/BuildInfo.targets`](../build/BuildInfo.targets) has `0.1.0` as the
version of development builds, and releases pass theirs in (`VersionPrefix` and, for a version with a `-` suffix,
`VersionSuffix`, from `build-binaries.yml`). It stays as it is; a release never changes it.

## What a release contains

| Asset | What |
| --- | --- |
| `erikterm-linux-x64.tar.gz` | The binary, docs, desktop entry, icons, shell and editor integration, terminfo. SDL3, FreeType and HarfBuzz come from the system. |
| `erikterm-osx-arm64.tar.gz` | The binary and docs, for Apple silicon. SDL3, FreeType and HarfBuzz come from Homebrew. |
| `erikterm-osx-x64.tar.gz` | The same for Intel Macs (built and smoke-tested in CI; the tests run on Apple silicon). |
| `erikterm-win-x64.zip` | The binary with the SDL3, FreeType, HarfBuzz DLLs (and the ones they need: libpng, zlib, bzip2, brotli), Microsoft's console host, and every DLL's license in `licenses/`. |
| `erikterm-win-x64-setup.exe` | A per-user installer of the same files (Inno Setup); needs no administrator rights. |
| `<asset>.spdx.json` | The SBOM of each of the five. |
| `SHA256SUMS` | The SHA-256 of all of the above, for `sha256sum -c`. |

### SBOM

Each download's SBOM is an SPDX 2.3 JSON document written by [`eng/sbom.mjs`](../eng/sbom.mjs) on the runner that
built it. It lists:

- the download itself with its SHA-1 and SHA-256, and every file in it with theirs;
- erikterm, and what Native AOT compiled into the binary (`STATIC_LINK`): the .NET runtime as the NuGet packs restore
  resolved for that runtime (`Microsoft.NETCore.App.Runtime.NativeAOT.<rid>`, `runtime.<rid>.Microsoft.DotNet.ILCompiler`,
  with versions, from `obj/project.assets.json`), plus any other NuGet package the app would reference (none: shipped
  code uses no packages). The compiler packages and the .NET SDK are listed as build tools;
- Windows: every bundled DLL with the vcpkg port that installed it, the port's version and license (from vcpkg's own
  file lists and `vcpkg.spdx.json`), and the console host (`conpty.dll`, `OpenConsole.exe`) with the package version
  `scripts/publish-windows.ps1` pins. A DLL or `.exe` that nothing accounts for fails the build, so the SBOM can't
  silently miss one;
- Linux and macOS: SDL3, FreeType and glibc (Linux) as dependencies and HarfBuzz and fontconfig as optional ones, all
  *not* in the download (no version: whatever the system has);
- the installer: Inno Setup, whose setup and uninstall program are part of the `.exe`.

It's generated by a script rather than by an SBOM tool on purpose: the tools read the NuGet restore graph and the
files on disk, which leaves out the Native AOT runtime packs (they are downloads, not package references) and the
vcpkg DLLs, and lists build-only packages as contents. [`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md) has
the licenses.

```bash
jq -r '.packages[] | "\(.name) \(.versionInfo // "-") \(.licenseDeclared)"' erikterm-win-x64.zip.spdx.json
jq -r '.relationships[] | select(.relationshipType == "DEPENDS_ON" or .relationshipType == "OPTIONAL_DEPENDENCY_OF") | .relatedSpdxElement + " " + .relationshipType + " " + .spdxElementId' erikterm-linux-x64.tar.gz.spdx.json
```

## Verifying a download

```bash
tag=v1.2.1
gh release download "$tag" --repo eriklieben/erikterm --dir release
cd release && sha256sum -c SHA256SUMS
```

Every release asset also has a signed SLSA build provenance attestation, and each download an SBOM attestation,
made by the Release workflow's `attest` job ([`actions/attest-build-provenance`](https://github.com/actions/attest-build-provenance),
[`actions/attest`](https://github.com/actions/attest)). They tie each file's SHA-256 to this repository, the
workflow and the commit:

```bash
signer=(--repo eriklieben/erikterm --signer-workflow eriklieben/erikterm/.github/workflows/release.yml --source-ref refs/heads/main)
gh attestation verify erikterm-linux-x64.tar.gz "${signer[@]}"
gh attestation verify erikterm-linux-x64.tar.gz "${signer[@]}" --predicate-type https://spdx.dev/Document/v2.3
# the attested SBOM itself, e.g. its package names:
gh attestation verify erikterm-win-x64.zip "${signer[@]}" --predicate-type https://spdx.dev/Document/v2.3 \
  --format json --jq '.[0].verificationResult.statement.predicate.packages[].name'
```

`--repo` alone accepts an attestation made by any workflow of the repository, on any branch. `--signer-workflow` and
`--source-ref` narrow that to the Release workflow run on `main`, the only way a release is made; `packages.yml`
checks the files it publishes the same way. `SHA256SUMS` comes from the same release page as the files, so it catches
a broken download but not a replaced one: the attestation does, because it is signed and kept outside the release.

The attestations are listed under **Actions → Attestations**. Artifact attestations need a public repository: on a
private fork these steps are skipped, and `SHA256SUMS` and the SBOMs are there either way.

The provenance is also attached to the release as `erikterm-<tag>.intoto.jsonl` (the Sigstore bundle), so it can be
checked without asking GitHub for it:

```bash
gh attestation verify erikterm-linux-x64.tar.gz "${signer[@]}" --bundle "erikterm-$tag.intoto.jsonl"
```

### Immutable releases

With **Settings → General → Releases → Enable release immutability** on, GitHub locks a release when it is
published: its files can't be changed, replaced or removed and its tag can't be moved afterwards, by anyone, a stolen
token included. (The release as a whole can still be deleted; its tag name can't be used again.) The Release workflow
fits that: the release is a draft until every file is on it, the provenance bundle too, and nothing is uploaded
later. Releases published before the setting was turned on stay as they are.

It also means a published release can't be repaired: a wrong file is fixed by the next version. A release left
half-made by a failed run is still a draft and can be finished ([When something fails](#when-something-fails)).

## Packages

After the GitHub release, `packages.yml` publishes the same files, downloaded from that release and checked against
its `SHA256SUMS` and its attestations, to [eriklieben/packages](https://github.com/eriklieben/packages):

1. the release `erikterm-v<version>` there, with the Linux tar.gz, the Windows zip and the installer (marked as a
   prerelease only for a version with a `-` suffix; the notes are the release's, without links into this repository);
2. `arch/erikterm/PKGBUILD` (`_tag`, `pkgver`, `pkgrel=1`, `sha256sums`), `bucket/erikterm.json` (version, url, hash)
   and the installer link in its README. A `-` suffix, which pacman versions can't hold, is dropped from `pkgver`
   (`1.3.0-rc.1` → `1.3.0rc.1`). For a normal version a beta marker is removed too: "(beta)" from the PKGBUILD's
   `pkgdesc` and the manifest's description, "**Beta**" from erikterm's row in the README's package table;
3. `makepkg` (in an Arch Linux container, as a normal user) and that repository's `scripts/publish-arch.sh`, which
   adds the package to the pacman database on its `arch` release, both GPG-signed ([Signing](#signing));
4. the commit `Update erikterm to <version>` on its `main`, through the GitHub API with the release App's token, so it
   is *Verified* like the hand-made ones.

It needs the release GitHub App installed on eriklieben/packages too (Contents: read and write); its token there is
limited to that repository. Without the App the job is skipped and the packages are updated by hand as before.

### Signing

The pacman package and database are signed with a key used for nothing else, so users can keep pacman's default
`SigLevel` after trusting it once (`pacman-key --recv-keys` and `--lsign-key`, in eriklieben/packages' README).

| Where | What |
| --- | --- |
| Secret `ARCH_SIGNING_KEY` (environment `release`) | The secret key, ASCII-armored (`gpg --armor --export-secret-keys`). |
| Secret `ARCH_SIGNING_PASSPHRASE` (environment `release`) | Its passphrase; only if it has one. |
| `eriklieben.asc` in eriklieben/packages | The public keys users trust: the current one, and during a rotation the next. |
| `scripts/publish-arch.sh` in eriklieben/packages | With `GPGKEY` set: signs the package (`.pkg.tar.zst.sig`), checks the current database's signature (`repo-add --verify`), signs the new one (`repo-add --sign`) and uploads the `.sig` files. |

*Signing key* in `packages.yml` imports the key into a keyring of its own, with the public keys of `eriklieben.asc`,
and stops before anything is published if the key isn't in `eriklieben.asc`, the passphrase is wrong or
`publish-arch.sh` can't sign yet. *Check the signatures* downloads the package and database from the `arch` release
and checks them with `gpgv` against `eriklieben.asc` only. Without `ARCH_SIGNING_KEY` nothing is signed (a notice says
so); but once the database is signed, `publish-arch.sh` refuses to replace it with an unsigned one, so removing the
secret makes the job fail instead of breaking `SigLevel = Required`.

By hand, on an Arch machine with the key in your keyring: `GPGKEY=<fingerprint> scripts/publish-arch.sh <package>`.

The key is ed25519, sign-only and doesn't expire: an expired key would make every user's `pacman -Syu` fail until
they refresh it. It is replaced by rotating (below), or revoked with the revocation certificate gpg wrote when it was
made (kept offline, not in GitHub).

**Rotating the key:**

1. Make the new key (the same commands as the first one) and add its public key to `eriklieben.asc` next to the old
   one; send it to the keyservers.
2. Tell users to trust it (`pacman-key --recv-keys` and `--lsign-key` with the new fingerprint), and give them time.
3. Replace `ARCH_SIGNING_KEY` (and the passphrase). The next publish checks the database, still signed by the old key,
   against `eriklieben.asc` and signs it with the new one.
4. Later, remove the old key from `eriklieben.asc`. A compromised key is revoked right away instead: publish the
   revocation (`gpg --import` the certificate, then `--send-keys`), and users run `sudo pacman-key --refresh-keys`.

## winget

The Release workflow's last job, `winget` (a Windows runner), submits the installer `erikterm-win-x64-setup.exe` to
[winget](https://learn.microsoft.com/windows/package-manager/) as package **`ErikLieben.Terminal`** (moniker
`erikterm`, so `winget install erikterm` finds it too), with Microsoft's
[wingetcreate](https://github.com/microsoft/winget-create) (`wingetcreate.exe` of a pinned release, checked against
its SHA-256). Every submission is a pull request on [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs)
from a fork of it: the fork of the account whose token is in `WINGET_TOKEN` (wingetcreate creates the fork if it
doesn't exist), which should be an account made for this and not your own ([Setting it up](#setting-it-up-once));
winget-pkgs' bots validate it, install it in a sandbox and merge it, and the first one is also reviewed by a
moderator, which can take a few days.

- **While the package isn't in winget-pkgs yet** (the first release): the job fills the manifests in
  [`packaging/winget/`](../packaging/winget) for the release (`fill.ps1`: version, installer URL and SHA-256, release
  date, release notes URL; the `ProductCode` is the installer's AppId plus `_is1`) and submits them with
  `wingetcreate submit`, which checks them against the manifest schema first.
- **Once `manifests/e/ErikLieben/Terminal` exists in winget-pkgs** (looked up through the GitHub API on every run):
  `wingetcreate update ErikLieben.Terminal --version <version> --urls <setup.exe URL>|x64 --submit`, which takes
  the latest manifest there and changes the version, URL, SHA-256, release date and release notes URL.
- **While the first pull request is still open:** a release submits nothing, with a notice linking the open pull
  request, so the moderators don't get duplicates. It is looked up by its author: the account in the repository
  variable `WINGET_ACCOUNT`, or the repository's owner without that variable. Once it is merged, the next release
  updates the package. If you change [`packaging/winget/`](../packaging/winget) after that (a description, tags), submit
  it by hand (below), because `update` doesn't read these files.
- **Skipped, with a notice:** when the repository variable `WINGET_SUBMIT` is `false` (**Settings → Secrets and
  variables → Actions → Variables**; delete it or set it to `true` to submit again), without the secret `WINGET_TOKEN`, for a prerelease version (with a `-` suffix), when
  that version is already in winget-pkgs, and in a dry run (nothing is released).
- **A failure is a warning**, not a failed release: the job runs after the GitHub release and the packages and has
  `continue-on-error`, so the run still counts as successful. To try again, re-run just this job (the re-run button
  next to *winget* in the Release run).

### Setting it up (once)

wingetcreate needs a **classic** personal access token: it doesn't support fine-grained tokens
([winget-create#595](https://github.com/microsoft/winget-create/issues/595)). A classic token can't be limited to one
repository: its scope `public_repo` lets it write to every public repository its account can write to. Made on your
own account, that one secret could push to erikterm and all your other public repositories, when all it has to do is
open a pull request from a fork. So the token belongs to an account that owns nothing but that fork:

1. **A separate account.** Create a GitHub account used for nothing else (a machine account, which GitHub's terms
   allow next to your own), for example `<you>-winget`, with two-factor authentication. Don't add it to an
   organization or as a collaborator anywhere: what it can write to is what the token can write to.
2. **The fork.** Signed in as that account, fork [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs)
   (or leave it to wingetcreate, which creates the fork on the first submission).
3. **The token.** Still as that account: **Settings → Developer settings → Personal access tokens → Tokens (classic)
   → Generate new token (classic)**, note `erikterm winget`, scope **`public_repo`** only, and an **expiration** of
   at most 90 days, never "No expiration". Put a reminder in your calendar: after that date the job fails with a
   warning until the secret holds a new token. (`delete_repo` is optional and not needed: it only lets wingetcreate
   delete a fork it just created when the submission fails.)
4. **The secret.** In this repository: **Settings → Environments → `release` → Environment secrets → Add secret**,
   name `WINGET_TOKEN`, the token as value. The job runs in the `release` environment, so the token is only available
   to runs on `main`. It is given to wingetcreate through `WINGET_CREATE_GITHUB_TOKEN`, never on the command line.
5. **The variable.** **Settings → Secrets and variables → Actions → Variables → New repository variable**, name
   `WINGET_ACCOUNT`, value the login of that account. The job uses it to find a new-package pull request that is
   still open; without it, it looks for one by the repository's owner and would submit a duplicate.
6. **The license agreement.** When Microsoft's bot asks in a comment on the account's first pull request to accept
   the Contributor License Agreement, answer it signed in as that account, once.
7. **A required reviewer.** **Settings → Environments → `release` → Required reviewers**: tick it, add yourself and
   leave *Prevent self-review* unticked (you start the releases you approve). No job then gets the environment's
   secrets (this token, the release App's key, the pacman signing key) before you click *Review deployments →
   Approve* in the run. It asks once per job that uses the environment, so three times in a release: before
   *semantic-release*, *packages* and *winget*. A run that isn't approved within 30 days fails.

The next release (1.0.0 included) then submits the new package by itself.

A token made on your own account earlier: delete it there (**Settings → Developer settings → Personal access tokens →
Tokens (classic)**) once the secret holds the new one.

### By hand

To submit without a release run, or after changing [`packaging/winget/`](../packaging/winget), on Windows with
[wingetcreate](https://github.com/microsoft/winget-create) installed (`winget install wingetcreate`), for a version
already released:

```powershell
$v = '1.0.0'
gh release download "v$v" --repo eriklieben/erikterm --pattern erikterm-win-x64-setup.exe --dir $env:TEMP
$sha = (Get-FileHash "$env:TEMP\erikterm-win-x64-setup.exe" -Algorithm SHA256).Hash
./packaging/winget/fill.ps1 -Version $v -InstallerSha256 $sha -ReleaseDate 2026-11-12 -OutDir "$env:TEMP\winget\$v"
winget validate --manifest "$env:TEMP\winget\$v"
wingetcreate submit --prtitle "New package: ErikLieben.Terminal version $v" "$env:TEMP\winget\$v"
```

(the release date is the GitHub release's). Without `--token`, wingetcreate signs you in through the browser: sign in
as the winget account, so the pull request comes from its fork. Once
the package is in winget-pkgs, a new version without the templates is
`wingetcreate update ErikLieben.Terminal --version $v --urls "https://github.com/eriklieben/erikterm/releases/download/v$v/erikterm-win-x64-setup.exe|x64" --submit`.

The zip isn't offered through winget: winget installs a zip as a "portable" package by linking only `erikterm.exe`
into its links folder, without a Start menu entry or the uninstall entry the installer has, and the installer already
covers a per-user install without administrator rights.

## Dry run

- **GitHub:** Actions → **Release** → *Run workflow* → branch `main`, *Dry run* ticked (the default). The log of
  *Next version* shows the commits it analyzed, the next version and its notes; nothing is built or published.
- **Local**, from a checkout of `main` (not a worktree on another branch: semantic-release force-fetches the
  configured branches it isn't on into your local branches of the same name, and would reset a local `main` that is
  ahead of GitHub):

  ```bash
  pnpm install
  GITHUB_TOKEN=$(gh auth token) pnpm exec semantic-release --dry-run --no-ci
  ```

  It needs push access (it checks with `git push --dry-run`; nothing is pushed). It stops before building anything: a
  real release only runs in the Release workflow. `ERIKTERM_FIRST_RELEASE=true` in front shows what *First release*
  would do.

## When something fails

Look at which job of the Release run failed:

| Job | What to do |
| --- | --- |
| *Check the commit* | No green CI run for the head of `main`: wait for CI, or fix it, then run the workflow again. *First release* ticked while a `v*` tag exists: run it without. |
| *Next version*, *build*, *attest* | Nothing was released. **Re-run failed jobs**, or run the workflow again (dry run off). A failed *attest* that is re-run signs the same files again, which is harmless. |
| *semantic-release*, before the tag | Nothing was released (the log says so). Re-run, or run the workflow again. "The binaries were built as X, but the next version is now Y" means another release happened in between: run the workflow again. The attestations the *attest* job already made stay in the repository; a new run builds and signs again, and what counts are the files on the release. |
| *semantic-release*, after the tag | Rare (a GitHub outage while uploading). semantic-release now counts the tag as released, so a re-run finds nothing to do: finish the GitHub release by hand with the run's artifacts (`gh run download <run id> --pattern 'erikterm-*' --dir artifacts`, then `node eng/release-assets.mjs collect <version> artifacts dist`, which fills `dist/` and writes its `SHA256SUMS`; then `gh release create` or `gh release upload` with `dist/*` and the bundle from the run's `provenance` artifact), then publish the packages. With [immutable releases](#immutable-releases) on, upload while the release is a draft (`gh release create --draft`, or the draft the run left behind) and publish it last (`gh release edit <tag> --draft=false`): a published release takes no more files. A failed release also opens an issue *The automated release is failing*, closed by the next successful one. |
| *packages* | The erikterm release is done. **Actions → Publish packages → Run workflow** (branch `main`) with the version, e.g. `1.2.1`. Every step can run twice. A failed *Signing key* has published nothing; its error says which of [Signing](#signing) is off. "The database is signed" from *Add it to the pacman repository*: `ARCH_SIGNING_KEY` is missing. |
| *winget* (a warning) | The erikterm release is done. Read the job's log (a token that expired or lacks `public_repo`, a validation error from wingetcreate), fix it, then re-run the *winget* job (the run itself succeeded, so use the job's own re-run button); or submit by hand ([winget](#by-hand)). |

Don't edit `CHANGELOG.md` or create `v*` tags by hand.
