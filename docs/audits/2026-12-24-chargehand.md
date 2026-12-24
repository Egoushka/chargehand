# Audit: chargehand, 2026-12-24

Read at `d324361a` (0.23.0). Quick pass: 8 of 13 planned areas read. Machine-readable twin: [2026-12-24-chargehand.audit.json](2026-12-24-chargehand.audit.json).

## Bottom line

Runs that open a pull request rarely finish: of 25 opened here since 2026-11-29, 7 merged. One cause was a rule that locked the number of follow-up sessions at 1, and it is fixed. Nine other defects are fixed too and merged. The two in the landing service were seen live before the fix; the rest ship in v0.23.1 and later and are not yet proven on a live server.

## The last audit's yield

The audit of 2026-11-03 counted 14 of 17 run pull requests merged in this repository. Now it is 7 of 25. Its gap in browser tests is closed (`change-e2e.yml`). The rest of its list was not scored.

## Fix now

| What broke | Evidence | Fix |
|---|---|---|
| **The follow-up limit locked itself at 1.** A task stopped by the limit counted as proof that more sessions do not help, so the limit could not rise. | All 11 run pull requests since 2026-12-07 stopped at exactly 1 follow-up; none merged. The rule was tested; the live learning records were not read. | [#1398](https://github.com/Egoushka/chargehand/pull/1398) |
| **Sessions on this repository had the wrong .NET SDK**, so some downgraded or deleted `global.json` and failed CI. | #1388 and #1289 delete the file. | [#1393](https://github.com/Egoushka/chargehand/pull/1393) |
| **CodeQL failed on every language**: two of its actions were pinned at different versions. | Failed on v0.23.0; [passes on main](https://github.com/Egoushka/chargehand/actions/runs/51591675016). | [#1393](https://github.com/Egoushka/chargehand/pull/1393) |
| **Issues the pool had already tried were labelled as waiting for the owner.** | 91 of 149 open issues carry `agent:needs-you`; how many come from this path is unknown until the next sweep. | [#1394](https://github.com/Egoushka/chargehand/pull/1394) |
| **Listing runs re-read the whole run log** after every new line. | 70 of 180 one-minute samples re-read about 342 MB; those minutes averaged 0.57 s of garbage-collection pause against 0.03 s. | [#1391](https://github.com/Egoushka/chargehand/pull/1391) |
| **The free-model list was refused whole** when a provider table held a boolean, decimal or array. | Server log: `line 55: unsupported value true`. | [#1392](https://github.com/Egoushka/chargehand/pull/1392) |
| **Run pull requests published home paths** from the task text. | #1289, #1290 and #1342. | [#1402](https://github.com/Egoushka/chargehand/pull/1402) |
| **One racing test failed CI on unrelated work.** | The same assertion failed on #1361, #1362, #1389 and #1398. | [#1404](https://github.com/Egoushka/chargehand/pull/1404) |
| **A cancelled or hung landing check kept running.** Only its wrapper was killed; the command had a process group of its own and went on holding its cores. | A check cancelled at 16:37 still renewed its lease at 17:15; 7 of 24 cores were held by such processes at 17:22. | [#1419](https://github.com/Egoushka/chargehand/pull/1419), [#1420](https://github.com/Egoushka/chargehand/pull/1420) |
| **Waiting changes were checked one after another.** | Queue on the live service, 2026-12-24; after the fix three waiting changes landed within 28 seconds. | [#1409](https://github.com/Egoushka/chargehand/pull/1409) |

**Minor, needs a fact first:** 12 of 18 partial pull requests stopped because the session's context was full, one after 24 turns. The transcript of a stopped session would show what fills it.

## Build

Nothing proposed. Two weeks after the release, read the share of run pull requests that merge; that number decides whether batches of several tasks should be split.

## Wild

None. This pass looked for defects.

## Skip

- Raising the context checkpoint above 160,000 tokens: nothing shows what fills it.
- Moving the browser console to Node 26 (#1358): its web job fails, and nothing needs that version.

## Already exists

- The pool migration race (#1043) was fixed on main with a test; the issue is closed.
- The Pool screen draft (#1331) was replaced by #1368.

## Coverage and unknowns

Read: the run log, the free-model list, the issue sweep, the session images, the CodeQL workflow, run outcomes, the pool migration.
Read later, for the time a change takes to land: the landing service's queue, its checks and how it ends them.
Not read: security of the HTTP API and accounts, console screens other than Sweep, handover, module structure, comparable projects. Nothing is claimed about these.

Open:

- Whether a second follow-up session finishes the tasks that stopped. Settled by the first such run after the release.
- The unfinished drafts #1389 (job result cards) and #1289 (advisory limits) hold real work that main does not have.

## Needs the owner

Nothing.

```
=== audit ===
target: chargehand @ d324361a
date: 2026-12-24
items:
- id: continuation-limit-locks-at-one  tier: fix  status: built #1398  signal: share of run pull requests that merge
- id: session-image-lacks-pinned-sdk  tier: fix  status: built #1393  signal: run pull requests that touch global.json
- id: codeql-split-versions  tier: fix  status: built #1393  signal: CodeQL result on the next tag
- id: sweep-parks-tried-issues-on-owner  tier: fix  status: built #1394  signal: open issues labelled agent:needs-you
- id: run-log-full-rescan  tier: fix  status: built #1391  signal: GC pause per minute
- id: free-model-list-provider-values  tier: fix  status: built #1392  signal: the refusal line is gone from the log
- id: pr-body-home-paths  tier: fix  status: built #1402  signal: run pull requests whose body holds a home path
- id: landing-check-outlives-its-kill  tier: fix  status: built #1419, #1420  signal: core leases older than an hour
- id: landing-queue-serial-checks  tier: fix  status: built #1409  signal: time a change waits in the queue
- id: overview-pool-test-race  tier: fix  status: built #1404  signal: CI failures naming the test
=== end ===
```
