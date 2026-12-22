#!/bin/sh
# Usage: registry-retry.sh <command> [args...]. Runs a registry write (docker push, buildx imagetools create) up to five times with a growing wait, and exits with
# the last attempt's status. Docker's classic image store asks for each layer right after uploading it, and stops the whole push with "unknown blob", without a retry of its own,
# when ghcr.io does not serve the layer yet (v0.22.0, linux/arm64). A repeat sends the same digests, so it is safe after a half-finished push.
# REGISTRY_RETRY_WAITS: the seconds between attempts (default "15 30 60 120"); the tests set zeros.
set -u
[ $# -ge 1 ] || { echo "usage: $0 <command> [args...]" >&2; exit 2; }
attempt=1
for wait in ${REGISTRY_RETRY_WAITS-15 30 60 120}; do
  "$@" && exit 0
  echo "::warning::attempt $attempt of '$*' failed; retrying in ${wait}s" >&2
  sleep "$wait"
  attempt=$((attempt + 1))
done
"$@" && exit 0
status=$?
echo "::error::'$*' failed after $attempt attempts" >&2
exit "$status"
