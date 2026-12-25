// Tests of eng/pr-description.mjs:
//   node --test eng/pr-description.test.mjs
// The last part runs the real commit analyzer with release.config.mjs on the same texts, so it needs the release
// tooling (pnpm install): skipped without it locally, a failure without it in CI.
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { describe, it } from "node:test";
import { fileURLToPath } from "node:url";
import { breakingLines, checkDescription, readTitle } from "./pr-description.mjs";

const script = path.join(path.dirname(fileURLToPath(import.meta.url)), "pr-description.mjs");
const run = (title, body) =>
  spawnSync(process.execPath, [script], { encoding: "utf8", env: { PATH: process.env.PATH, PR_TITLE: title, PR_BODY: body } });

// Descriptions as pull requests have them (the template's headings), one per case.
const PLAIN = "## What and why\n\nThe tab bar scrolls.\n\n## How it was tested\n\n- by hand\n";
const BREAKING = [
  ["a footer", `${PLAIN}\nBREAKING CHANGE: the option tabs.scroll is gone\n`],
  ["the plural keyword", `${PLAIN}\nBREAKING CHANGES: two options are gone\n`],
  ["the keyword with a dash", `${PLAIN}\nBREAKING-CHANGE: the option is gone\n`],
  ["lower case", `${PLAIN}\nbreaking change: none really\n`],
  ["without a colon", `${PLAIN}\nBreaking change in the config file format\n`],
  ["a list item", `${PLAIN}\n* BREAKING CHANGE: the option is gone\n`],
  ["indented", `${PLAIN}\n    BREAKING CHANGE: the option is gone\n`],
  ["Windows line ends", PLAIN.replaceAll("\n", "\r\n") + "\r\nBREAKING CHANGE: the option is gone\r\n"],
];
const HARMLESS = [
  ["no such line", PLAIN],
  ["the words inside a sentence", `${PLAIN}\nThis is not a BREAKING CHANGE: the option stays.\n`],
  ["a heading that only contains the words", `${PLAIN}\n## No BREAKING CHANGE\n`],
  ["a similar word", `${PLAIN}\nBREAKING CHANGELOG entries were merged\n`],
  ["an empty description", ""],
];

describe("breakingLines", () => {
  for (const [name, body] of BREAKING) {
    it(`finds ${name}`, () => {
      // Act
      const lines = breakingLines(body);

      // Assert
      assert.equal(lines.length, 1);
      assert.match(lines[0].text, /breaking.change/i);
    });
  }

  for (const [name, body] of HARMLESS) {
    it(`finds nothing in ${name}`, () => {
      assert.deepEqual(breakingLines(body), []);
    });
  }

  it("finds the keyword alone on a line, and says which line", () => {
    assert.deepEqual(breakingLines("one\ntwo\nBREAKING CHANGE"), [{ number: 3, text: "BREAKING CHANGE" }]);
  });

  it("takes a missing description as empty", () => {
    assert.deepEqual(breakingLines(undefined), []);
    assert.deepEqual(breakingLines(null), []);
  });
});

describe("readTitle", () => {
  it("reads the scope and the ! marker", () => {
    assert.deepEqual(readTitle("feat(config)!: drop the old option"), { scope: "config", breaking: true });
    assert.deepEqual(readTitle("fix!: drop the old option"), { scope: null, breaking: true });
    assert.deepEqual(readTitle("fix(pty): close the handle"), { scope: "pty", breaking: false });
    assert.deepEqual(readTitle("build(deps): Bump dotnet-sdk from 11.0.100 to 11.0.101"), { scope: "deps", breaking: false });
    assert.deepEqual(readTitle("not a commit title"), { scope: null, breaking: false });
  });
});

describe("checkDescription", () => {
  it("refuses a breaking-change line under a title without !", () => {
    // Act
    const result = checkDescription("fix(tabs): scroll the tab bar", BREAKING[0][1]);

    // Assert
    assert.equal(result.ok, false);
    assert.equal(result.lines.length, 1);
  });

  it("accepts it when the title marks the breaking change", () => {
    assert.equal(checkDescription("feat(tabs)!: scroll the tab bar", BREAKING[0][1]).ok, true);
  });

  it("accepts it for a dependency update, whose description quotes other release notes", () => {
    assert.equal(checkDescription("build(deps-dev): Bump the release-tooling group", BREAKING[0][1]).ok, true);
    assert.equal(checkDescription("fix(deps): Bump dotnet-sdk from 11.0.100 to 11.0.101", BREAKING[0][1]).ok, true);
  });

  it("refuses it under a title that isn't in the commit format", () => {
    assert.equal(checkDescription("Scroll the tab bar", BREAKING[0][1]).ok, false);
  });

  it("accepts a description without such a line", () => {
    assert.deepEqual(checkDescription("fix(tabs): scroll the tab bar", PLAIN), { ok: true, lines: [] });
  });
});

