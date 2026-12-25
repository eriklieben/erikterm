// The description of a pull request, checked next to its title (.github/workflows/commit-messages.yml).
//
// A squash merge takes the title as the commit's first line and the description as its body, and the release reads
// both (release.config.mjs): a line in the body that starts with BREAKING CHANGE makes the next release a major version
// and puts that line into the release notes. The title is reviewed as the changelog entry; the description usually
// isn't read that way, and its author can change it at any time. So such a line is only accepted when the title says
// the same with the `!` marker (`feat(config)!: ...`). Dependency updates (the scopes deps and deps-dev) are left
// alone: their descriptions quote other projects' release notes, and the release ignores such lines for them
// (eng/dependency-commits.mjs).
//
//   node eng/pr-description.mjs                                           in a pull request's workflow run
//   PR_TITLE="fix(pty): ..." PR_BODY="..." node eng/pr-description.mjs    by hand
//
// In a workflow run the title and the description come from the event's own file (GITHUB_EVENT_PATH), not through the
// environment: a description may be longer than one environment variable can hold.
// Exit code 1, with a GitHub Actions error per line, when the description would decide the version. No dependencies.
// Tests: node --test eng/pr-description.test.mjs
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import config from "../release.config.mjs";
import { DEPENDENCY_SCOPES } from "./dependency-commits.mjs";

// The patterns the release itself parses commits with, so this check and the release can't drift apart.
const { parserOpts } = config.plugins.find((plugin) => Array.isArray(plugin) && plugin[0] === "@semantic-release/commit-analyzer")[1];

// As the commit parser reads a note (conventional-commits-parser: any case, after blanks, `|` or `*`), and also when
// the keyword is all there is on the line.
const NOTE = new RegExp(String.raw`^[\s|*]*(${parserOpts.noteKeywords.join("|")})([:\s]|$)`, "i");

/** The lines of `body` the release would read as a breaking-change note: `[{ number, text }]`, numbers from 1. */
export function breakingLines(body) {
  return (body ?? "")
    .split(/\r\n|\r|\n/)
    .map((text, index) => ({ number: index + 1, text }))
    .filter(({ text }) => NOTE.test(text));
}

/** What the title says: its scope, and whether it marks a breaking change with `!`. */
export function readTitle(title) {
  const header = parserOpts.headerPattern.exec(title ?? "");
  return { scope: header?.[2] ?? null, breaking: parserOpts.breakingHeaderPattern.test(title ?? "") };
}

/** `{ ok, lines }`: not ok when the description has breaking-change lines the title doesn't announce. */
export function checkDescription(title, body) {
  const { scope, breaking } = readTitle(title);
  if (breaking || DEPENDENCY_SCOPES.includes(scope)) return { ok: true, lines: [] };
  const lines = breakingLines(body);
  return { ok: lines.length === 0, lines };
}

/** The title and description to check: PR_TITLE and PR_BODY when given, else the pull request of the event file. */
function pullRequest(env) {
  if (env.PR_TITLE !== undefined) return { title: env.PR_TITLE, body: env.PR_BODY };
  if (!env.GITHUB_EVENT_PATH) throw new Error("set PR_TITLE and PR_BODY, or run in a pull request's workflow run (GITHUB_EVENT_PATH)");
  const { pull_request: pr } = JSON.parse(readFileSync(env.GITHUB_EVENT_PATH, "utf8"));
  if (!pr) throw new Error(`${env.GITHUB_EVENT_PATH} isn't a pull request's event`);
  return { title: pr.title, body: pr.body };
}

function main(env) {
  const { title, body } = pullRequest(env);
  const { ok, lines } = checkDescription(title, body);
  if (ok) {
    console.log("[pr-description] the description doesn't decide the version");
    return 0;
  }
  for (const { number, text } of lines) {
    // The text is not echoed whole: only its start, without anything a workflow command could be made of.
    const start = text.trim().slice(0, 40).replace(/[^\w .:,()-]/g, "?");
    console.log(`::error title=PR description::Line ${number} of the description starts with a breaking-change keyword ("${start}"). On a squash merge that makes the next release a major version. If the change is breaking, say so in the title with "!" (feat(config)!: ...); if not, reword that line (for example "No breaking change").`);
  }
  return 1;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) process.exit(main(process.env));
