#!/bin/sh
# Usage: sync-version.sh. Writes the Directory.Build.props version (the one `ws release` writes) into the places that
# repeat it: the plugin manifest, the Chargehand@<version> argument in plugins/chargehand/.mcp.json, and the image tags in
# deploy/compose/compose.yaml and deploy/compose/.env.example. Run it on the release branch after `ws release chargehand --yes`.
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
[ -n "$version" ] || { echo "sync-version: no <Version> in Directory.Build.props" >&2; exit 1; }
edit() { # file, grep pattern, sed expression
  grep -q "$2" "$root/$1" || { echo "sync-version: no $2 in $1" >&2; exit 1; }
  tmp=$(mktemp)
  sed "$3" "$root/$1" > "$tmp"
  cat "$tmp" > "$root/$1"
  rm -f "$tmp"
}
edit plugins/chargehand/.mcp.json '"Chargehand@[^"]*"' "s/\"Chargehand@[^\"]*\"/\"Chargehand@$version\"/"
edit plugins/chargehand/.claude-plugin/plugin.json '"version"' "s/\"version\": *\"[^\"]*\"/\"version\": \"$version\"/"
edit deploy/compose/compose.yaml 'ghcr.io/egoushka/chargehand:' "s|\(ghcr.io/egoushka/chargehand:\)[0-9][0-9A-Za-z.+-]*|\1$version|"
edit deploy/compose/.env.example 'ghcr.io/egoushka/chargehand:' "s|\(ghcr.io/egoushka/chargehand:\)[0-9][0-9A-Za-z.+-]*|\1$version|"
