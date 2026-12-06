#!/bin/sh
# Fails if pre-push-format.sh re-runs the checker on unchanged files, skips it on changed ones, or stamps a failure.
set -eu
here=$(cd "$(dirname "$0")/../.." && pwd)
d=$(mktemp -d); trap 'rm -rf "$d"' EXIT
cd "$d"; git init -q .; : > .editorconfig; printf 'a\n' > a.cs
printf '#!/bin/sh\necho x >> "%s/calls"\n[ -z "${FAIL:-}" ]\n' "$d" > stub; chmod +x stub
export FORMAT_CMD="$d/stub"
run() { sh "$here/scripts/pre-push-format.sh" a.cs >/dev/null; }
calls() { wc -l < "$d/calls" 2>/dev/null || echo 0; }
run; [ "$(calls)" -eq 1 ] || { echo "first run must check"; exit 1; }
run; [ "$(calls)" -eq 1 ] || { echo "unchanged files must be skipped"; exit 1; }
printf 'b\n' > a.cs; run; [ "$(calls)" -eq 2 ] || { echo "changed file must be checked"; exit 1; }
printf 'c\n' > a.cs; FAIL=1 run && { echo "failure must propagate"; exit 1; }
FAIL=1 run && { echo "failed content must not be stamped"; exit 1; }
[ "$(calls)" -eq 4 ] || { echo "failed content must re-check"; exit 1; }
echo ok
