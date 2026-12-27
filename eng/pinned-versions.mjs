// The versions that are pinned by hand, compared with their upstream's newest stable release. No dependencies.
//
// Dependabot reads manifests (package.json, the project files, global.json, the actions in workflows). These pins sit
// in script and workflow text, where no tool looks: a download with its SHA-256, a commit, an image digest. Nothing
// said so when one of them fell behind, security fixes included. This script does, once a week
// (.github/workflows/pinned-versions.yml, which keeps one issue up to date) and by hand:
//
//   node eng/pinned-versions.mjs                  prints a table; exit code 0 whether something is behind or not
//   node eng/pinned-versions.mjs --report <file>  also writes the report as Markdown (the issue's text)
//
// Exit code 1 means the check itself is broken: a pin isn't where PINS says, two places that must agree don't, or an
// upstream didn't answer. It only reads: the files of the checkout and public pages (the GitHub API, Docker Hub).
//
// A new hand-pinned version: add it to PINS. The test "finds every pin in the repository" fails when a pattern no
// longer matches its file, so a pin can't drop out of the watch unnoticed.
//
// Environment: GH_TOKEN or GITHUB_TOKEN (optional, a read-only token raises the GitHub API's rate limit),
// GITHUB_API_URL (optional), GITHUB_OUTPUT (optional: behind=<count> and the report).
// Tests: node --test eng/pinned-versions.test.mjs
import { createHash, randomUUID } from "node:crypto";
import { appendFileSync, readFileSync, writeFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const DEFAULT_API_URL = "https://api.github.com";
const DAY = 24 * 60 * 60 * 1000;

/**
 * The pins. `where` lists every place the pin is written: a file and a pattern whose first group is the pinned value;
 * all places must hold the same value. `upstream` says how to find the newest one:
 * - release: the newest stable release of a GitHub repository (not a draft, not a prerelease), by version number.
 *   `tag` turns a tag name into a version, or null for tags that aren't a release of this thing. `hold` (optional, a
 *   version prefix such as "6.") keeps the comparison within one line of versions, for a pin that stays there on
 *   purpose; newer lines are then only mentioned.
 * - file: a file on the default branch of a GitHub repository, by its SHA-256 (the pin is the SHA-256 of that file).
 * - image: the digest of a Docker Hub tag. Such a tag moves every week, so it only counts as behind once the pin is
 *   older than `maxAgeDays`; the pin's date comes from the `dated` pattern (the comment next to the pin).
 */
export const PINS = [
  {
    name: "Windows console host (ConPTY, from Windows Terminal)",
    ships: true,
    where: [{ file: "scripts/publish-windows.ps1", pattern: /^[ \t]*\$conptyTag = 'v([0-9.]+)'$/m }],
    upstream: { kind: "release", repo: "microsoft/terminal", tag: (name) => /^v([0-9.]+)$/.exec(name)?.[1] ?? null },
    update: "`$conptyTag`, `$conptyVersion` and `$conptySha256` together",
  },
  {
    name: "Inno Setup (builds the Windows installer)",
    ships: true,
    where: [{ file: ".github/workflows/build-binaries.yml", pattern: /^[ \t]*\$innoVersion = '([0-9.]+)'$/m }],
    upstream: {
      kind: "release",
      repo: "jrsoftware/issrc",
      tag: (name) => /^is-(\d+(?:_\d+)+)$/.exec(name)?.[1].replaceAll("_", ".") ?? null,
      // Stays on Inno Setup 6, which still gets fixes: 7 is a new major version, a move to decide and test by hand.
      hold: "6.",
    },
    update: "`$innoVersion` and `$innoSha256` together",
  },
  {
    name: "wingetcreate (submits the installer to winget)",
    ships: false,
    where: [
      { file: ".github/workflows/release.yml", pattern: /^[ \t]*WINGETCREATE_URL: https:\/\/github\.com\/microsoft\/winget-create\/releases\/download\/v([0-9.]+)\/wingetcreate\.exe$/m },
    ],
    upstream: { kind: "release", repo: "microsoft/winget-create", tag: (name) => /^v([0-9.]+)$/.exec(name)?.[1] ?? null },
    update: "`WINGETCREATE_URL` and `WINGETCREATE_SHA256` together; the manifest schema in `packaging/winget/` may have to follow",
  },
  {
    name: "JetBrains Mono (the font of the integration scenarios)",
    ships: false,
    where: [
      { file: ".github/workflows/build.yml", pattern: /Invoke-WebRequest [^\n]*JetBrains\/JetBrainsMono\/releases\/download\/v([0-9.]+)\/JetBrainsMono-\1\.zip/ },
      { file: ".github/workflows/build.yml", pattern: /curl [^\n]*JetBrains\/JetBrainsMono\/releases\/download\/v([0-9.]+)\/JetBrainsMono-\1\.zip/ },
    ],
    upstream: { kind: "release", repo: "JetBrains/JetBrainsMono", tag: (name) => /^v([0-9.]+)$/.exec(name)?.[1] ?? null },
    update: "both downloads, and the SHA-256 of the Windows one",
  },
  {
    name: "libfuzzer-dotnet (the fuzzing driver)",
    ships: false,
    where: [{ file: "fuzz/build-driver.sh", pattern: /^sha256=([0-9a-f]{64})$/m }],
    upstream: { kind: "file", repo: "Metalnem/libfuzzer-dotnet", file: "libfuzzer-dotnet.cc" },
    update: "`commit` and `sha256` together, after reading the change",
  },
  {
    name: "Arch Linux image (integration scenarios, pacman package)",
    ships: false,
    where: [
      { file: ".github/workflows/build.yml", pattern: /^[ \t]*container: archlinux:base-devel@(sha256:[0-9a-f]{64})$/m, dated: /image index digest of (\d{4}-\d{2}-\d{2})/ },
      { file: ".github/workflows/packages.yml", pattern: /^[ \t]*container: archlinux:base-devel@(sha256:[0-9a-f]{64})$/m, dated: /image index digest of (\d{4}-\d{2}-\d{2})/ },
    ],
    upstream: { kind: "image", repository: "library/archlinux", tag: "base-devel", maxAgeDays: 90 },
    update: "the digest and the date in the comment, in both workflows",
  },
];

export class PinError extends Error {}

/** Compares two dotted versions number by number: negative, zero or positive. A missing part counts as 0. */
export function compareVersions(a, b) {
  const [x, y] = [a, b].map((version) => version.split(".").map(Number));
  for (let i = 0; i < Math.max(x.length, y.length); i++) {
    const difference = (x[i] ?? 0) - (y[i] ?? 0);
    if (difference) return difference;
  }
  return 0;
}

/** The first two parts of a version, with a dot at the end: the line a patch release stays in ("6.7."). */
const lineOf = (version) => `${version.split(".").slice(0, 2).join(".")}.`;

/** The pinned value of `pin` (and its date, for an image), read with `read(file)`. Throws PinError. */
export function readPin(pin, read) {
  const found = pin.where.map(({ file, pattern, dated }) => {
    const text = read(file);
    const value = pattern.exec(text)?.[1];
    if (!value) throw new PinError(`${pin.name}: no pin in ${file} (the pattern in eng/pinned-versions.mjs no longer matches)`);
    const date = dated ? dated.exec(text)?.[1] : undefined;
    if (dated && !date) throw new PinError(`${pin.name}: no date next to the pin in ${file}`);
    return { file, value, date };
  });
  const differs = found.find((place) => place.value !== found[0].value || place.date !== found[0].date);
  if (differs) {
    const dates = differs.date ? ` (${found[0].date}, ${differs.date})` : "";
    throw new PinError(`${pin.name}: ${found[0].file} has ${found[0].value} and ${differs.file} has ${differs.value}${dates}`);
  }
  return { value: found[0].value, date: found[0].date };
}

/**
 * The stable releases of `upstream` among the GitHub API's `releases`, newest version first:
 * `[{ version, url, security }]`. `security` says whether the release's own text mentions security.
 */
export function stableReleases(upstream, releases) {
  return releases
    .filter((release) => !release.draft && !release.prerelease)
    .map((release) => ({
      version: upstream.tag(release.tag_name ?? ""),
      // Made here from the checked tag name, not taken from the answer: it goes into the report.
      url: `https://github.com/${upstream.repo}/releases/tag/${encodeURIComponent(release.tag_name ?? "")}`,
      security: /secur|vulnerab|CVE-\d|MSRC/i.test(release.body ?? ""),
    }))
    .filter((release) => release.version)
    .sort((a, b) => compareVersions(b.version, a.version));
}

/** A pin against stable releases: `{ state, newest, url, note }`, state "current" or "behind". */
export function compareRelease(pinned, upstream, releases) {
  const stable = stableReleases(upstream, releases);
  const counted = upstream.hold ? stable.filter((release) => release.version.startsWith(upstream.hold)) : stable;
  if (!counted.length) {
    const line = upstream.hold ? ` ${upstream.hold}x` : "";
    throw new PinError(`no stable release${line} of ${upstream.repo}`);
  }
  const newest = counted[0];
  const newer = counted.filter((release) => compareVersions(release.version, pinned) > 0);
  const notes = [];
  if (newer.length) {
    const sameLine = newer.find((release) => release.version.startsWith(lineOf(pinned)));
    if (sameLine && sameLine !== newest) notes.push(`newest ${lineOf(pinned)}x: ${sameLine.version}`);
    if (newer.some((release) => release.security)) notes.push("a newer release mentions security");
  }
  if (upstream.hold && compareVersions(stable[0].version, newest.version) > 0) notes.push(`held at ${upstream.hold}x, newest overall: ${stable[0].version}`);
  return { state: newer.length ? "behind" : "current", newest: newest.version, url: newest.url, note: notes.join("; ") };
}

/** An image pin against the tag's digest now: behind only when it differs and the pin is older than maxAgeDays. */
export function compareImage(pinned, upstream, digest, now) {
  const age = Math.floor((now - Date.parse(`${pinned.date}T00:00:00Z`)) / DAY);
  if (Number.isNaN(age)) throw new PinError(`not a date: ${pinned.date}`);
  const url = `https://hub.docker.com/_/${upstream.repository.replace(/^library\//, "")}/tags?name=${upstream.tag}`;
  if (digest === pinned.value) return { state: "current", newest: digest, url, note: "" };
  const old = age > upstream.maxAgeDays;
  return { state: old ? "behind" : "current", newest: digest, url, note: `pinned ${age} days ago; the tag moves often, so it counts after ${upstream.maxAgeDays} days` };
}

function client({ fetch, token, apiUrl }) {
  const get = async (url, headers = {}) => {
    const response = await fetch(url, { headers });
    if (!response.ok) throw new PinError(`${url} answered ${response.status}`);
    return response;
  };
  const github = { Accept: "application/vnd.github+json", ...(token ? { Authorization: `Bearer ${token}` } : {}) };
  return {
    releases: async (repo) => (await get(`${apiUrl}/repos/${repo}/releases?per_page=100`, github)).json(),
    // The file as it is on the default branch, through the API (raw media type), so the token and its limit apply.
    file: async (repo, file) => Buffer.from(await (await get(`${apiUrl}/repos/${repo}/contents/${file}`, { ...github, Accept: "application/vnd.github.raw+json" })).arrayBuffer()),
    tag: async (repository, tag) => (await get(`https://hub.docker.com/v2/repositories/${repository}/tags/${tag}`)).json(),
  };
}

// What upstream hands back ends up in the report: only values of the expected shape get there.
const DIGEST = /^sha256:[0-9a-f]{64}$/;

async function check(pin, pinned, api, now) {
  const { upstream } = pin;
  if (upstream.kind === "release") return compareRelease(pinned.value, upstream, await api.releases(upstream.repo));
  if (upstream.kind === "file") {
    const newest = createHash("sha256").update(await api.file(upstream.repo, upstream.file)).digest("hex");
    const url = `https://github.com/${upstream.repo}/commits/HEAD/${upstream.file}`;
    return { state: newest === pinned.value ? "current" : "behind", newest, url, note: newest === pinned.value ? "" : `${upstream.file} changed upstream` };
  }
  const { digest } = await api.tag(upstream.repository, upstream.tag);
  if (!DIGEST.test(digest ?? "")) throw new PinError(`Docker Hub gave no digest for ${upstream.repository}:${upstream.tag}`);
  return compareImage(pinned, upstream, digest, now);
}

/**
 * Checks every pin: `[{ name, ships, files, pinned, newest, url, state, note, update }]` with state "current",
 * "behind" or "error" (then `note` says what went wrong). Never throws for a single pin.
 */
export async function checkPins({ pins = PINS, read, fetch = globalThis.fetch, token, apiUrl = DEFAULT_API_URL, now = Date.now() }) {
  const api = client({ fetch, token, apiUrl });
  return Promise.all(
    pins.map(async (pin) => {
      const row = { name: pin.name, ships: pin.ships, files: [...new Set(pin.where.map((place) => place.file))], update: pin.update };
      try {
        const pinned = readPin(pin, read);
        return { ...row, pinned: pinned.value, ...(await check(pin, pinned, api, now)) };
      } catch (error) {
        if (!(error instanceof PinError) && !(error instanceof TypeError)) throw error; // TypeError: fetch failed
        return { ...row, pinned: "?", newest: "?", url: "", state: "error", note: error.message };
      }
    }),
  );
}

/** Long hashes and digests, shortened for reading. */
const short = (value) => value.replace(/^(sha256:)?([0-9a-f]{12})[0-9a-f]{52}$/, "$1$2…");

/** The table for the terminal. */
export function table(rows) {
  const cells = [["pin", "pinned", "newest stable", "state"], ...rows.map((row) => [row.name, short(row.pinned), short(row.newest), row.note ? `${row.state} (${row.note})` : row.state])];
  const widths = [0, 1, 2].map((column) => Math.max(...cells.map((line) => line[column].length)));
  return cells.map((line) => `${line[0].padEnd(widths[0])}  ${line[1].padEnd(widths[1])}  ${line[2].padEnd(widths[2])}  ${line[3]}`).join("\n");
}

/** One pin that is behind, as a row of the report's table. */
function reportRow(row) {
  const ships = row.ships ? " (**part of the downloads**)" : "";
  const note = row.note ? `<br>${row.note}` : "";
  const files = row.files.map((file) => `\`${file}\``).join(", ");
  return `| ${row.name}${ships} | \`${short(row.pinned)}\` | [\`${short(row.newest)}\`](${row.url})${note} | ${files} | ${row.update} |`;
}

/** The issue's text: the pins that are behind. The same findings give the same text, so the issue only changes when they do. */
export function report(rows) {
  const behind = rows.filter((row) => row.state === "behind");
  const lines = [
    "These versions are pinned by hand in scripts and workflows, where Dependabot doesn't look, and their upstream has a newer stable release:",
    "",
    "| What | Pinned | Newest stable | Where | To update |",
    "| --- | --- | --- | --- | --- |",
    ...behind.map(reportRow),
    "",
    "Read the upstream release notes first: an update of something that is part of the downloads is a `fix` (with the label `security` when it fixes a vulnerability, so it is released at once); the others are `ci` or `build`.",
    "",
    "This issue is kept by the *Pinned versions* workflow (`eng/pinned-versions.mjs`, Mondays): it changes the list when the findings change and closes the issue when every pin is current. To stay on an older line of versions on purpose, give the pin a `hold` in that script.",
  ];
  return `${lines.join("\n")}\n`;
}

async function main(argv, env) {
  const reportFile = argv[0] === "--report" ? argv[1] : undefined;
  if (argv.length && !reportFile) {
    console.error("usage: node eng/pinned-versions.mjs [--report <file>]");
    return 2;
  }
  const rows = await checkPins({
    read: (file) => readFileSync(path.join(ROOT, file), "utf8"),
    token: env.GH_TOKEN || env.GITHUB_TOKEN,
    apiUrl: env.GITHUB_API_URL || DEFAULT_API_URL,
  });
  console.log(table(rows));
  const behind = rows.filter((row) => row.state === "behind");
  const errors = rows.filter((row) => row.state === "error");
  console.log(`\n${rows.length} pins: ${behind.length} behind, ${errors.length} not checked`);
  for (const row of errors) console.error(`::error title=Pinned versions::${row.note}`);
  if (errors.length) return 1;

  const text = behind.length ? report(rows) : "";
  if (reportFile) writeFileSync(reportFile, text);
  if (env.GITHUB_OUTPUT) {
    const delimiter = `report-${randomUUID()}`;
    appendFileSync(env.GITHUB_OUTPUT, `behind=${behind.length}\nreport<<${delimiter}\n${text}${delimiter}\n`);
  }
  return 0;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) process.exit(await main(process.argv.slice(2), process.env));
