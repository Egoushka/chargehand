#!/bin/sh
# release-notes.sh reads both heading forms: "## [V]" (Keep a Changelog) and "## vV (date)" (ws release), stops at the next
# heading of either form, and exits 1 for a version with no section.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/scripts"
cp "$here/../release-notes.sh" "$tmp/scripts/"
cat > "$tmp/CHANGELOG.md" <<'MD'
# Changelog

## v0.20.0 (2026-12-15)

### Fixes
- new form

## [0.19.64](https://example.invalid) (2026-12-14)

### Features
* old form
MD
new=$(sh "$tmp/scripts/release-notes.sh" 0.20.0)
old=$(sh "$tmp/scripts/release-notes.sh" 0.19.64)
case "$new" in *"new form"*) ;; *) echo "FAIL: ws release heading not read" >&2; exit 1;; esac
case "$new" in *"old form"*) echo "FAIL: new section ran into the old one" >&2; exit 1;; esac
case "$old" in *"old form"*) ;; *) echo "FAIL: keep-a-changelog heading not read" >&2; exit 1;; esac
if sh "$tmp/scripts/release-notes.sh" 9.9.9 2>/dev/null; then echo "FAIL: missing version passed" >&2; exit 1; fi
echo ok
