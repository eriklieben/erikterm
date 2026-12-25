// Tests of eng/pinned-versions.mjs, against made-up upstream answers (no network):
//   node --test eng/pinned-versions.test.mjs
import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import path from "node:path";
import { describe, it } from "node:test";
import { fileURLToPath } from "node:url";
import { PINS, PinError, checkPins, compareImage, compareRelease, compareVersions, readPin, report, stableReleases, table } from "./pinned-versions.mjs";

const root = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const readRepository = (file) => readFileSync(path.join(root, file), "utf8");
const pin = (name) => PINS.find((p) => p.name.startsWith(name));
const release = (tag_name, more = {}) => ({ tag_name, draft: false, prerelease: false, body: "", ...more });
const TERMINAL = { kind: "release", repo: "microsoft/terminal", tag: (name) => /^v([0-9.]+)$/.exec(name)?.[1] ?? null };
const NOW = Date.parse("2026-12-25T12:00:00Z");

describe("compareVersions", () => {
  it("compares number by number, not as text", () => {
    assert.ok(compareVersions("1.25.3551.0", "1.25.2733.0") > 0);
    assert.ok(compareVersions("6.7.10", "6.7.9") > 0);
    assert.ok(compareVersions("2.304", "2.242") > 0);
    assert.ok(compareVersions("6.7", "6.7.1") < 0);
    assert.equal(compareVersions("7.1", "7.1.0"), 0);
  });
});

describe("the pins in the repository", () => {
  for (const p of PINS) {
    it(`finds every pin in the repository: ${p.name}`, () => {
      // Act
      const pinned = readPin(p, readRepository);

      // Assert
      assert.match(pinned.value, /^[0-9a-f:.sh]+$/);
      if (p.upstream.kind === "image") assert.match(pinned.date, /^\d{4}-\d{2}-\d{2}$/);
    });
  }

  it("keeps Inno Setup on the 6 line", () => {
    assert.equal(pin("Inno Setup").upstream.hold, "6.");
  });

  it("reads Inno Setup's tag names as versions, and nothing else", () => {
    const { tag } = pin("Inno Setup").upstream;
    assert.equal(tag("is-6_7_4"), "6.7.4");
    assert.equal(tag("is-7_2_0_0"), "7.2.0.0");
    assert.equal(tag("is-7_1_0-beta"), null);
    assert.equal(tag("v6.7.4"), null);
  });
});

describe("readPin", () => {
  const two = {
    name: "font",
    where: [
      { file: "a.yml", pattern: /font-v([0-9.]+)\.zip/ },
      { file: "b.yml", pattern: /font-v([0-9.]+)\.zip/ },
    ],
  };

  it("reads one value from several places", () => {
    assert.deepEqual(readPin(two, () => "curl font-v2.304.zip"), { value: "2.304", date: undefined });
  });

  it("fails when the places disagree", () => {
    const read = (file) => (file === "a.yml" ? "font-v2.304.zip" : "font-v2.305.zip");
    assert.throws(() => readPin(two, read), (error) => error instanceof PinError && /a\.yml has 2\.304 and b\.yml has 2\.305/.test(error.message));
  });

  it("fails when the pattern no longer matches", () => {
    assert.throws(() => readPin(two, () => "the step was rewritten"), /no pin in a\.yml/);
  });

  it("fails when an image pin has no date next to it", () => {
    const image = { name: "image", where: [{ file: "a.yml", pattern: /@(sha256:[0-9a-f]{64})/, dated: /digest of (\d{4}-\d{2}-\d{2})/ }] };
    assert.throws(() => readPin(image, () => `container: arch@sha256:${"a".repeat(64)}`), /no date next to the pin/);
  });
});

describe("stableReleases", () => {
  it("leaves out drafts, prereleases and tags of something else, newest version first", () => {
    // Arrange
    const releases = [
      release("v1.26.3552.0", { prerelease: true }),
      release("v1.24.9999.0"),
      release("v1.25.3551.0"),
      release("v1.27.1.0", { draft: true }),
      release("nightly"),
      release("v1.25.3521.0"),
    ];

    // Act
    const versions = stableReleases(TERMINAL, releases).map((r) => r.version);

    // Assert
    assert.deepEqual(versions, ["1.25.3551.0", "1.25.3521.0", "1.24.9999.0"]);
  });

  it("makes the link itself from the tag name", () => {
    const [found] = stableReleases(TERMINAL, [release("v1.25.3551.0", { html_url: "https://example.invalid/elsewhere" })]);
    assert.equal(found.url, "https://github.com/microsoft/terminal/releases/tag/v1.25.3551.0");
  });
});

