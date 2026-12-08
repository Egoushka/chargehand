#!/usr/bin/env bash
# Runs the commands of docs/guide/get-started.md the way a stranger would, in a clean container, and fails when one of them
# does not do what the page says. A command block counts when the line before its fence is `<!-- check -->` or
# `<!-- check: exit=N contains="text" -->`: the block must exit with N (default 0) and its output must hold the text.
# No model is called: the container has no profile, no secrets and no agent CLI, so the page's `doctor` and `run` steps are
# expected to stop at the runtime, and the marker says so.
#
#   scripts/quickstart-check.sh              pack the CLI from this checkout, run the page in a dotnet SDK container (needs docker)
#   scripts/quickstart-check.sh --inside DIR run the page in this environment, installing the tool from the packages in DIR
#
# Then it checks `chargehand report` against a planted key, a planted home path and a profile full of secrets.
set -euo pipefail

repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
page="$repo/docs/guide/get-started.md"

if [[ "${1:-}" != "--inside" ]]; then
  out=$(mktemp -d)
  trap 'rm -rf "$out"' EXIT
  dotnet pack "$repo/src/Chargehand.Cli" -c Release -o "$out/pkg" -v q --nologo
  image=${QUICKSTART_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}
  docker run --rm --network host -v "$repo:/src:ro" -v "$out/pkg:/pkg:ro" "$image" bash /src/scripts/quickstart-check.sh --inside /pkg
  exit 0
fi

pkg=${2:?usage: quickstart-check.sh --inside <package dir>}
fail() { echo "FAIL: $*" >&2; exit 1; }

work=$(mktemp -d)
export HOME="$work/home"
mkdir -p "$HOME"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
unset CHARGEHAND_PROFILE CHARGEHAND_RUNTIME CLAUDE_CODE_OAUTH_TOKEN OPENAI_API_KEY
planted_key="sk-ant-api03-$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
export ANTHROPIC_API_KEY="$planted_key"
for cli in claude opencode; do
  command -v "$cli" >/dev/null && fail "$cli is on PATH: the clean container must have no agent CLI"
done

version=$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' "$repo/Directory.Build.props" | head -n1)
cat > "$work/nuget.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration><packageSources><clear /><add key="local" value="$pkg" /></packageSources></configuration>
EOF

project="$work/project"
mkdir -p "$project"
cd "$project"
git init -q
git config user.email quickstart@example.invalid
git config user.name quickstart
echo '# a small project' > README.md
git add README.md
git commit -qm 'first commit'

# The blocks of the page, one file each: "<n>.sh" holds the commands, "<n>.exit" and "<n>.contains" what the marker expects.
blocks="$work/blocks"
mkdir -p "$blocks"
n=0
marker=""
inside=0
while IFS= read -r line; do
  if (( inside )); then
    if [[ "$line" == '```' ]]; then inside=0; continue; fi
    printf '%s\n' "$line" >> "$blocks/$n.sh"
  elif [[ "$line" == '<!-- check'*'-->' ]]; then
    marker="$line"
  elif [[ -n "$marker" && "$line" == '```bash' ]]; then
    n=$((n + 1))
    : > "$blocks/$n.sh"
    exit_expected=0
    contains=""
    [[ "$marker" =~ exit=([0-9]+) ]] && exit_expected=${BASH_REMATCH[1]}
    [[ "$marker" =~ contains=\"([^\"]*)\" ]] && contains=${BASH_REMATCH[1]}
    echo "$exit_expected" > "$blocks/$n.exit"
    printf '%s' "$contains" > "$blocks/$n.contains"
    marker=""
    inside=1
  elif [[ -n "$line" ]]; then
    marker=""
  fi
done < "$page"
(( n > 0 )) || fail "no check blocks found in $page"

for ((i = 1; i <= n; i++)); do
  # The page installs from nuget.org; the check installs the package built from this commit, and only that.
  sed -i "s|dotnet tool install --global Chargehand|& --version $version --configfile $work/nuget.config --ignore-failed-sources|" "$blocks/$i.sh"
  echo "--- step $i: $(head -n1 "$blocks/$i.sh")"
  set +e
  # eval, not a subshell: a step's exports and PATH changes carry into the next step, as in one terminal.
  eval "$(<"$blocks/$i.sh")" > "$work/step.out" 2>&1
  code=$?
  set -e
  cat "$work/step.out"
  expected=$(cat "$blocks/$i.exit")
  [[ "$code" == "$expected" ]] || fail "step $i exited $code, the page says $expected"
  want=$(cat "$blocks/$i.contains")
  [[ -z "$want" ]] || grep -qF -- "$want" "$work/step.out" || fail "step $i printed no \"$want\""
done

echo "--- the report"
shopt -s nullglob
reports=("$project"/chargehand-report-*.md)
(( ${#reports[@]} == 1 )) || fail "chargehand report wrote ${#reports[@]} files, expected 1"
report=${reports[0]}

# A rich profile: secret item names, a key, a bearer token, a private host and address, a path under the home directory.
rich="$work/rich.json"
cat > "$rich" <<EOF
{
  "schema": "profile/v1",
  "worker_root": "$HOME/projects/acme-billing",
  "opencode": { "url": "https://opencode.internal.acme.test:4096", "password_secret": "acme-opencode-password", "version": "2.0.18" },
  "http": { "port": 4300, "api_key_secret": "acme-chargehand-key" },
  "telemetry": { "otlp_endpoint": "https://langfuse.acme.test/api/public/otel", "public_key_secret": "acme-langfuse-public", "secret_key_secret": "acme-langfuse-secret" },
  "mcp_servers": { "acme-memory": { "url": "https://10.20.30.40:8443/mcp", "headers": { "Authorization": "Bearer $planted_key" } } }
}
EOF
chargehand report --profile "$rich" --redact acme --out "$work/rich-report.md" > /dev/null

host=$(hostname)
leaks=0
for file in "$report" "$work/rich-report.md"; do
  for needle in "$planted_key" "$HOME" "$work" "${USER:-}" "acme" "10.20.30.40" "opencode.internal" "langfuse"; do
    [[ -z "$needle" ]] && continue
    if grep -qiF -- "$needle" "$file"; then echo "LEAK: '$needle' is in $(basename "$file")" >&2; leaks=1; fi
  done
  if [[ ${#host} -ge 4 ]] && grep -qiF -- "$host" "$file"; then echo "LEAK: the host name is in $(basename "$file")" >&2; leaks=1; fi
  grep -q "^- chargehand $version" "$file" || { echo "the report lacks the version line" >&2; leaks=1; }
  grep -q '^## chargehand doctor' "$file" || { echo "the report lacks the doctor section" >&2; leaks=1; }
done
(( leaks == 0 )) || fail "chargehand report let identifying text through (above)"

echo "quickstart check passed: $n steps, report clean"
