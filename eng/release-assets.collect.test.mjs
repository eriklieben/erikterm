// Tests of eng/release-assets.mjs taking the release assets out of downloaded build artifacts, and of the rule that
// nothing but the listed files is signed or released:
//   node --test eng/release-assets.collect.test.mjs
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { after, beforeEach, describe, it } from "node:test";
import { fileURLToPath } from "node:url";
import { ARTIFACTS, ASSETS, SUMS, bundleName, collectArtifacts, sha256, verifyAssets, writeChecksums } from "./release-assets.mjs";

const script = path.join(path.dirname(fileURLToPath(import.meta.url)), "release-assets.mjs");
const VERSION = "1.2.1";
let root, from, dir;
const roots = [];
after(() => roots.forEach((d) => rmSync(d, { recursive: true, force: true })));

/** The build artifacts as actions/download-artifact leaves them without merge-multiple: one folder per artifact. */
function artifacts(version = VERSION) {
  root = mkdtempSync(path.join(tmpdir(), "release-collect-"));
  roots.push(root);
  from = path.join(root, "artifacts");
  dir = path.join(root, "dist");
  for (const [artifact, assets] of Object.entries(ARTIFACTS)) {
    const folder = path.join(from, artifact);
    mkdirSync(folder, { recursive: true });
    for (const asset of assets) {
      writeFileSync(path.join(folder, asset), `bytes of ${asset}`);
      const sbom = {
        documentDescribes: ["SPDXRef-Package-x"],
        packages: [{ SPDXID: "SPDXRef-Package-x", name: asset, versionInfo: version, checksums: [{ algorithm: "SHA256", checksumValue: sha256(path.join(folder, asset)) }] }],
      };
      writeFileSync(path.join(folder, `${asset}.spdx.json`), JSON.stringify(sbom));
    }
  }
}

const run = (args) => spawnSync(process.execPath, [script, ...args], { encoding: "utf8", env: { PATH: process.env.PATH } });
const nothingCollected = () => assert.ok(!existsSync(dir) || readdirSync(dir).length === 0, "dist/ must stay empty");

describe("the list of artifacts", () => {
  it("names the four builds and the five downloads", () => {
    assert.deepEqual(Object.keys(ARTIFACTS), ["erikterm-linux-x64", "erikterm-osx-arm64", "erikterm-osx-x64", "erikterm-win-x64"]);
    assert.deepEqual(ASSETS, ["erikterm-linux-x64.tar.gz", "erikterm-osx-arm64.tar.gz", "erikterm-osx-x64.tar.gz", "erikterm-win-x64.zip", "erikterm-win-x64-setup.exe"]);
  });
});

