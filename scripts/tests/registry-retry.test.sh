#!/bin/sh
# Tests scripts/registry-retry.sh with a stand-in command that fails a set number of times. No registry and no waiting.
set -eu
retry="$(cd "$(dirname "$0")/.." && pwd)/registry-retry.sh"
dir=$(mktemp -d)
trap 'rm -rf "$dir"' EXIT
export REGISTRY_RETRY_WAITS="0 0 0 0"

cat > "$dir/push" <<'EOF'
#!/bin/sh
# push <failures> <arg>: fails with status 7 until it has been called more than <failures> times.
echo "$2" >> "$CALLS"
[ "$(wc -l < "$CALLS")" -gt "$1" ] || { echo "unknown blob" >&2; exit 7; }
EOF
chmod +x "$dir/push"

check() { # <name> <failures> <expected status> <expected calls>
  CALLS="$dir/calls"; export CALLS; : > "$CALLS"
  status=0
  "$retry" "$dir/push" "$2" "an image:tag" 2> "$dir/err" || status=$?
  calls=$(wc -l < "$CALLS" | tr -d ' ')
  [ "$status" = "$3" ] && [ "$calls" = "$4" ] || { echo "FAIL $1: status $status, calls $calls" >&2; cat "$dir/err" >&2; exit 1; }
  [ "$(sort -u "$CALLS")" = "an image:tag" ] || { echo "FAIL $1: the argument was split" >&2; exit 1; }
  echo "ok $1"
}

check "a push that works runs once" 0 0 1
check "a push that fails twice is repeated until it works" 2 0 3
check "the fifth attempt still counts" 4 0 5
check "a push that keeps failing stops after five attempts with its own status" 99 7 5
grep -q '^::error::' "$dir/err" || { echo "FAIL: no error annotation" >&2; exit 1; }
status=0; "$retry" 2> /dev/null || status=$?
[ "$status" = 2 ] || { echo "FAIL: no command should exit 2, got $status" >&2; exit 1; }
echo "ok no command is a usage error"
