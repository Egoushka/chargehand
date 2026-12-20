# The owner's control of the pool

- Status: accepted 2026-12-20 (board item "finish and use the pool").

## Problem

The pool queues and starts work by itself, and the owner has no way to stop it, slow it, skip an area or start one early. The pool screen of the console (slice 2)
needs those controls from the server first.

## Design

All state lives in `pool.db` (schema version 7): one `control` row (`paused`, `ration_percent`), a `holds` table of (repository, area), and a `control_log` of every change with who, when, old and new value. A change
that does not alter a setting writes no log line.

- Pause: `PauseCheck`, a global check. While paused no worker starts and queued items carry the reason `paused`.
- Ration: `RationCheck`, a global check. A ration is a percentage of the host's cores, each worker counting as one core, rounded down; at or above it no new worker starts (reason `ration`). A ration of
  `null` is auto: no cap here, the capacity check derives the room from the live host.
- Hold: an area with a row in `holds` is skipped by every start path and its queued items carry `held by owner`. An item queued into a held area gets the reason at insert (a trigger). Release removes the row and clears that reason, and works even when every item of the area has since been cancelled; it answers 404 only when the area has neither a hold nor a queued item.
- Priority: set per area (every queued item of it) or per item, 0 to 100.
- Run now: lifts a hold and starts the area's worker past every check. Only the starter's own refusal (an account's dollar cap, an unreadable checkout) and a repository that already has a live worker stand.

Endpoints, owner key only (an account or run key gets 403; the pool off gets 404): `GET` and `PUT /v1/pool/control`; `POST /v1/pool/scopes/hold|release|priority|run-now` with `{"repository", "area"}`
in the body (areas contain slashes); `PUT /v1/pool/items/{key}/priority`. `ration_percent` is absent from the read while the ration is auto.

## Acceptance

- `dotnet test tests/Chargehand.Modules.Pool.Tests --filter PoolControlTests` and `dotnet test tests/Chargehand.Tests --filter PoolControlDoorTests` pass.
- `scripts/check.sh` exits 0.
