# 0106. Pool items wait and continue

- Status: accepted
- Date: 2026-12-13

## Context

A pool worker (ADR 0099) that has submitted work and must wait for a result (a merge, a CI run) used to keep its session open. When the wait outlasted the
prompt-cache lifetime, the next turn rewrote the whole context at the write price instead of reading it. Measured on 2026-12-13 across the owner's fleet:
19.1M cache-creation tokens after 5 to 60 minute gaps. The owner asked for the fix to live in the chargehand pools.

## Options

1. **Keep the worker open and wait in its session.** Simple; pays the rewrite.
2. **End the worker; the wait is code.** A waiting item carries its condition, code with no model watches it, and a result queues a continuation item for a
   successor. The worker ends at "tests pass, submitted".
3. **Hibernate the model context.** No provider supports it.

## Decision

Option 2.

- `PoolStatus.Waiting`: a claimed item moves to waiting through `TaskPool.WaitAsync` (worker, item, `WaitCondition`, resume card). The item loses its worker, the
  card is written for the scope, and the worker can be released; nothing keeps a model running. The condition is a row in a new `waits` table (store version 3,
  additive: `CREATE TABLE IF NOT EXISTS`, no column changes).
- `PoolWaiter` is the waiter. `DeclareAsync` refuses a wait no probe can watch (`no_probe`), so a worker never ends its turn on a wait nobody looks at.
  `CheckAsync` runs once per governor tick: for each waiting item it asks the `IWaitProbe`; on an outcome it asks the `IWakePlanner` for advice and calls
  `ResolveWaitAsync`.
- `ResolveWaitAsync` is one transaction: the waiting item becomes done (`reason: waited`) and one queued item, source `continuation`, is written in the same
  scope with the same priority, pull request, issue and size, and a small brief (what it waited on, how it ended, the wake advice). A second resolution finds no
  waiting item and writes nothing, so a continuation is never enqueued twice. The scope's resume card is taken by the successor like any other card. A continuation is
  work the pool already admitted, so the `MaxQueued` valve does not refuse it.
- The wake decision is not made in chargehand. `IWakePlanner` is a port; the server's `WsWakePlanner` runs `ws idlecache plan SESSION`, which prices resuming the
  session (its own transcript, live prices, the cache lifetime from its calls) against a fresh session with a brief, over the fleet's own median turns after a wake.
  This repository holds no threshold. The advice goes into the continuation's brief. When the tool is missing or fails, there is no advice and the successor is a
  fresh worker, which is what the pool always did.
- The probes are `PoolWaitProbe`: `merge` (`gh pr view`) and `run` (`gh run view`), keys `owner/repo#number`. `IWaitProbe.Problem` checks kind and key shape when the
  wait is declared (refused `no_probe`, 422), so a malformed key never sits waiting. A tick looks at all waits at once; each look ends by the governor's period and
  kills its child process when it does not.
- The entry point is the MCP tool `wait` (owner only, listed with the pool, like `enqueue`): worker, item, kind, key, and the resume card's done and left. The pool
  items table is not touched by a worker directly; `DoneAsync` removes a wait with its item. The end of a
  worker's run goes through `EndAsync`, which leaves a waiting item alone (2026-12-22: `DoneAsync` there deleted the wait the worker had just declared).

## Consequences

- Idle time of a waiting item costs no tokens: no model is started between the wait and its result (tested: the planner is not called while the wait is open).
- Kinds without a probe (a landing, a deploy, a child session, a background task) are refused at declaration and stay in the worker's own session until a probe for
  them is added to `PoolWaitProbe`; the port needs no change for that.
- A `resume` advice is recorded in the brief; waking the old session is deferred: the pool's worker id is not yet mapped to a wheelhouse session id, so the
  planner is asked about the worker id and answers only when the workspace tool knows that id. Until the mapping exists the successor is a fresh worker.
- Store version 3; an older binary refuses the file (existing rule for a newer version).

## Reopen if

- A second resolution ever writes a second continuation (the test `A_result_queues_one_continuation_and_a_repeat_queues_none` fails).
- `ws idlecache plan` changes its JSON (`action`, `why`); `WsWakePlanner.Parse` returns no advice for anything it does not know.
- A wait outlives the gh credentials the probe runs under and items sit waiting: the probe then throws each tick and the wait stays open by design.
