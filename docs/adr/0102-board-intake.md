# 0102. Board intake

- Status: accepted
- Date: 2026-11-30

## Context

Intake reads GitHub labels (ADR 0051) only; the Plane adapter (ADR 0067) was removed. The owner's approved work lives on the work board: 382 approved items sat in the inbox with none active, because nothing claimed them (assumption from the one-system spec, step 8). The board daemon has a key kind `intake` that sees items with a work kind and may list, show, claim, post and move to `review` only.

## Prior art

Not searched: the design is the existing GitHub and Plane intake shape on a different source.

- Query: none
- Coverage: miss
- Facts: none

## Options

1. A board adapter in `Chargehand.Automation`, modelled on the Plane intake — same poll, state file and caps; no new service.
2. A script outside chargehand that claims items and calls `chargehand run` — a second place that decides spend.
3. Webhooks from the board — chargehand has no inbound intake path; polling is the established model.

## Decision

Option 1. `automation.board` in the profile. Items in `planned` or `inbox` with a work kind, a check and a repository under an allowed root are taken one per poll. The claim comes first: it is the board's lock and it refuses an overlap with another owner's lane before any money is spent. A claimed item whose batch did not start is started at the next poll without a second claim. A finished pull request is posted and the item moves to `review`; a failed or lost batch is posted and the item stays `active`, since the intake key cannot move it elsewhere. Pacing is the running count, an hourly start brake and the 1-minute load per CPU; there is no daily start cap (ADR 0081), spend is bounded by the automation account. The key is read from `key_file` at each call.

## Consequences

- Items with no resolvable repository path are never claimed; they are logged once.
- A failed item stays `active` on the board until a person moves it.
- Intake sources' pause switches do not cover the board yet.

## Reopen if

The board's intake key gains more moves (a failed state), or a second board source appears.
