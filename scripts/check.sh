#!/bin/sh
# The one check before a push, as CI runs it: the operator console (web/console, when Node is installed), format, build with warnings as errors, tests.
# Healthy: exit 0, and the last test line reads "Passed!  - Failed:     0".
set -eu
cd "$(dirname "$0")/.."

# A full check builds with every core (MSBuild nodes, csc, Playwright), and many sessions run it at once. On the devbox it waits for
# the host admission budget and runs niced via heavy-slot. Without heavy-slot, when already held, or with HEAVY_SLOT=off or CI=true it runs directly.
if [ -z "${HEAVY_SLOT_HELD:-}" ] && [ "${CI:-}" != true ] && [ "${HEAVY_SLOT:-}" != off ] && command -v heavy-slot >/dev/null 2>&1; then
  exec heavy-slot --name chargehand-check -- "$0" "$@"
fi

# This check proves the full build: a personal Directory.Build.local.props (CLAUDE.md) must not apply here.
export CHARGEHAND_FULL_CHECK=1

# dotnet and npm write executable scaffolding to $TMPDIR; a driven session's /tmp is a noexec tmpfs (docs/guide/driven.md,
# "How a task is isolated"), so default it to a writable directory under the checkout instead of inheriting that /tmp.
: "${TMPDIR:=$(pwd)/.tmp}"
mkdir -p "$TMPDIR"
export TMPDIR

# One model price table (ADR 0110): a second one anywhere in the repo fails here.
python3 scripts/price-guard.py .
python3 scripts/tests/test_price_guard.py
# A git repository made per test case was most of the processes a test run started: tests take a copy of a template (tests/GitTemplate.cs).
python3 scripts/test-git-guard.py .
python3 scripts/tests/test_git_guard.py

# The console goes first: the server embeds its build, so the .NET tests then check what the server serves (ADR 0056).
# Without Node the web steps are skipped, said out loud, and the server serves a "console not built" page.
if command -v node >/dev/null 2>&1 && command -v npm >/dev/null 2>&1; then
  (
    cd web/console
    echo "check: web/console with node $(node --version) (CI uses $(cat .nvmrc))"
    if [ ! -d node_modules ] || [ package-lock.json -nt node_modules/.package-lock.json ]; then
      npm ci --ignore-scripts
    fi
    npm run lint
    npm run typecheck
    npm test
    npm run build
    if node -e "process.exit(require('fs').existsSync(require('@playwright/test').chromium.executablePath()) ? 0 : 1)" 2>/dev/null; then
      # A free port unless one is given: Playwright reuses a server already on its port, which may be another checkout's build.
      CONSOLE_E2E_PORT="${CONSOLE_E2E_PORT:-$(node -e "const s=require('net').createServer().listen(0,'127.0.0.1',()=>{console.log(s.address().port);s.close()})")}" npm run test:e2e
    else
      echo "check: SKIPPED the console smoke test: Chromium for Playwright is not installed (cd web/console && npx playwright install chromium). CI runs it." >&2
    fi
  )
else
  echo "check: SKIPPED the console steps (web/console): node and npm are not installed (CI uses Node $(cat web/console/.nvmrc)). The server will serve a 'console not built' page." >&2
fi

dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build --no-restore -c Release -warnaserror
dotnet test --no-build -c Release
