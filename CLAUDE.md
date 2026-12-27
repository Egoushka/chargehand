# CLAUDE.md — chargehand

.NET 10 orchestrator that drives OpenCode sessions over HTTP. Public repository.

## Commands

```bash
scripts/check.sh                      # the one check before a push: format, build (warnings as errors), tests
dotnet build                          # whole solution (Chargehand.slnx)
dotnet test                           # schema tests, contract test against docs/opencode-openapi.json
dotnet format --verify-no-changes     # lint / format check (CI runs this)
scripts/gen-opencode-api.py <url>     # regenerate docs/opencode-api.md + spec (needs OPENCODE_SERVER_PASSWORD)
betterleaks git -c .githooks/betterleaks.toml --redact -v   # secret scan over history
scripts/opencode-serve.sh <bin> <cfg> [port]   # start the orchestrator's own OpenCode server
dotnet run --project src/Chargehand.Cli -- run|serve|show|cache|reconcile|routes|score|eval|prompts sync|extensions check   # CLI (profiles/local.json)
scripts/prompt-ci.sh <pr>             # Prompt CI on the owner's machine (profiles/local.eval.json, eval OpenCode server)
```

Hooks: `lefthook install` (agent-checks, denylist + betterleaks on pre-commit, denylist +
Conventional Commits on commit-msg; the scripts live in `.githooks/`). Never `--no-verify`. A linked worktree has no `.private-terms` of its own; the
hooks read the main checkout's, so don't copy it in.

## Layout

The rewrite (ADR 0060) ports features into `src/Shared`, `src/Modules`, `src/Runtimes`, `src/Hosts`. There: one project
per feature module, references point down `Skeleton.Layers` (`tests/Chargehand.Architecture.Tests`), public types only in
the module's `.Api` namespace, files under 400 lines, methods under complexity 16, no reflection-based JSON (hosts publish
with Native AOT: `scripts/aot-smoke.sh`). New code never references the old `src/Chargehand*` projects.
A module references another module only through the edges listed in `tests/Chargehand.Architecture.Tests/ModuleEdges.baseline.txt` (`ModuleEdgeRatchetTests`): a new edge fails, so go through an interface in Contracts or Kernel; remove a reference and delete its baseline line in the same PR.

`src/Chargehand` (Core) never references `src/Chargehand.Driven` (containers, egress, runner, sessions, batches, integrator); `ArchitectureTests` fails if it does (ADR 0047). `src/Chargehand.Automation` (intake) references Driven; Core and Driven never reference it. Server and Cli reference all.

## Public vs private — the rule for every file

The repo is public. Never commit: IP addresses, hostnames, key aliases, employer or project
names, budgets, absolute home paths, session or message ids, API keys, prompts from real runs.

- Code is environment-agnostic: an OpenCode server URL and `provider/model` ids from config.
- Personal setup lives in gitignored `profiles/local.*`; `profiles/example.*` uses placeholders.
  Secrets are referenced by secret-store item name, never stored in a profile.
- Treat every OpenCode `/api/model*`, `/api/provider*`, `/api/config*` body as secret: never log,
  record or commit it; redact `apiKey` before writing any fixture.
- Fixtures recorded from a real server get ids, paths and prompts scrubbed before commit.
- Eval items are real tasks: they live in the orchestrator's Langfuse datasets and the gitignored `runs/`. `evals/`
  holds the cell definitions and synthetic examples against this repository, and `evals/items/<dataset>.jsonl` (synthetic items only), which the gate reads before Langfuse (Langfuse is gone since 2026-12-08).

## Conventions

