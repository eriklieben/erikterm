// The release assets: what a GitHub release of erikterm carries, and the checks around them. No dependencies.
//
//   node eng/release-assets.mjs verify <version> --dry-run=<true|false>
//       semantic-release's verifyRelease step (@semantic-release/exec, release.config.mjs), once the next version is known.
//       Dry run (the Release workflow's `version` job, local dry runs): writes version=<version> to GITHUB_OUTPUT, so the
//       build jobs build exactly that version. Real run (the `release` job): the version must be ERIKTERM_RELEASE_VERSION,
//       the one the binaries in dist/ were built with (another release in between would change it), and dist/ must hold
//       every asset, its SBOM (for that version) and a SHA256SUMS that matches them, and nothing besides them but the
//       provenance bundle of that version. Anything else stops the release before a tag or a GitHub release exists.
//   node eng/release-assets.mjs collect <version> <from> [dir]
//       The Release workflow's `attest` and `release` jobs, on the downloaded build artifacts (one folder per artifact
//       in <from>): takes exactly the files of ARTIFACTS below into <dir> (default dist), writes <dir>/SHA256SUMS and
//       checks the set as `verify` does. An artifact or a file that isn't on the list, or one that is missing, stops
//       the job: nothing else is ever signed or released.
//   node eng/release-assets.mjs checksums [dir]
//       Writes <dir>/SHA256SUMS (default dir: dist) for every other file in it, in `sha256sum -c` format.
//
// Environment: ERIKTERM_RELEASE_VERSION, ERIKTERM_RELEASE_DIR (default dist), GITHUB_OUTPUT, GITHUB_STEP_SUMMARY.
// Tests: node --test eng/release-assets.test.mjs
import { createHash } from "node:crypto";
import { appendFileSync, copyFileSync, existsSync, lstatSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

/**
 * The one list of what is signed and released: the artifacts build-binaries.yml uploads (one per runtime, named
 * erikterm-<rid>) and the downloads each of them holds. Each download has <asset>.spdx.json next to it. A new download
 * is added here and nowhere else in the checks; release.config.mjs gives it its label on the release.
 */
export const ARTIFACTS = {
  "erikterm-linux-x64": ["erikterm-linux-x64.tar.gz"],
  "erikterm-osx-arm64": ["erikterm-osx-arm64.tar.gz"],
  "erikterm-osx-x64": ["erikterm-osx-x64.tar.gz"],
  "erikterm-win-x64": ["erikterm-win-x64.zip", "erikterm-win-x64-setup.exe"],
};
/** The downloads of a release, one per platform (plus the Windows installer). */
export const ASSETS = Object.values(ARTIFACTS).flat();
export const SUMS = "SHA256SUMS";
/** The provenance bundle the attest job makes; the release job puts it next to the assets after SHA256SUMS exists. */
export const bundleName = (version) => `erikterm-v${version}.intoto.jsonl`;
const withSboms = (assets) => assets.flatMap((asset) => [asset, `${asset}.spdx.json`]);
const SEMVER = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/;

export class AssetError extends Error {}

export const sha256 = (file) => createHash("sha256").update(readFileSync(file)).digest("hex");

/** Orders file names by UTF-16 code units, as sort() does without a compare function: the same on every locale. */
const byCodeUnits = (a, b) => {
  if (a === b) return 0;
  return a < b ? -1 : 1;
};

/** The text of SHA256SUMS for `files` (names in `dir`), sorted by name. */
export function checksums(dir, files) {
  return [...files].sort(byCodeUnits).map((name) => `${sha256(path.join(dir, name))}  ${name}\n`).join("");
}

/** Writes dir/SHA256SUMS for every regular file in `dir` except SHA256SUMS itself. Returns the file names. */
export function writeChecksums(dir) {
  const files = readdirSync(dir).filter((name) => name !== SUMS && statSync(path.join(dir, name)).isFile());
  writeFileSync(path.join(dir, SUMS), checksums(dir, files));
  return files;
}

/** Throws AssetError unless `names` is exactly `expected`; `where` names the place in the message. */
function exactly(where, names, expected) {
  const missing = expected.filter((name) => !names.includes(name));
  if (missing.length) throw new AssetError(`missing in ${where}: ${missing.join(", ")}`);
  const extra = names.filter((name) => !expected.includes(name));
  if (extra.length) throw new AssetError(`not expected in ${where}: ${extra.join(", ")}`);
}

/**
 * Copies the release assets out of the downloaded build artifacts: `from` holds one folder per artifact, as
 * actions/download-artifact and `gh run download` leave them. Exactly the artifacts of ARTIFACTS, each with exactly
 * its files, all regular files; `dir` must be new or empty. Anything else throws AssetError before a file is copied.
 * Returns the file names.
 */
export function collectArtifacts(from, dir) {
  if (existsSync(dir) && readdirSync(dir).length) throw new AssetError(`${dir}/ isn't empty`);
  exactly(`${from}/`, readdirSync(from), Object.keys(ARTIFACTS));
  const files = [];
  for (const [artifact, assets] of Object.entries(ARTIFACTS)) {
    const folder = path.join(from, artifact);
    if (!lstatSync(folder).isDirectory()) throw new AssetError(`${folder} isn't a folder`);
    const expected = withSboms(assets);
    exactly(`${folder}/`, readdirSync(folder), expected);
    for (const name of expected) {
      if (!lstatSync(path.join(folder, name)).isFile()) throw new AssetError(`${path.join(folder, name)} isn't a regular file`);
      files.push([folder, name]);
    }
  }
  mkdirSync(dir, { recursive: true });
  for (const [folder, name] of files) copyFileSync(path.join(folder, name), path.join(dir, name));
  return files.map(([, name]) => name);
}

/**
 * Throws AssetError unless `dir` holds a complete, consistent set of release assets for `version` and nothing else
 * (the provenance bundle of that version may be there).
 */
export function verifyAssets(dir, version) {
  const expected = withSboms(ASSETS);
  const present = readdirSync(dir).filter((name) => name !== bundleName(version));
  exactly(`${dir}/`, present, [...expected, SUMS]);
  for (const name of readdirSync(dir)) {
    if (!lstatSync(path.join(dir, name)).isFile()) throw new AssetError(`${path.join(dir, name)} isn't a regular file`);
  }

  for (const asset of ASSETS) {
    const sbom = JSON.parse(readFileSync(path.join(dir, `${asset}.spdx.json`), "utf8"));
    const described = sbom.packages?.find((p) => sbom.documentDescribes?.includes(p.SPDXID));
    if (described?.name !== asset || described?.versionInfo !== version) {
      throw new AssetError(`${asset}.spdx.json describes ${described?.name} ${described?.versionInfo}, not ${asset} ${version}`);
    }
    const hash = described.checksums?.find((c) => c.algorithm === "SHA256")?.checksumValue;
    if (hash !== sha256(path.join(dir, asset))) throw new AssetError(`${asset}.spdx.json has another SHA-256 than ${asset}`);
  }

  const listed = new Map(
    readFileSync(path.join(dir, SUMS), "utf8")
      .split("\n")
      .filter(Boolean)
      .map((line) => {
        const m = /^([0-9a-f]{64}) [ *](.+)$/.exec(line);
        if (!m) throw new AssetError(`${SUMS}: bad line "${line}"`);
        return [m[2], m[1]];
      }),
  );
  exactly(SUMS, [...listed.keys()], expected);
  for (const name of expected) {
    if (listed.get(name) !== sha256(path.join(dir, name))) throw new AssetError(`${SUMS} doesn't match ${name}`);
  }
}

function verify(version, dryRun, env) {
  if (!SEMVER.test(version ?? "")) throw new AssetError(`not a version: ${version}`);
  if (dryRun) {
    console.log(`[release-assets] next version: ${version}`);
    if (env.GITHUB_OUTPUT) appendFileSync(env.GITHUB_OUTPUT, `version=${version}\n`);
    return;
  }
  const built = env.ERIKTERM_RELEASE_VERSION;
  if (!built) {
    throw new AssetError("ERIKTERM_RELEASE_VERSION isn't set: a real release only runs in the Release workflow, which builds the binaries first (docs/releasing.md).");
  }
  if (built !== version) {
    throw new AssetError(`the binaries were built as ${built}, but the next version is now ${version} (another release happened in between?): start the Release workflow again.`);
  }
  const dir = env.ERIKTERM_RELEASE_DIR || "dist";
  verifyAssets(dir, version);
  console.log(`[release-assets] ${dir}/ has every asset of ${version}, with SBOMs and ${SUMS}`);
}

function main(argv, env) {
  const [command, ...rest] = argv;
  if (command === "verify") {
    const dryRun = rest.includes("--dry-run") || rest.includes("--dry-run=true");
    verify(rest.find((a) => !a.startsWith("--")), dryRun, env);
  } else if (command === "collect" && rest.length >= 2) {
    const [version, from, dir = "dist"] = rest;
    if (!SEMVER.test(version)) throw new AssetError(`not a version: ${version}`);
    const files = collectArtifacts(from, dir);
    writeChecksums(dir);
    verifyAssets(dir, version);
    console.log(`[release-assets] ${dir}/: the ${files.length} files of ${version} from ${from}/, and ${SUMS}`);
  } else if (command === "checksums") {
    const dir = rest[0] ?? "dist";
    const files = writeChecksums(dir);
    console.log(`[release-assets] ${dir}/${SUMS}: ${files.length} file(s)`);
  } else {
    console.error("usage: node eng/release-assets.mjs verify <version> --dry-run=<true|false> | collect <version> <from> [dir] | checksums [dir]");
    process.exit(2);
  }
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  try {
    main(process.argv.slice(2), process.env);
  } catch (error) {
    if (!(error instanceof AssetError)) throw error;
    console.error(`[release-assets] error: ${error.message}`);
    process.exit(1);
  }
}
