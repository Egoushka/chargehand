#!/usr/bin/env bash
# Text demo (public-benchmark spec, decision 12): one question on a repository checkout, a plain agent answer, the same
# question through chargehand with the support check on, then `chargehand verify` on the signed result. It calls a real model
# (a signed-in `claude`), so it runs by hand; `--dry` prints each command and calls nothing. The signing key is made in a temp
# directory and removed when the script exits.
# env: DEMO_MODEL (claude model alias for step 1), DEMO_PRESET (chargehand preset, default "default")
# usage: scripts/demo.sh [--dry] <checkout-dir> <commit> ["question"]
set -euo pipefail
dry=0
if [ "${1:-}" = "--dry" ]; then dry=1; shift; fi
[ $# -ge 2 ] || { echo "usage: scripts/demo.sh [--dry] <checkout-dir> <commit> [\"question\"]" >&2; exit 2; }
repo=$1 commit=$2
question=${3:-Where is the default timeout set, and what does it apply to? Cite path:line for each statement.}
here=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d "${TMPDIR:-/tmp}/chargehand-demo.XXXXXX")
trap 'rm -rf "$work"' EXIT
cli=(dotnet "$here/src/Chargehand.Cli/bin/Debug/net10.0/Chargehand.Cli.dll")

show() { printf '\n$ %s\n' "$*"; }
step() { printf '\n== %s ==\n' "$1"; }
run() { show "$*"; [ "$dry" -eq 1 ] || "$@"; }

step "1. A plain answer: one read-only agent, no chargehand"
run claude -p ${DEMO_MODEL:+--model "$DEMO_MODEL"} --allowedTools "Read,Grep,Glob" --add-dir "$repo" -- "$question"

step "2. The same question through chargehand (default preset, support check on, result signed)"
if [ "$dry" -eq 0 ]; then
  dotnet build "$here/src/Chargehand.Cli" -v q -nologo >/dev/null
  openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -out "$work/key.pem"
  openssl pkey -in "$work/key.pem" -pubout -out "$work/key.pub.pem"
else
  show "openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -out key.pem   # temp dir, removed on exit"
fi
printf '{"contract_version":"request/v1","text":%s,"context":{"interactive":false,"preset":%s,"repository":{"path":%s,"commit":%s}}}\n' \
  "$(printf '%s' "$question" | python3 -c 'import json,sys;print(json.dumps(sys.stdin.read()))')" \
  "$(printf '%s' "${DEMO_PRESET:-default}" | python3 -c 'import json,sys;print(json.dumps(sys.stdin.read()))')" \
  "$(printf '%s' "$repo" | python3 -c 'import json,sys;print(json.dumps(sys.stdin.read()))')" \
  "$(printf '%s' "$commit" | python3 -c 'import json,sys;print(json.dumps(sys.stdin.read()))')" > "$work/request.json"
show "CHARGEHAND_SIGNING_KEY_FILE=key.pem chargehand run < request.json > result.json"
if [ "$dry" -eq 0 ]; then
  CHARGEHAND_RUNTIME=${CHARGEHAND_RUNTIME:-claude_code} CHARGEHAND_SIGNING_KEY_FILE="$work/key.pem" \
    "${cli[@]}" run < "$work/request.json" > "$work/result.json" || true
  python3 - "$work/result.json" <<'PY'
import json, sys
r = json.load(open(sys.argv[1]))
print("claims kept:", len(r.get("claims", [])))
print("moved to open_questions:", len(r.get("open_questions", [])))
for q in r.get("open_questions", []):
    print(" -", q if isinstance(q, str) else json.dumps(q)[:200])
PY
fi

step "3. Verify the signed result offline"
show "chargehand verify result.json --public-key key.pub.pem"
if [ "$dry" -eq 0 ]; then
  "${cli[@]}" verify "$work/result.json" --public-key "$work/key.pub.pem"; echo "exit $?"
fi