describe("compareRelease", () => {
  const releases = [
    release("v1.26.3552.0", { prerelease: true }),
    release("v1.25.3551.0"),
    release("v1.25.3521.0", { body: "A number of Sixel- and VT-related security bug fixes" }),
    release("v1.25.2733.0"),
  ];

  it("is current at the newest stable release, whatever the prereleases are", () => {
    assert.deepEqual(compareRelease("1.25.3551.0", TERMINAL, releases), {
      state: "current",
      newest: "1.25.3551.0",
      url: "https://github.com/microsoft/terminal/releases/tag/v1.25.3551.0",
      note: "",
    });
  });

  it("is behind an older pin, and says when a release in between mentions security", () => {
    // Act
    const result = compareRelease("1.25.2733.0", TERMINAL, releases);

    // Assert
    assert.equal(result.state, "behind");
    assert.equal(result.newest, "1.25.3551.0");
    assert.equal(result.note, "a newer release mentions security");
  });

  it("doesn't count the security note of a release the pin already has", () => {
    assert.equal(compareRelease("1.25.3521.0", TERMINAL, releases).note, "");
  });

  it("is current for a pin ahead of the stable releases", () => {
    assert.equal(compareRelease("1.26.3552.0", TERMINAL, releases).state, "current");
  });

  it("names the newest release of the pin's own line when a newer line exists", () => {
    // Arrange
    const inno = { ...pin("Inno Setup").upstream, hold: undefined };
    const all = [release("is-7_2_0_0", { prerelease: true }), release("is-7_1_1"), release("is-6_7_4"), release("is-6_7_3"), release("is-7_0_0")];

    // Act
    const result = compareRelease("6.7.1", inno, all);

    // Assert
    assert.equal(result.state, "behind");
    assert.equal(result.newest, "7.1.1");
    assert.equal(result.note, "newest 6.7.x: 6.7.4");
  });

  it("stays within a held line, and only mentions the newer one", () => {
    // Arrange
    const held = { ...pin("Inno Setup").upstream, hold: "6." };
    const all = [release("is-7_1_1"), release("is-6_7_4"), release("is-6_7_3")];

    // Act
    const behind = compareRelease("6.7.1", held, all);
    const current = compareRelease("6.7.4", held, all);

    // Assert
    assert.deepEqual([behind.state, behind.newest], ["behind", "6.7.4"]);
    assert.deepEqual([current.state, current.note], ["current", "held at 6.x, newest overall: 7.1.1"]);
  });

  it("fails without any stable release", () => {
    assert.throws(() => compareRelease("1.0", TERMINAL, [release("v2.0", { prerelease: true })]), PinError);
  });
});

describe("compareImage", () => {
  const upstream = { kind: "image", repository: "library/archlinux", tag: "base-devel", maxAgeDays: 90 };
  const pinned = `sha256:${"a".repeat(64)}`;
  const moved = `sha256:${"b".repeat(64)}`;

  it("is current while the tag still has the pinned digest", () => {
    assert.equal(compareImage({ value: pinned, date: "2026-01-01" }, upstream, pinned, NOW).state, "current");
  });

  it("is current when the tag moved but the pin is young", () => {
    const result = compareImage({ value: pinned, date: "2026-11-10" }, upstream, moved, NOW);
    assert.equal(result.state, "current");
    assert.match(result.note, /pinned 45 days ago/);
  });

  it("is behind when the tag moved and the pin is older than the limit", () => {
    assert.equal(compareImage({ value: pinned, date: "2026-09-25" }, upstream, moved, NOW).state, "behind");
    assert.equal(compareImage({ value: pinned, date: "2026-09-26" }, upstream, moved, NOW).state, "current");
  });
});

/** A fake of the three upstream kinds; `answers` maps a URL's start to a body, a status or an Error. */
function fakeFetch(answers, seen = []) {
  return async (url, options) => {
    seen.push({ url, headers: options?.headers ?? {} });
    const key = Object.keys(answers).find((start) => url.startsWith(start));
    const answer = key ? answers[key] : 404;
    if (answer instanceof Error) throw answer;
    if (typeof answer === "number") return { ok: false, status: answer };
    return { ok: true, status: 200, json: async () => answer, arrayBuffer: async () => Buffer.from(answer) };
  };
}

