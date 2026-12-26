#!/usr/bin/env python3
"""Fails when a test makes a git repository by itself instead of through tests/GitTemplate.cs.

`git init` plus its first commits, repeated per case, was most of the processes a full test run started. GitTemplate builds each history once
and copies it: `GitTemplate.Init(path)` for an empty repository, `GitTemplate.Copy(key, path, build)` for a history.

scripts/test-git-init.allow names the files that still do it themselves, with how often. The list only shrinks: a count above it fails, a count
below it fails until the line is lowered or removed, and a line higher than on origin/main fails.
Pass a repo root (default: cwd).
"""
import re
import subprocess
import sys

HELPER = "tests/GitTemplate.cs"
ALLOW = "scripts/test-git-init.allow"
# `"init"` as a git argument (not a commit message or a JSON value), or `git ... init` written out in a shell string.
INIT = re.compile(r"""(?<!"-m", )(?<!"-qm", )(?<![:])(?<!": )"init(?:"\s*(?:[,)\]}]|$)|\s+-)|\bgit(?:\s+-[cC]\s+\S+)*\s+init\b""")
COMMENT = re.compile(r"^\s*//")


def count(text):
    return sum(len(INIT.findall(line)) for line in text.split("\n") if not COMMENT.match(line))


def parse(text):
    rows = (line.split() for line in text.split("\n") if line.strip() and not line.startswith("#"))
    return {path: int(number) for number, path in rows}


def git(root, *args):
    return subprocess.run(["git", "-C", root, *args], capture_output=True, text=True)


def scan(root):
    listed = git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "tests")
    listed.check_returncode()
    found = {}
    for path in filter(None, listed.stdout.split("\0")):
        if not path.endswith(".cs") or path == HELPER:
            continue
        try:
            with open(f"{root}/{path}", encoding="utf-8") as f:
                number = count(f.read())
        except FileNotFoundError:
            continue
        if number:
            found[path] = number
    return found


def read(path):
    try:
        with open(path, encoding="utf-8") as f:
            return f.read()
    except FileNotFoundError:
        return ""


def problems(found, allowed, before):
    out = []
    for path, number in sorted(found.items()):
        if number > allowed.get(path, 0):
            out.append(f"{path}: {number} `git init`, {allowed.get(path, 0)} allowed. Use GitTemplate.Init or GitTemplate.Copy ({HELPER}).")
    for path, number in sorted(allowed.items()):
        if found.get(path, 0) < number:
            out.append(f"{ALLOW}: {path} has {found.get(path, 0)} now; lower its line from {number}, or remove it.")
        if before is not None and number > before.get(path, 0):
            out.append(f"{ALLOW}: {path} went up from {before.get(path, 0)} to {number}. The list only shrinks.")
    return out


def main(root):
    main_list = git(root, "show", f"origin/main:{ALLOW}")
    before = parse(main_list.stdout) if main_list.returncode == 0 else None
    out = problems(scan(root), parse(read(f"{root}/{ALLOW}")), before)
    for line in out:
        print(f"test-git-guard: {line}", file=sys.stderr)
    return 1 if out else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "."))
