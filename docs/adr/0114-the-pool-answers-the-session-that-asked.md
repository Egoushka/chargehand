# 0114. The pool answers the session that asked

- Status: proposed
- Date: 2026-12-24

## Context

A session puts a task into the pool and can only poll for its end (`ws pool result`). The owner's ask (2026-12-24): sessions put work, carry on, and the pool answers. ADR 0113 gave every
ask one job with a state that says when it ended, but not who is waiting to hear it.

## Prior art

- Query: none asked; the shape follows the job events' outbox already in this repository (ADR 0113).
- Coverage: not checked
- Facts: none.

## Options

1. chargehand calls wheelhouse when a job ends. It needs a new authority: today chargehand's wheelhouse key may only touch board items, and one server knows one daemon's address while
   sessions live on more than one host.
2. Each caller polls, or keeps a waiting agent. That is what exists.
3. chargehand keeps what is owed (an outbox) and each wheelhouse daemon, which already holds chargehand's key and knows which of its sessions are open, takes it, sends it through its own
   send path and acknowledges it.

## Decision

Option 3. `enqueue` takes `reply_to`, a session id. A row per job and session stays unanswered until acknowledged, so a delivery lost on the way is offered again: at least once, with the
stable id `answer-<job>`. A session that puts the same task again (same idempotency key) is added. The pool records the worker's short result and tokens on the jobs of its items before the
items end. The routes are in [the reference](../guide/reference.md).

An answer has one shape whether it comes back at once or later: a put of a task whose job already ended carries it as `answer`.

Room for what the owner asked next (2026-12-25: priorities, queues, a latest-by time, forecasts), not built here: `priority` exists and the answer carries it; a queue is today only
`area`, a label inside a repository; measured figures sit under `actual` (`tokens`, `items`, `seconds`), so a `forecast` object with the same names, plus `tests`, `ci_minutes` and
`builds`, can be stored beside them and scored; `queue` and `latest_by` are the names for the two arguments `enqueue` does not take yet. None is accepted before something acts on it.

A failed answer is no use if the work went with it. A finished task whose branch failed chargehand's own tests was not pushed, and its bundle was swept at the next restart.
The branch is now pushed with no pull request (not for a partial, bare, blind or verify-only run, nor onto an existing pull request), and the reason the answer carries names it.

## Consequences

- chargehand knows a session id and nothing else about sessions; closed sessions and board items are the deliverer's business.
- Without a deliverer the answers stay readable and are never lost; the list returns the newest 100 unanswered.
- The token count is the worker's, shared by every item it held; `items` says how many.
- Two new tables beside the job tables, made on open: an older build ignores them.

## Reopen if

A second kind of caller needs to be called back (a webhook, a non-wheelhouse tool), or answers must reach a session on a host whose daemon cannot reach chargehand.