describe("the command", () => {
  it("fails with one error per line, and doesn't echo the line whole", () => {
    // Act
    const result = run("fix(tabs): scroll", `${PLAIN}\nBREAKING CHANGE: x\n::warning::made up%0Amore\n\nbreaking changes: \`y\` ::error::z\n`);

    // Assert
    assert.equal(result.status, 1);
    const errors = result.stdout.trim().split("\n");
    assert.equal(errors.length, 2);
    assert.match(errors[0], /^::error title=PR description::Line 9 /);
    assert.match(errors[1], /^::error title=PR description::Line 12 .*"breaking changes: \?y\? ::error::z"/);
  });

  it("passes for a plain description, and without one", () => {
    assert.equal(run("fix(tabs): scroll", PLAIN).status, 0);
    assert.equal(spawnSync(process.execPath, [script], { encoding: "utf8", env: { PATH: process.env.PATH, PR_TITLE: "fix: x" } }).status, 0);
  });
});

describe("the command in a workflow run", () => {
  const event = (pullRequest) => {
    const dir = mkdtempSync(path.join(tmpdir(), "pr-description-"));
    const file = path.join(dir, "event.json");
    writeFileSync(file, JSON.stringify(pullRequest === undefined ? { push: {} } : { action: "edited", pull_request: pullRequest }));
    const result = spawnSync(process.execPath, [script], { encoding: "utf8", env: { PATH: process.env.PATH, GITHUB_EVENT_PATH: file } });
    rmSync(dir, { recursive: true, force: true });
    return result;
  };

  it("reads the title and the description from the event", () => {
    assert.equal(event({ title: "fix(tabs): scroll", body: BREAKING[0][1] }).status, 1);
    assert.equal(event({ title: "fix(tabs)!: scroll", body: BREAKING[0][1] }).status, 0);
    assert.equal(event({ title: "fix(tabs): scroll", body: PLAIN }).status, 0);
  });

  it("takes a pull request without a description (null in the event)", () => {
    assert.equal(event({ title: "fix(tabs): scroll", body: null }).status, 0);
  });

  it("takes a description longer than an environment variable can be", () => {
    // Arrange
    const long = "é".repeat(65_000);

    // Act and assert
    assert.equal(event({ title: "fix(tabs): scroll", body: `${long}
BREAKING CHANGE: x
` }).status, 1);
    assert.equal(event({ title: "fix(tabs): scroll", body: long }).status, 0);
  });

  it("fails on an event that isn't a pull request's, and without any input", () => {
    assert.notEqual(event(undefined).status, 0);
    assert.notEqual(spawnSync(process.execPath, [script], { encoding: "utf8", env: { PATH: process.env.PATH } }).status, 0);
  });
});

describe("the check agrees with the release (release.config.mjs)", async () => {
  let analyzer;
  try {
    analyzer = await import("@semantic-release/commit-analyzer");
  } catch (error) {
    if (process.env.CI) throw error;
  }
  const skip = analyzer ? false : "the release tooling isn't installed (pnpm install)";
  const { default: config } = await import("../release.config.mjs");
  const options = config.plugins.find((p) => Array.isArray(p) && p[0] === "@semantic-release/commit-analyzer")[1];
  // A squash merge: the title, an empty line, the description.
  const release = (title, body) =>
    analyzer.analyzeCommits(options, { commits: [{ hash: "0".repeat(40), message: `${title}\n\n${body}` }], logger: { log: () => {} }, cwd: process.cwd() });

  for (const [name, body] of BREAKING) {
    it(`a fix with ${name} would be a major release, and the check refuses it`, { skip }, async () => {
      assert.equal(await release("fix(tabs): scroll the tab bar", body), "major");
      assert.equal(checkDescription("fix(tabs): scroll the tab bar", body).ok, false);
    });
  }

  for (const [name, body] of HARMLESS) {
    it(`a fix with ${name} stays a patch, and the check accepts it`, { skip }, async () => {
      assert.equal(await release("fix(tabs): scroll the tab bar", body), "patch");
      assert.equal(checkDescription("fix(tabs): scroll the tab bar", body).ok, true);
    });
  }

  it("a dependency update the check lets through never becomes a major release", { skip }, async () => {
    assert.equal(await release("fix(deps): Bump dotnet-sdk from 11.0.100 to 11.0.101", BREAKING[0][1]), "patch");
    assert.equal(await release("build(deps): Bump the tunit group with 1 update", BREAKING[0][1]), null);
  });
});
