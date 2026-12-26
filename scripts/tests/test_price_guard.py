#!/usr/bin/env python3
"""The price guard check.sh runs is wired: a planted price table fails it. The guard's own tests are in Egoushka/ci."""
import os
import subprocess
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CI_PART = os.path.join(ROOT, "scripts", "ci-part")


def main():
    with tempfile.TemporaryDirectory() as d:
        subprocess.run(["git", "init", "-q", d], check=True)
        with open(os.path.join(d, "table.py"), "w", encoding="utf-8") as f:
            f.write('prices = {\n  "sonnet": {"input": 3, "output": 15, "cache_read": 0.3}\n}\n')
        subprocess.run(["git", "-C", d, "add", "."], check=True)
        r = subprocess.run([CI_PART, "price-guard", d], capture_output=True, text=True)
    assert r.returncode == 1, (r.returncode, r.stdout, r.stderr)
    assert "table.py:2" in r.stdout, r.stdout
    print("ok")


if __name__ == "__main__":
    main()
