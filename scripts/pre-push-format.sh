#!/bin/sh
# Pre-push whitespace check, run once per content: `dotnet format whitespace` costs about 2.4 CPU-seconds even for one file
# (dotnet host plus Roslyn start), so a push whose files and .editorconfig hash to a tree that already passed is not
# checked again. Usage: scripts/pre-push-format.sh FILE... ; FORMAT_CMD overrides the checker (tests use a stub).
set -eu
[ "$#" -gt 0 ] || exit 0
cd "$(git rev-parse --show-toplevel)"
stamps="$(git rev-parse --git-common-dir)/format-ok"
key=$( { git hash-object .editorconfig; for f in "$@"; do printf '%s ' "$f"; git hash-object "$f"; done; } | git hash-object --stdin)
if [ -e "$stamps/$key" ]; then
  echo "dotnet-format: skipped, these files already passed unchanged"
  exit 0
fi
${FORMAT_CMD:-dotnet format whitespace --folder --verify-no-changes --include} "$@"
mkdir -p "$stamps"
: > "$stamps/$key"
