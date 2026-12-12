// Tests of eng/dependency-commits.mjs and of what release.config.mjs does with it:
//   node --test eng/dependency-commits.test.mjs
// The second part runs the real commit analyzer and release-notes generator with release.config.mjs, so it needs the
// release tooling (pnpm install): skipped without it locally, a failure without it in CI.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { describe, it } from "node:test";
import { isDependencyCommit, withoutDependencyNotes } from "./dependency-commits.mjs";

// The squash-merge message of a real Dependabot pull request (#62, released in 1.6.0): its body quotes commitlint's
// release notes, with a line starting with "BREAKING CHANGE in the header (<a".
const DEPENDABOT_62 = readFileSync(new URL("testdata/dependabot-release-tooling-62.txt", import.meta.url), "utf8");
const FIX_DEPS = DEPENDABOT_62.replace(/^build\(deps-dev\): Bump the release-tooling group/, "fix(deps): Bump the release-tooling group");

describe("isDependencyCommit", () => {
  it("is true for the scopes deps and deps-dev only", () => {
    // Act
    const results = ["deps", "deps-dev", "depsx", "render", null, undefined].map((scope) => isDependencyCommit({ scope }));

    // Assert
    assert.deepEqual(results, [true, true, false, false, false, false]);
  });
});

describe("withoutDependencyNotes", () => {
  const note = { title: "BREAKING CHANGE", text: "in the header (<a" };
  const seen = [];
  const transform = withoutDependencyNotes((commit, context) => {
    seen.push({ commit, context });
    return { notes: commit.notes };
  });

  it("hands a dependency commit to the transform without notes, leaving the original alone", () => {
    // Arrange
    const commit = Object.freeze({ type: "build", scope: "deps-dev", notes: Object.freeze([note]) });

    // Act
    const patch = transform(commit, "context");

    // Assert
    assert.deepEqual(patch.notes, []);
    assert.equal(seen.at(-1).context, "context");
    assert.deepEqual(commit.notes, [note]);
  });

  it("hands any other commit over as it is", () => {
    // Arrange
    const commit = { type: "feat", scope: "config", notes: [note] };

    // Act
    const patch = transform(commit, "context");

    // Assert
    assert.equal(seen.at(-1).commit, commit);
    assert.deepEqual(patch.notes, [note]);
  });
});

/** The real plugins with release.config.mjs's options, or null when the release tooling isn't installed. */
async function releasePlugins() {
  let analyzer, notes;
  try {
    analyzer = await import("@semantic-release/commit-analyzer");
    notes = await import("@semantic-release/release-notes-generator");
  } catch (error) {
    if (process.env.CI) throw error;
    return null;
  }
  const { default: config } = await import("../release.config.mjs");
  const options = (name) => config.plugins.find((p) => Array.isArray(p) && p[0] === name)[1];
  const logger = { log: () => {} };
  const commits = (...messages) => messages.map((message, i) => ({ hash: `${i}`.padStart(40, "0"), message }));
  return {
    analyze: (...messages) =>
      analyzer.analyzeCommits(options("@semantic-release/commit-analyzer"), { commits: commits(...messages), logger, cwd: process.cwd() }),
    notes: (...messages) =>
      notes.generateNotes(options("@semantic-release/release-notes-generator"), {
        commits: commits(...messages),
        logger,
        cwd: process.cwd(),
        lastRelease: { gitTag: "v1.5.0", version: "1.5.0" },
        nextRelease: { gitTag: "v1.6.0", version: "1.6.0" },
        options: { repositoryUrl: "https://github.com/eriklieben/erikterm.git" },
      }),
  };
}

describe("release.config.mjs with a Dependabot commit", async () => {
  const plugins = await releasePlugins();
  const skip = plugins ? false : "the release tooling isn't installed (pnpm install)";

  it("releases nothing for build(deps-dev), whatever its body says", { skip }, async () => {
    // Act
    const type = await plugins.analyze(DEPENDABOT_62);

    // Assert
    assert.equal(type, null);
  });

  it("releases a patch, not a major, for fix(deps) with the same body", { skip }, async () => {
    // Act
    const type = await plugins.analyze(FIX_DEPS);

    // Assert
    assert.equal(type, "patch");
  });

  it("still releases a major for a breaking change in another scope", { skip }, async () => {
    // Act
    const type = await plugins.analyze(
      DEPENDABOT_62,
      "feat(config)!: rename tab_bar to tabs\n\nBREAKING CHANGE: the tab_bar setting is now tabs; rename it in erikterm.toml.",
    );

    // Assert
    assert.equal(type, "major");
  });

  it("leaves the body out of the notes: no breaking change, build(deps-dev) hidden, fix(deps) under Dependencies", { skip }, async () => {
    // Act
    const text = await plugins.notes(DEPENDABOT_62, FIX_DEPS, "feat(tabs): reopen a closed tab");

    // Assert
    assert.doesNotMatch(text, /BREAKING/);
    assert.doesNotMatch(text, /in the header/);
    assert.doesNotMatch(text, /deps-dev/);
    assert.match(text, /### Features\n\n\* \*\*tabs:\*\* reopen a closed tab/);
    assert.match(text, /### Dependencies\n\n\* \*\*deps:\*\* Bump the release-tooling group with 2 updates/);
  });

  it("keeps the breaking-change note of another scope", { skip }, async () => {
    // Act
    const text = await plugins.notes("feat(config)!: rename tab_bar to tabs\n\nBREAKING CHANGE: the tab_bar setting is now tabs.");

    // Assert
    assert.match(text, /### ⚠ BREAKING CHANGES\n\n\* \*\*config:\*\* the tab_bar setting is now tabs\./);
  });
});
