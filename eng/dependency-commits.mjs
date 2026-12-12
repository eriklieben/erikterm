// Dependency updates in the release: commits with the scope deps or deps-dev (Dependabot's, or by hand) never carry a
// breaking change and never add notes. Used by release.config.mjs. No dependencies.
//
// Dependabot's squash-merge body quotes the dependency's own release notes and commits. A line in it that starts with
// "BREAKING CHANGE" (commitlint 21.3.0's "add header-breaking-change to reject BREAKING CHANGE in the header", wrapped
// onto a line of its own) is a note to the commit parser: the commit analyzer then asked for a major release, and the
// notes generator put "⚠ BREAKING CHANGES · deps-dev: in the header (<a" into the 1.2.0 and 1.6.0 notes. So:
// - the analyzer gets releaseRules for these scopes that never return "major": fix -> patch, feat -> minor, anything
//   else -> no release, the same as without the rules but without the breaking-change rule;
// - the notes generator drops their notes before the preset's transform sees the commit, so a hidden type
//   (build(deps-dev), ci(deps)) stays hidden and a fix(deps) is listed under Dependencies without a note.
// A dependency update that really breaks something for users: write it with another scope (the area it breaks).
//
// Tests: node --test eng/dependency-commits.test.mjs

/** The scopes of dependency updates (docs/development/README.md, "Commit messages and releases"). */
export const DEPENDENCY_SCOPES = ["deps", "deps-dev"];

/** True for a parsed commit (conventional-commits-parser) with a dependency scope. */
export const isDependencyCommit = (commit) => DEPENDENCY_SCOPES.includes(commit?.scope);

// @semantic-release/commit-analyzer: custom rules first; only when none matches a commit (undefined) are the default
// rules, with { breaking: true, release: "major" }, used. Every rule that matches is applied in order and a higher
// release wins, with `false` (no release) below every release type, so the catch-all `false` comes first and a fix or
// feat rule after it raises it. Scopes are matched with micromatch: these are plain names, no globs.
/** releaseRules for @semantic-release/commit-analyzer: dependency commits release by their type only, never "major". */
export const dependencyReleaseRules = DEPENDENCY_SCOPES.flatMap((scope) => [
  { scope, release: false },
  { scope, type: "feat", release: "minor" },
  { scope, type: "fix", release: "patch" },
  { scope, type: "perf", release: "patch" },
]);

/**
 * Wraps a conventional-changelog-writer transform (the preset's): a dependency commit reaches it without notes. The
 * commit the writer hands over is read-only, so the inner transform gets a copy.
 */
export const withoutDependencyNotes = (transform) => (commit, context) =>
  transform(isDependencyCommit(commit) ? { ...commit, notes: [] } : commit, context);