- Decisions: `docs/adr/NNNN-title.md` from `docs/adr/template.md`.
- Schemas: `schemas/<name>/v<major>/`; `$id` carries the major.
- One version source: `Directory.Build.props`. Contract package versions by schema major.
- Commits: Conventional Commits.
- Dev builds skip the Roslyn analyzers when `DOTNET_FAST_COMPILE=1` (the devbox `dotnet` shim sets it outside CI); `DOTNET_FAST_COMPILE=0 dotnet build` runs them locally. CI and `scripts/check.sh` always run them (`FastBuildSwitchTests`).
- Faster local builds: a gitignored `Directory.Build.local.props` next to `Directory.Build.props` is imported for local builds only (never when `CI=true`, `GITHUB_ACTIONS=true`, or under `scripts/check.sh`). Turning the analyzers off there cut a cold build to 18.5 s of CPU from 44 s (2026-12-08, issue #1200). `FastBuildSwitchTests` guards the import.
- The eval gate (`prompt-ci`) builds and runs the PR branch's own code, so a fix to the gate reaches an open PR only after that branch is rebased onto main (2026-12-15: #1319 kept crashing on the retired Langfuse read until rebased onto #1324).
- `ws ship`'s local check and the devbox `dotnet` shim skip the Roslyn analyzers, so a `-warnaserror` failure (CA1816 on a test class, #1326) shows only in CI: run `DOTNET_FAST_COMPILE=0 dotnet build` before pushing test code that implements `IDisposable`.

## Working rules

- Done means `scripts/check.sh` exits 0; its last test line reads `Passed!  - Failed:     0`. A bug fix starts with a
  failing test.
- A mistake an agent makes twice becomes a line in this file.
- Before reporting a PR as merged, check that its merge commit contains the branch's last commit
  (`git merge-base --is-ancestor <head-sha> origin/main`): a PR once merged without its final fix commit.
- A PR title may end with the maintainer's tracker key (`(CHARGEHAND-12)`); tracker URLs never appear in public text.
- `.claude/settings.json` asks before edits under `schemas/<name>/v<N>/`: published majors take additive changes only.
  `SchemaCompatTests` fails `scripts/check.sh` and CI on a breaking change since the latest `v*` tag.
- Public text says "citations checked", not "claims verified", until the support check ships (ROADMAP.md, 0.8).
- A new sentence in `docs/guide` needs a citation in its paragraph (a backticked path into `src/` or `tests/`, or `<!-- cites: path -->`), or `GuideClaimsTests` fails; a `cites:` marker must be the last thing on its line, one per line, or `chargehand claims check` (CI) calls it malformed. Run both locally after a docs change.
- The `events` MCP tool and `GET /v1/events` share one filter set (`EventQuery`); a new filter goes into `EventFilter`, `SqliteEventLog.Select`, `EventRoutes.Query` and the tool's schema together. The tool list is asserted in `McpTests` and `StdioMcpTests`.
- The CLI flag that should stop pnpm switching to the `packageManager` version does not work; set the environment
  variable instead (`--ignore-pnpmfile` itself works).
- On the shared dev machine, `/tmp`, `~/.cache` and rustup are wiped on deploy or restart: keep state inside the workspace folder.
- `gh pr checks` fails with the devbox token: use `gh run list --commit <sha>` or `ws wait`.
- `free_first` (ADR 0103): the deployed list is a copy kept in the deployment's own repository, so a grade change reaches the server by a pull request there. A free model's answer "Free usage limit reached" arrives as a failed result and falls through to the next model, which is the point; test fall-through with `ScriptedRuntime.GenerateFailures`. The fence (`FreeFence`) splits paths on `/` only (a backslash is part of a name on Linux) and follows links inside links; keep both when you touch it.
- Never `pkill -f` or `pgrep -f` with a pattern that appears in your own command line; it matches your own shell.
- Run `DOTNET_FAST_COMPILE=0 dotnet build` before shipping a `src/` change: the fast build skips the analyzers and CI runs them with warnings as errors (a CA1305 broke main on 2026-12-14).

- `.claude/worktrees/agent-*` in a checkout come from Claude Code subagents, not from chargehand, and pile up (about 4 GB/day on nickel). `scripts/sweep-worktrees.sh [--apply] [repo]` removes the clean ones already in origin/main (ancestor or patch-id match); squash-merged ones it keeps, remove those by hand.
- `prompt-ci` `gate` runs on the self-hosted `chargehand-eval` runner; a runner that is off used to leave the required status pending for up to a day. `gate-watchdog` in `prompt-ci.yml` now fails the status after 30 minutes unqueued and cancels the run: push or relabel to retry once the runner is back.
- `DiffScan` has two backends (ADR 0108): `native/diffscan` (Rust, loaded by `DiffScanNative`) and the C# code behind it. Change a pattern in both; `DiffScanContract` runs every test against both. `scripts/bench-diffscan.sh` prints ns per Scan. `cargo` builds the library with the Kernel project; `-p:SkipNativeBuild=true` skips it.
- `chargehand report` (`src/Chargehand/Onboarding/SupportBundle.cs`) is pasted into public issues: anything new in it goes through `BundleRedactor`, the run log enters only as shapes (never request text, prompts or claims), and `SupportBundleTests` plants one of each secret shape to prove it. `scripts/quickstart-check.sh` runs the `<!-- check -->` blocks of `docs/guide/get-started.md` in a clean SDK container (CI: `first-run.yml`); change a command on that page and the marker's expected exit and text with it.
- The pool starter (`PoolRunStarter`) takes its checkout from `CheckoutSources` like intake and the scheduler; passing the configured path straight to the run starts workers from a stale commit when the mount is read-only (#1285). Fetch warnings prefixed `chargehand serve:` with "could not fetch" come from the pool, not intake.
- `ws ship` reads the PR body's `Scope:` line and refuses the push when a changed file is not named there: write full repo paths, not bare file names (#1336).
- `agent-checks` rejects `Task.Delay` in a test as a fixed sleep; bound a wait on a possible hang with `task.WaitAsync(timeout)` and assert the exception it throws (#1336).
- Before starting a slice from a board brief, `git fetch` and look at origin/main and open PRs: another session may have shipped it (#1332 shipped Slice 4 while a duplicate was being built).
- A new field on a published positional record (`RequestContext` and the like) goes in as an `init` property, not a constructor parameter: a parameter changes the published constructor and fails `PublicApiSnapshotTests`.
- `ci.yml` skips prose on push (`paths-ignore`) and on PRs (the `changes` job's classify line); the two lists change together. `docs/guide` is not prose there, because the build job's `chargehand claims check` reads it (#1335).
- agent-checks reads an added `|| true` in a workflow as a weakened gate; write the step so no exit code needs swallowing (awk instead of `grep -v ... || true`).
- The pool's `window` check (`PoolWindowCheck`, #1292, reworked in #1297 and #1312) reads the subscription forecast: it allows `floor(headroom / burn per worker-hour × hours left)` subscription workers and holds the rest with reason `window`. Free-model items (read, research, classify) are never held by it, and one subscription worker still starts when none is live, so a low window leaves one worker running, not none. Intake's size-L hold (`LargeTaskHoldReason`) is a separate, older path.
- The console's Playwright specs run against `npm run preview` (the built `dist/`), so run `npm run build` in `web/console` before `npx playwright test` after a CSS or component change, or the shot shows the old screen. The Pool screen's stateful fake server is `web/console/src/testing/pool.ts` (`poolServer`); both the vitest fake (`testing/server.ts`) and the e2e mock (`e2e/mock.ts`) answer `/v1/pool/` from it, and its change-log field strings match the server's (`paused`, `ration_percent`, `hold <repository>/<area>`, `priority <target>`).
- A minimal-API handler that awaits (`app.MapPost(..., async ctx => ...)`) uses a block body with an explicit `return`; an expression-bodied async lambda around a ternary of two `IResult` types failed to infer (the pool control routes).
- On the devbox `global.json` asks for SDK 11.0.101 and only 11.0.100 is installed, so `dotnet` and `claims check` fail locally; CI is the gate for C# and `docs/guide`, and `ws ship --no-tests` is for that mismatch only.
