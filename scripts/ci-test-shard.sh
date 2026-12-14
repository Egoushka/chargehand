#!/bin/sh
# Runs one shard of the tests, on a tree already built in Release (CI build job, ADR 0106).
#   ci-test-shard.sh INDEX COUNT   a slice of the test classes of tests/Chargehand.Tests (the 20 minute project)
#   ci-test-shard.sh rest          every other test project
# A class belongs to the shard its name hashes to, so a class never moves between runs and the slices need no list to keep.
set -eu
cd "$(dirname "$0")/.."
big=tests/Chargehand.Tests

if [ "${1:-}" = rest ]; then
  for proj in tests/*/*.csproj; do
    [ "$(dirname "$proj")" = "$big" ] && continue
    dotnet test "$proj" --no-build -c Release
  done
  exit 0
fi

index=${1:?index} count=${2:?count}
classes=$(dotnet test "$big" --no-build -c Release --list-tests |
  sed -n 's/^    \([A-Za-z0-9_.]*\).*/\1/p' | sed 's/\.[^.]*$//' | sort -u)
filter=""
for c in $classes; do
  h=$(printf '%s' "$c" | cksum | cut -d' ' -f1)
  [ $((h % count)) -eq "$index" ] || continue
  filter="${filter:+$filter|}FullyQualifiedName~$c."
done
[ -n "$filter" ] || { echo "shard $index/$count has no classes" >&2; exit 1; }
echo "shard $index/$count: $(echo "$filter" | tr '|' '\n' | wc -l) classes"
dotnet test "$big" --no-build -c Release --filter "$filter"
