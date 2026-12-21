#!/usr/bin/env python3
"""price-guard stays linear on a large JSONL with no blank lines (it must not rescan the whole file for every model word)."""
import json
import os
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
GUARD = os.path.join(ROOT, "scripts", "price-guard.py")


def main():
    with tempfile.TemporaryDirectory() as d:
        subprocess.run(["git", "init", "-q", d], check=True)
        with open(os.path.join(d, "table.py"), "w", encoding="utf-8") as f:
            f.write('prices = {\n  "sonnet": {"input": 3, "output": 15, "cache_read": 0.3}\n}\n')
        with open(os.path.join(d, "ledger.jsonl"), "w", encoding="utf-8") as f:
            for i in range(1500):
                f.write(json.dumps({"model": "sonnet", "item": i, "note": "baseline:sonnet"}) + "\n")
        subprocess.run(["git", "-C", d, "add", "."], check=True)
        r = subprocess.run([sys.executable, GUARD, d], capture_output=True, text=True, timeout=10)
    assert r.returncode == 1, (r.returncode, r.stdout, r.stderr)
    assert "table.py:2" in r.stdout, r.stdout
    assert "ledger.jsonl" not in r.stdout, r.stdout
    print("ok")


if __name__ == "__main__":
    main()
