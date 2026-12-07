# 0106. Unfinished runs are bounded by live memory, never a count

- Status: accepted
- Date: 2026-12-07

## Context

`RunService.MaxUnfinished` was 10: the 11th top-level run got HTTP 429. The owner's rule is that no design carries a fixed limit; ADR 0103 and its follow-up
moved run concurrency to `ILoadGovernor`. A queued run costs a record and a task, not a model call, so a count says nothing about what the server can hold:
what runs out is the memory of the process.

## Options

1. Keep a constant, raise it: still a fixed limit.
2. Ask `ILoadGovernor`: it measures CPU load and admits starts; a queued run is not a start, and a held run would block the very queue it governs.
3. Derive the bound from the process memory against its limit (`IMemoryProbe`), with a fallback from the runs actually finished when no probe answers.

## Decision

Option 3. `RoomBound.Derive` (`src/Shared/Chargehand.Kernel/RoomBound.cs`): the runs held now plus the free memory divided by what a held run costs on average
(working set divided by held runs plus one). `ProcessMemoryProbe` reads the working set against the runtime's available memory, which is the container limit
when there is one. With no reading the bound is the runs this process has finished, plus those held, plus one: a fresh server takes the first run, and one that
has cleared runs may queue as many again. A run is refused (429, `RunService.NoRoom`) when the top-level runs held reach the bound; a session's research and
review runs are never refused. `GET /v1/overview` reports the bound as `max_unfinished` (additive: a number from this version on). `NoFixedLimitsTests` fails
on any integer constant named for unfinished runs.

## Consequences

The bound moves with the box. Count-then-start is still not atomic, so two racing calls can pass by one. On a host with no limit the bound is large and
the working set is what ends it. The old "10 unfinished" text is gone from the guide.