describe("checkPins", () => {
  const driver = "int main() {}\n";
  const files = {
    "win.ps1": "    $conptyTag = 'v1.25.3521.0'\n",
    "driver.sh": `sha256=${createHash("sha256").update(driver).digest("hex")}\n`,
    "ci.yml": `    # the image index digest of 2026-11-10\n    container: archlinux:base-devel@sha256:${"a".repeat(64)}\n`,
  };
  const pins = [
    { name: "console host", ships: true, where: [{ file: "win.ps1", pattern: /\$conptyTag = 'v([0-9.]+)'/ }], upstream: TERMINAL, update: "three values" },
    { name: "driver", ships: false, where: [{ file: "driver.sh", pattern: /^sha256=([0-9a-f]{64})$/m }], upstream: { kind: "file", repo: "o/driver", file: "driver.cc" }, update: "two values" },
    {
      name: "image",
      ships: false,
      where: [{ file: "ci.yml", pattern: /@(sha256:[0-9a-f]{64})/, dated: /digest of (\d{4}-\d{2}-\d{2})/ }],
      upstream: { kind: "image", repository: "library/archlinux", tag: "base-devel", maxAgeDays: 90 },
      update: "digest and date",
    },
  ];
  const answers = {
    "https://api.github.com/repos/microsoft/terminal/releases": [release("v1.25.3551.0"), release("v1.25.3521.0")],
    "https://api.github.com/repos/o/driver/contents/driver.cc": driver,
    "https://hub.docker.com/v2/repositories/library/archlinux/tags/base-devel": { digest: `sha256:${"b".repeat(64)}` },
  };
  const read = (file) => files[file];

  it("says per pin whether it is behind", async () => {
    // Act
    const rows = await checkPins({ pins, read, fetch: fakeFetch(answers), now: NOW });

    // Assert
    assert.deepEqual(rows.map((row) => [row.name, row.state]), [["console host", "behind"], ["driver", "current"], ["image", "current"]]);
    assert.equal(rows[0].pinned, "1.25.3521.0");
    assert.equal(rows[0].newest, "1.25.3551.0");
  });

  it("reports a changed upstream file as behind", async () => {
    const rows = await checkPins({ pins, read, fetch: fakeFetch({ ...answers, "https://api.github.com/repos/o/driver/contents/driver.cc": "int main() { return 1; }\n" }), now: NOW });
    assert.equal(rows[1].state, "behind");
  });

  it("sends the token to the GitHub API only", async () => {
    // Arrange
    const seen = [];

    // Act
    await checkPins({ pins, read, fetch: fakeFetch(answers, seen), token: "t0ken", now: NOW });

    // Assert
    const withToken = seen.filter((request) => request.headers.Authorization).map((request) => new URL(request.url).host);
    assert.deepEqual([...new Set(withToken)], ["api.github.com"]);
    assert.equal(seen.find((request) => request.url.includes("hub.docker.com")).headers.Authorization, undefined);
  });

  it("marks one pin as not checked when its upstream fails, and still checks the others", async () => {
    // Act
    const rows = await checkPins({ pins, read, fetch: fakeFetch({ ...answers, "https://api.github.com/repos/microsoft/terminal/releases": 503 }), now: NOW });

    // Assert
    assert.deepEqual(rows.map((row) => row.state), ["error", "current", "current"]);
    assert.match(rows[0].note, /answered 503/);
  });

  it("marks a pin as not checked when the network fails or the answer is not a digest", async () => {
    const hub = "https://hub.docker.com/v2/repositories/library/archlinux/tags/base-devel";
    const down = await checkPins({ pins, read, fetch: fakeFetch({ ...answers, [hub]: new TypeError("fetch failed") }), now: NOW });
    const odd = await checkPins({ pins, read, fetch: fakeFetch({ ...answers, [hub]: { digest: "](https://example.invalid)" } }), now: NOW });
    assert.equal(down[2].state, "error");
    assert.equal(odd[2].state, "error");
  });

  it("marks a pin as not checked when it is no longer in its file", async () => {
    const rows = await checkPins({ pins, read: (file) => (file === "win.ps1" ? "rewritten" : files[file]), fetch: fakeFetch(answers), now: NOW });
    assert.equal(rows[0].state, "error");
    assert.match(rows[0].note, /no pin in win\.ps1/);
  });
});

describe("the report", () => {
  const rows = [
    { name: "console host", ships: true, files: ["win.ps1"], update: "three values", pinned: "1.25.3521.0", newest: "1.25.3551.0", url: "https://github.com/microsoft/terminal/releases/tag/v1.25.3551.0", state: "behind", note: "a newer release mentions security" },
    { name: "driver", ships: false, files: ["driver.sh"], update: "two values", pinned: "a".repeat(64), newest: "a".repeat(64), url: "", state: "current", note: "" },
  ];

  it("lists only what is behind, with where to change it", () => {
    // Act
    const text = report(rows);

    // Assert
    assert.match(text, /\| console host \(\*\*part of the downloads\*\*\) \| `1\.25\.3521\.0` \| \[`1\.25\.3551\.0`\]\(https:\/\/github\.com\/microsoft\/terminal\/releases\/tag\/v1\.25\.3551\.0\)<br>a newer release mentions security \| `win\.ps1` \| three values \|/);
    assert.doesNotMatch(text, /driver/);
  });

  it("is the same text for the same findings", () => {
    assert.equal(report(rows), report(structuredClone(rows)));
  });

  it("shortens hashes in the table", () => {
    assert.match(table(rows), /driver\s+aaaaaaaaaaaa…\s+aaaaaaaaaaaa…\s+current/);
  });
});
