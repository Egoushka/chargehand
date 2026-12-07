#!/bin/sh
# Fails if scripts/demo.sh --dry calls a model or build, omits a step, or accepts missing arguments.
set -eu
here=$(cd "$(dirname "$0")/../.." && pwd)
d=$(mktemp -d); trap 'rm -rf "$d"' EXIT
mkdir "$d/bin"
for c in claude dotnet openssl; do printf '#!/bin/sh\necho called >> "%s/calls"\n' "$d" > "$d/bin/$c"; chmod +x "$d/bin/$c"; done
out=$(PATH="$d/bin:$PATH" bash "$here/scripts/demo.sh" --dry /tmp/repo abc1234 "Where?")
[ ! -e "$d/calls" ] || { echo "--dry must not run claude, dotnet or openssl"; exit 1; }
for s in "1. A plain answer" "2. The same question" "3. Verify" "chargehand verify result.json"; do
  printf '%s' "$out" | grep -q "$s" || { echo "missing: $s"; exit 1; }
done
bash "$here/scripts/demo.sh" --dry >/dev/null 2>&1 && { echo "missing arguments must fail"; exit 1; }
echo ok
