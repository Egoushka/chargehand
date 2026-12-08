#!/usr/bin/env bash
# Clean-install check: installs the published chargehand tool as a stranger would and runs its first-run commands once.
# Needs only bash, curl and git. Installs a .NET SDK into a temp HOME, reads nothing from a repo checkout.
# No model is called and no agent CLI is installed, so `doctor` must stop at the runtime check (exit 1) and say why.
set -euo pipefail

fail() { echo "OUTSIDER-FAIL: $*" >&2; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
export HOME="$work/home"
mkdir -p "$HOME" "$work/cwd"
cd "$work/cwd"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
unset CHARGEHAND_PROFILE CHARGEHAND_RUNTIME

command -v curl >/dev/null || fail "curl is required"
command -v git >/dev/null || fail "git is required"

if ! command -v dotnet >/dev/null || ! dotnet --list-sdks | grep -q '^1[0-9]\.'; then
  echo "== install the .NET 10 SDK"
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$work/dotnet-install.sh" || fail "could not download dotnet-install.sh"
  bash "$work/dotnet-install.sh" --channel 10.0 --install-dir "$HOME/.dotnet" >/dev/null || fail "dotnet-install.sh failed"
  export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
fi

echo "== install chargehand"
dotnet tool install --global Chargehand >/dev/null || fail "dotnet tool install Chargehand failed"
export PATH="$PATH:$HOME/.dotnet/tools"
chargehand --version || fail "chargehand --version failed"

echo "== doctor"
export CHARGEHAND_PROFILE="$HOME/.config/chargehand/profile.json"
mkdir -p "$(dirname "$CHARGEHAND_PROFILE")"
set +e
doctor_out="$(chargehand doctor 2>&1)"
doctor_rc=$?
set -e
echo "$doctor_out"
[ "$doctor_rc" -eq 1 ] || fail "doctor exited $doctor_rc; with no agent CLI it must exit 1"
echo "$doctor_out" | grep -q 'runtime' || fail "doctor did not name the runtime check"

echo "== init"
git init -q repo && cd repo
git -c user.name=outsider -c user.email=outsider@example.com commit -q --allow-empty -m init
chargehand init . --profile "$CHARGEHAND_PROFILE" || fail "chargehand init failed"
[ -s "$CHARGEHAND_PROFILE" ] || fail "init wrote no profile"

if chargehand --help 2>&1 | grep -q 'report'; then
  echo "== report"
  chargehand report --stdout | head -n 5 >/dev/null || fail "chargehand report failed"
fi
echo "OUTSIDER-OK"
