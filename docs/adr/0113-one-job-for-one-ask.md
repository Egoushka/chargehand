# 0113. One job for one ask, projected from its pool items

- Status: proposed
- Date: 2026-12-22

## Context

The pool's item key was the only durable id of a piece of work, and it does not live as long as the work. When a worker
waits on an event (ADR 0106), `SqlitePoolStore.ResolveWaitAsync` ends the item and queues a `Continue:` item with a new
key and no link back. Nothing recorded which worker, run, branch, pull request, proof or landing belonged to an ask, and
a `done` item says only that the work ended, not that a check passed.

## Prior art

- Query: none asked; the prior-art base was not reachable from the session that wrote this.
- Coverage: not checked
- Facts: none. The decision rests on this repository's own code and ADRs 0090, 0099, 0102 and 0106.

## Options

1. A separate task service with its own database. A second truth about queue state, and two files to keep in step.
2. Columns on `items`. An ask spans several items, so the job's fields would be copied to each; an older build would
   refuse the raised store version, which blocks a rollback.
3. Build the job from the event log. The log is optional (`http.pool` works without it), and the pool module may not
   reference the events module.
4. Tables beside `items` in the pool's file, written in the same transaction as the item.

## Decision

Option 4.

- Each enqueue creates one job, `job-<hex of the first item key>`. A continuation joins the job of the item it
  continues. The same idempotency key answers the same job.
- The envelope (`job/v1`) holds the source, the ask's reference, repository, goal, acceptance, state, reason, and links
  to items, workers, runs, sessions, worktrees, branches, pull requests, a proof and a landing. `ask` and `acceptance`
  are optional on `enqueue/v1`; acceptance is recorded, never run.
- The item row stays the only truth about the queue. `JobMachine` works the state out from the current item and the
  recorded evidence, one step at a time: `queued`, `running` and `waiting_event` follow the item; then `finished`,
  `failed` or `cancelled`; then `proved` and `landed`.
- `finished` is an end, not a success. `proved` needs a recorded `sha256` digest, and a landing is refused without one.
  The pool records the digest; it does not check the proof behind it.
- Every state change is a row in `job_events`, written with the change. The server's tick sends the unsent rows to the
  event log as `chargehand.job.created` and `chargehand.job.state_changed`, with the job as correlation id and
  `<job>-<seq>` as event id, so sending twice stores once. The events hold ids and states, never the ask or the goal.

## Consequences

- One id follows an ask through waits, continuations and workers, and `GET /v1/pool/jobs/{id}` reads it.
- The tables carry no store version, so an older build opens the file. A newer build gives open items without a job one
  on open. An item that ended before has none.
- A continuation an older build queued after a rollback joins its ask's job on the next open, matched by scope, title and
  the timestamp the wait's end and the continuation share.
- A run's end closes only the items its worker still holds (`TaskPool.EndAsync`), so a wait the worker declared outlives it.
- One worker's run covers several items, so their jobs share its run, branch and pull request.
- Events reach the log up to one tick late.
- Nothing writes `proof` or `landing` in production yet, so jobs stop at `finished` until the landing service or the
  result writer calls `TaskPool.LinkJobAsync`. There is no HTTP route for writing links.
- `blocked` and `needs_owner` are not states yet, because nothing produces them.

## Reopen if

- One ask needs items in parallel: a job then has more than one current item.
- Another module must own jobs that never enter the pool.
