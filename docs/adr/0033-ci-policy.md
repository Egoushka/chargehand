# 0033. CI policy: a required gate per pull request, heavy scans off the pull request path

- Status: accepted
- Date: 2026-09-29

## Context

The maintainer asked for less CI load, floated as "merge to main only on release, stack changes, run few checks". Measured
on this repository (public, so hosted minutes are free), 2026-09-29:

- Checks a pull request waited on: `ci` about 60 s and CodeQL about 111 s, queue time about zero; `prompt-ci` about 8 s
  unless `prompts/` or `presets/` change.
- Pull request open to merge: median 4 min, p90 45 min. The wait is a human or a session, not a runner.
- Only `prompt-ci` was required (ruleset); `ci` was not. Auto-merge was off.
- CodeQL ran on every pull request (GitHub default setup) and Scorecard on every push to main, although neither gates a
  merge.

## Options

1. Batch merges behind a release branch and run the checks on the release. Cuts nothing that costs anything here, adds
   integration risk and a second long-lived branch, and cannot apply to a repository whose main is deployed on merge.
2. Keep every check on every pull request. The status quo: correct, and it puts advisory scans on the path of each merge.
3. One required check per pull request (format, build, test, secret scan, plus the cheap ones), prose-only pull requests
   skip the build jobs, advisory scans run weekly, on a release tag and on demand, and merge is automatic once the
   required checks pass.

## Decision

Option 3.

- `ci.yml` ends in a `ci-gate` job that passes when every other job passed or was skipped (`prompt-ci.yml` already has a
  job named `gate`, so the name is not reusable). `ci-gate` and `prompt-ci` are the required checks.
  A skipped job never blocks; a workflow skipped by a `paths` filter would, so the docs-only skip is
  inside the workflow (`changes`), not in its trigger.
- Docs-only means every changed file is `README.md`, `ROADMAP.md`, `CONTRIBUTING.md` or `docs/**/*.md`. Anything else,
  including `CHANGELOG.md` (the build job checks the version's section), `prompts/`, `presets/` and `plugins/`, runs the
  build.
- CodeQL moves from GitHub's default setup to `codeql.yml`: weekly, on `v*` tags, on demand. Scorecard drops its push
  trigger. Sonar already ran on main only. Dependency review and the commit check stay per pull request: seconds each.
- Auto-merge is allowed on the repository, so a pull request merges when `ci-gate` and `prompt-ci` are green.

## Consequences

- A pull request that introduces a CodeQL finding is caught at the next weekly run or release tag, not before merge.
  Accepted: the scan never blocked a merge, and this repository takes no outside code without review.
- A docs-only pull request finishes in seconds: `changes` reports `code=false`, `build`, `package` and `plugin` are skipped,
  `ci-gate` is green. (Observed on the pull request that added this line.)
- Merging on green needs no session waiting on CI. Rules that say "merge manually" no longer apply.
- Adding or renaming a job in `ci.yml` needs the `needs` list of `ci-gate` updated; the ruleset does not change.

## Reopen if

- A finding shipped in a release that a pull request scan would have caught.
- The repository starts taking pull requests from people the maintainer does not review.
- Hosted runner minutes stop being free for this repository.

## Amendment 2026-11-25

- Owner pull requests (same repository, human author) run no `ci.yml` job. Their gate is the `fast-tier` commit status that
  `ws ship` posts after the local fast tier (`scripts/check.sh`, lefthook hooks: secret scan, Conventional Commits) passes.
  Fork and bot pull requests (Dependabot) still run every job, and `ci-gate` posts `fast-tier` for the
  same-repository bot ones. The full suite runs once, on push to main. Dependency review no longer runs on owner pull
  requests (no local equivalent); it still runs on Dependabot and fork pull requests.
- Required status checks: `ci-gate` + `prompt-ci` become `fast-tier` + `prompt-ci`. `prompt-ci` still posts its own status.
- `dotnet format` is its own `format` job, in `ci-gate`'s `needs`, so it runs beside build and test.
- `sonar.yml` is deleted: its 100 recorded runs all skipped the analysis step; nothing was ever sent to SonarQube.

## Amendment 2026-11-29

- The push-to-main run skips a push that changes only the prose files `changes` already treats as docs (`paths-ignore` on
  `push` only; a pull request still uses `changes`), and a newer push to main cancels the run in flight: the newest
  commit is the one that must be green, and a 24-minute build per merge queued up in bursts.

## Amendment 2026-11-30

- The 2026-11-25 owner skip is reverted. Every owner pull request showed `ci`, `agent-checks` and the rest as skipped, so
  `fast-tier` stayed pending on any pull request not shipped through `ws ship` (chargehand #1105). Owner pull requests run every
  job again, `ci-gate` posts `fast-tier` for every same-repository pull request, and `agent-checks` runs on all of them.
  Hosted runner minutes are free for this public repository, which is the reopen condition above.

## Amendment 2026-12-17

- Hosted-minute dedupe, measured on the previous 100 workflow runs: `dependabot-automerge` was 52 of them (45
  `workflow_run` triggers and 7 `pull_request` triggers, all skipped), `readme` ran on every push to main, and a typical
  pull request fanned out to 12 hosted `ci` jobs. Because every pull request has run the full suite since the 2026-11-30
  amendment, the duplicate `push` to main triggers are removed from `ci`, `first-run` and `readme`; `ci` and `first-run`
  keep `workflow_dispatch` for a manual main run and `readme` keeps its weekly run.
- The cheap `ci` jobs share one `checks` job (`changes`, `secrets`, `commits`, `dependencies`, `plugin`, `compose`), and
  `format` and `package` run in the `build` job. `web` and `aot` stay separate for parallelism; `ci-gate` stays the single
  gate and still posts `fast-tier`. The required checks `fast-tier` and `prompt-ci` are unchanged.
- `dependabot-automerge` only starts on `workflow_run` for `dependabot/**` branches and lists every pull-request workflow;
  `agent-checks`, `readme` and `dependabot-automerge` get workflow-level concurrency (per pull request or ref). Non-PR
  workflows with schedules or manual triggers get a per-ref group that does not cancel a running scan.

## Amendment 2026-12-24: main runs the suite again, once per tree

A change may now reach main through the landing service (ADR 0102), which runs the affected tests before it moves main. A
push to main therefore runs the whole of `ci`. When the pushed commit's tree is the one its pull request already passed
(`build` and `ci-gate` both green on the head), only the `checks` job runs. A red run on main stops further direct
landings until main is green.
