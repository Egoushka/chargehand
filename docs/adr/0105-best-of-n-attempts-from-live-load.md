# 0105. Best-of-N attempts come from live load, never a constant

- Status: accepted
- Date: 2026-12-07

## Context

The best-of-N spec (`docs/specs/2026-11-30-best-of-n.md`) started with N of 3 as "a starting value". The owner's rule is that no design carries a fixed limit:
it is derived at run time from the live situation. The box is shared (a load average several times the processor count was seen while building this), so a
fixed N would pile attempts onto a loaded machine.

## Options

1. A constant N in options: simple, breaks the rule.
2. N from the load governor (ADR 0103 follow-up, `ILoadGovernor`): the same signal that admits tasks, with queued CI as one more probe.
3. A separate admission path for attempts: a second source of truth for load.

## Decision

Option 2. Attempt 1 runs on the task's own admitted slot. Each extra attempt asks the batch's governor (`TryStartAsync(serving: false)`) and the first hold ends
the count. The upper bound is the number of free private-tier models (data from the owner's model policy). Every admitted extra is released with `Ended()`
when the attempts finish, also on a throw. Queued CI is a `DelegateLoadProbe` a host adds to the governor's probes.

## Consequences

N differs per task and is recorded in `BestOfNRecord.N`. On a loaded box N is 1: the task still runs, with no best-of-N benefit. The queued-CI probe has no
source yet in this repository (UNKNOWN until a host supplies one); the governor ignores a probe that cannot answer.

## Reopen if

A measured pass rate shows attempts past some count never win, or the governor's readings lag so far that extras overshoot the load.