describe("collectArtifacts", () => {
  beforeEach(() => artifacts());

  it("takes every download and its SBOM, and nothing else", () => {
    const files = collectArtifacts(from, dir);

    assert.equal(files.length, ASSETS.length * 2);
    assert.deepEqual(readdirSync(dir).sort(), ASSETS.flatMap((a) => [a, `${a}.spdx.json`]).sort());
    assert.equal(readFileSync(path.join(dir, "erikterm-win-x64-setup.exe"), "utf8"), "bytes of erikterm-win-x64-setup.exe");
  });

  it("refuses an artifact that no build makes", () => {
    mkdirSync(path.join(from, "erikterm-extra"));
    writeFileSync(path.join(from, "erikterm-extra", "erikterm-extra.tar.gz"), "x");

    assert.throws(() => collectArtifacts(from, dir), /not expected in .*artifacts\/: erikterm-extra/);
    nothingCollected();
  });

  it("refuses a missing artifact", () => {
    rmSync(path.join(from, "erikterm-osx-x64"), { recursive: true });

    assert.throws(() => collectArtifacts(from, dir), /missing in .*artifacts\/: erikterm-osx-x64/);
    nothingCollected();
  });

  it("refuses an extra file in an artifact", () => {
    writeFileSync(path.join(from, "erikterm-linux-x64", "erikterm-linux-x64.extra.spdx.json"), "{}");

    assert.throws(() => collectArtifacts(from, dir), /not expected in .*erikterm-linux-x64\/: erikterm-linux-x64\.extra\.spdx\.json/);
    nothingCollected();
  });

  it("refuses a download that sits in another build's artifact", () => {
    writeFileSync(path.join(from, "erikterm-osx-arm64", "erikterm-win-x64.zip"), "from the wrong build");

    assert.throws(() => collectArtifacts(from, dir), /not expected in .*erikterm-osx-arm64\/: erikterm-win-x64\.zip/);
    nothingCollected();
  });

  it("refuses a missing file in an artifact", () => {
    rmSync(path.join(from, "erikterm-win-x64", "erikterm-win-x64-setup.exe.spdx.json"));

    assert.throws(() => collectArtifacts(from, dir), /missing in .*erikterm-win-x64\/: erikterm-win-x64-setup\.exe\.spdx\.json/);
    nothingCollected();
  });

  it("refuses a link in place of a file", { skip: process.platform === "win32" }, () => {
    const file = path.join(from, "erikterm-linux-x64", "erikterm-linux-x64.tar.gz");
    rmSync(file);
    symlinkSync(path.join(from, "erikterm-osx-x64", "erikterm-osx-x64.tar.gz"), file);

    assert.throws(() => collectArtifacts(from, dir), /isn't a regular file/);
    nothingCollected();
  });

  it("refuses a file in place of an artifact's folder", () => {
    rmSync(path.join(from, "erikterm-osx-x64"), { recursive: true });
    writeFileSync(path.join(from, "erikterm-osx-x64"), "x");

    assert.throws(() => collectArtifacts(from, dir), /isn't a folder/);
    nothingCollected();
  });

  it("refuses a dist/ that already holds something", () => {
    mkdirSync(dir);
    writeFileSync(path.join(dir, "erikterm-left-over.tar.gz"), "x");

    assert.throws(() => collectArtifacts(from, dir), /isn't empty/);
    assert.deepEqual(readdirSync(dir), ["erikterm-left-over.tar.gz"]);
  });
});

describe("collect (the step of the attest and release jobs)", () => {
  beforeEach(() => artifacts());

  it("leaves a dist/ that passes the release check, with SHA256SUMS", () => {
    const result = run(["collect", VERSION, from, dir]);

    assert.equal(result.status, 0, result.stderr);
    assert.equal(readFileSync(path.join(dir, SUMS), "utf8").trim().split("\n").length, ASSETS.length * 2);
    assert.doesNotThrow(() => verifyAssets(dir, VERSION));
  });

  it("writes the same SHA256SUMS every time, so two jobs can compare theirs", () => {
    const second = path.join(root, "dist-2");

    run(["collect", VERSION, from, dir]);
    run(["collect", VERSION, from, second]);

    assert.equal(readFileSync(path.join(second, SUMS), "utf8"), readFileSync(path.join(dir, SUMS), "utf8"));
  });

  it("fails on an artifact that isn't on the list", () => {
    mkdirSync(path.join(from, "erikterm-extra"));

    const result = run(["collect", VERSION, from, dir]);

    assert.equal(result.status, 1);
    assert.match(result.stderr, /not expected in .*: erikterm-extra/);
    nothingCollected();
  });

  it("fails on artifacts built as another version", () => {
    artifacts("1.2.0");

    const result = run(["collect", VERSION, from, dir]);

    assert.equal(result.status, 1);
    assert.match(result.stderr, /describes erikterm-linux-x64\.tar\.gz 1\.2\.0/);
  });

  it("fails without a version", () => {
    const result = run(["collect", "artifacts", from, dir]);

    assert.equal(result.status, 1);
    assert.match(result.stderr, /not a version/);
  });
});

describe("verifyAssets: nothing but the listed files", () => {
  beforeEach(() => {
    artifacts();
    collectArtifacts(from, dir);
    writeChecksums(dir);
  });

  it("accepts the provenance bundle of the version next to the assets", () => {
    writeFileSync(path.join(dir, bundleName(VERSION)), "{}");

    assert.doesNotThrow(() => verifyAssets(dir, VERSION));
  });

  it("refuses an SBOM that belongs to no download", () => {
    writeFileSync(path.join(dir, "erikterm-other.spdx.json"), "{}");

    assert.throws(() => verifyAssets(dir, VERSION), /not expected in .*: erikterm-other\.spdx\.json/);
  });

  it("refuses a provenance bundle of another version", () => {
    writeFileSync(path.join(dir, bundleName("1.2.0")), "{}");

    assert.throws(() => verifyAssets(dir, VERSION), /not expected in .*: erikterm-v1\.2\.0\.intoto\.jsonl/);
  });

  it("refuses a folder among the assets", () => {
    mkdirSync(path.join(dir, "more"));

    assert.throws(() => verifyAssets(dir, VERSION), /not expected in .*: more/);
  });

  it("refuses a SHA256SUMS that lists a file that isn't released", () => {
    const sums = path.join(dir, SUMS);
    writeFileSync(sums, readFileSync(sums, "utf8") + `${"0".repeat(64)}  erikterm-other.tar.gz\n`);

    assert.throws(() => verifyAssets(dir, VERSION), /not expected in SHA256SUMS: erikterm-other\.tar\.gz/);
  });
});
