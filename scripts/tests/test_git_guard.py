#!/usr/bin/env python3
"""test-git-guard refuses a `git init` of a test's own, ignores a commit message named init, and only lets its list shrink."""
import importlib.util
import os

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SPEC = importlib.util.spec_from_file_location("guard", os.path.join(ROOT, "scripts", "test-git-guard.py"))
guard = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(guard)

REFUSED = [
    'Git(dir, "init", "-q");',
    'Git("init");',
    'Git(dir, new[] { "init" });',
    'await GitRunner.RunAsync(dir, ["init", "--quiet"], ct);',
    'RunIn(home, source, "git", "init", "-q", "-b", "main");',
    'var script = "git init -q repo";',
    'var script = "git -C /x init";',
]
ALLOWED = [
    'Git(path, "commit", "-q", "-m", "init");',
    'Git(path, "commit", "-qm", "init");',
    '{"type":"system","subtype":"init","session_id":"s"}',
    'public const string Init = """{"subtype": "init"}""";',
    '// pushed while the first was still running `git init`',
    'GitTemplate.Init(path);',
]


def main():
    for line in REFUSED:
        assert guard.count(line) == 1, ("not refused", line)
    for line in ALLOWED:
        assert guard.count(line) == 0, ("refused", line)
    assert guard.problems({"a.cs": 1}, {}, None), "a new git init passes"
    assert guard.problems({"a.cs": 2}, {"a.cs": 1}, None), "a second git init passes"
    assert guard.problems({}, {"a.cs": 1}, None), "a stale line stays on the list"
    assert guard.problems({"a.cs": 1}, {"a.cs": 1}, {}), "the list grows"
    assert not guard.problems({"a.cs": 1}, {"a.cs": 1}, {"a.cs": 2})
    assert not guard.problems({}, {}, None)
    print("ok")


if __name__ == "__main__":
    main()
