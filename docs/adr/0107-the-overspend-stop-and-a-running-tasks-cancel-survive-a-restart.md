# 0107. The overspend stop and a running task's cancel survive a restart

- Status: accepted
- Date: 2026-12-07

## Context

ADR 0063 journaled the scheduler's pause, placements and operator cancels of tasks that had not started, in the batch's
`<batch>/tasks` flow, and named two things still lost on a restart under "Reopen if": the batch's overspend stop and an
operator's cancel of a running task. Part 3 of the durable-execution design (`docs/specs/2026-10-18-durable-execution-design.md`)
reopens it.

- A batch that stopped on its cap resumes with the stop gone. The tasks that ended still count in the caps, but a task
  that had not started is placed again until the cap stops the batch a second time.
- An operator's cancel of a running task lives only in the process. A restart before the task ends takes the task up
  again, and it runs although the operator cancelled it.

## Options

1. Two more kinds in the same flow, folded by `BatchMachine.Replay` as ADR 0063 does. The shell is still the one writer
   of the scheduler's decisions, and a release before this one skips the two kinds.
2. Derive the stop on resume from the ended tasks' spend. It does not cover a stop that came from the live usage of tasks
   whose ends were never journaled, and it makes the machine decide twice.
3. A flow or snapshot of its own. Rejected in ADR 0063 for the same reasons.

## Decision

Option 1.

| Kind | Payload | Written | Folded as |
|---|---|---|---|
| `overspent` | `at`, `unit` (`tokens` or `usd`), `spent`, `cap` | the scheduler's shell, when the machine's own decision stopped the batch on its cap (no room for another task, or live usage past the cap), queued ahead of the ends the stop causes, so before the stop is acted on | `CapReached`: the batch's stop reason and `CostCapReached` error, so nothing is placed after the replay |
| `cancel_requested` | `task`, `at` | `BatchControl.CancelTaskAsync`, for a running task, before it returns and before the task's session is cancelled | `OperatorCancelled`, the same fold as `operator_cancelled` |

`unit` is an addition to the design's payload: a batch can have a token cap and a USD cap, and `spent` and `cap` are
meaningless without saying which.

`overspent` is not written when the batch is halted, and only once, for the first stop of the batch. The fold keeps the
stop reason of an earlier event if there is one. It does not set the machine's `Overspent` flag, which rewrites the
outcome of a task that ends while cancelled by the stop: an `ended` event already carries the rewritten outcome (ADR
0063), and nothing runs after a replay.

A resumed task with `cancel_requested` is pending in the replayed state, so the first look skips it as cancelled by the
operator and it never starts. A task that ended after the cancel keeps its own `ended` event, which the fold applies as
before. A task's over-cap cancel needs no new kind: its `ended` event carries the capped outcome.

`BatchControl` hands its keeper the task's id and whether the task runs. The keeper writes `cancel_requested` for a
running task and `operator_cancelled` for one that had not started. If the write fails the cancel still reaches the
session, and the error reaches the caller.

**Upgrade.** A flow without these kinds replays as before. A rollback to the release before skips them, as it skipped
`operator_cancelled` and `ended` before ADR 0063.

**Secrets.** None: the payloads hold a task id, a time and two figures.

## Consequences

- A batch that stopped on its cap stays stopped after a restart: the tasks that had not started end not started with
  the cap's error, and none is placed.
- An operator's cancel of a running task holds across a restart: the task ends cancelled and is not started again.
- The stop reason after a replay reads "the batch's cap was used up" whichever way the cap stopped the batch before; the
  `overspent` event itself keeps the figure that stopped it.
- A server that stops between the operator's cancel and the write loses nothing the operator was told: the cancel is
  answered only after the write.

## Reopen if

A stop reason other than the cap must survive a restart, or a replay has to tell the two cap stops apart: carry the
reason in the event then.
