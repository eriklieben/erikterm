#!/usr/bin/env python3
"""Lists SonarQube Cloud's C# issues on the lines a branch changed, before it is merged.

`dotnet build -p:Quality=true` runs SonarAnalyzer.CSharp (the Sonar way rules) and reports its S-rules as warnings.
The code on main has issues of its own that the quality gate doesn't count (they are older than the new-code period),
so the build doesn't fail on them. This script keeps the S-warnings on lines added or changed since the branch left
the base (`git diff -U0` against the merge base, uncommitted changes and new untracked files included) and exits 1
when there is any: those are the ones SonarQube Cloud reports as new issues after the merge.

    dotnet build src/ErikTerm.App -p:Quality=true --no-incremental | tee quality.log
    scripts/check-sonar-new.py quality.log [origin/main]
"""
import os
import re
import subprocess
import sys

WARNING = re.compile(r"^\s*(.+?\.cs)\((\d+),\d+\): warning (S\d+): (.*?)(?: \[[^\]]*\])?\s*$")
HUNK = re.compile(r"^@@ -\S+ \+(\d+)(?:,(\d+))? @@")


def git(*args):
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True).stdout


def changed_lines(base):
    """{"path/from/root.cs": {line numbers}} added or changed since the merge base with `base`."""
    merge_base = git("merge-base", base, "HEAD").strip()
    changed = {}
    path = None
    for line in git("diff", "-U0", "--no-color", "--no-ext-diff", merge_base, "--", "*.cs").splitlines():
        if line.startswith("+++ "):
            path = None if line == "+++ /dev/null" else line[len("+++ b/"):]
        elif path and (hunk := HUNK.match(line)):
            start, count = int(hunk[1]), int(hunk[2] or 1)
            changed.setdefault(path, set()).update(range(start, start + count))
    for path in git("ls-files", "--others", "--exclude-standard", "--", "*.cs").splitlines():
        with open(path, errors="replace") as text:
            changed[path] = set(range(1, sum(1 for _ in text) + 1))
    return changed


def warnings(log, root):
    """(path from the root, line, rule, message), each once (the build reports some twice)."""
    found = set()
    with open(log, errors="replace") as lines:
        for line in lines:
            match = WARNING.match(line)
            if match:
                path = os.path.relpath(match[1].replace("\\", "/"), root).replace("\\", "/")
                found.add((path, int(match[2]), match[3], match[4]))
    return sorted(found)


def main():
    if len(sys.argv) not in (2, 3):
        print(__doc__)
        return 2
    log = sys.argv[1]
    base = sys.argv[2] if len(sys.argv) == 3 else "origin/main"
    root = git("rev-parse", "--show-toplevel").strip()
    os.chdir(root)
    found = warnings(log, root)
    if "quality analyzers: on" not in open(log, errors="replace").read():  # Directory.Build.props
        print(f"the analyzers didn't run in {log}: was it built with -p:Quality=true --no-incremental, and not -v q?")
        return 2
    changed = changed_lines(base)
    new = [w for w in found if w[1] in changed.get(w[0], ())]
    for path, line, rule, message in new:
        print(f"{path}:{line}: {rule}: {message} (https://rules.sonarsource.com/csharp/RSPEC-{rule[1:]})")
    print(f"{len(new)} Sonar issues on lines changed since {base}; {len(found) - len(new)} elsewhere (not counted)")
    return 1 if new else 0


if __name__ == "__main__":
    sys.exit(main())
