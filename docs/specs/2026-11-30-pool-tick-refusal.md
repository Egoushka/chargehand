# The pool tick stops retrying scopes behind a repeated refusal

- Status: accepted 2026-11-30.

## Problem

`chargehand` averages 1.38 cores over 7 days (VictoriaMetrics `rate(container_cpu_usage_seconds_total{name="chargehand"}[5m])`, flat, not bursty) with 10-21 GB/min of
allocation. The pool holds 116 queued scopes (`pool.db`, `items`). `TaskPool.TickAsync` tried every scope each 30 s tick; each try is a
`git fetch` (failing on the read-only checkouts, about 0.75 warnings/s in `lab logs`), a worker claim and release in SQLite, and the admission read of the run log. While the account's daily
cap refuses, every scope gets the same refusal, so the queue length set a standing load.

## Design

In one tick, a starter refusal with the same words for a second scope of the same repository ends the tries on that repository; the same words for a scope of another repository end the tick (the
cause is the account's, not a scope's). Scopes not tried stay queued and are tried at the next tick. No constant: the stop comes from what the starter said.

## Acceptance

- `dotnet test tests/Chargehand.Modules.Pool.Tests` passes, including `A_refusal_that_repeats_for_another_repository_is_not_tried_on_the_scopes_behind` (9 scopes in 3 repositories, 3 tries) and
  `A_refusal_of_one_repository_leaves_the_others_to_start`.
- After deploy, `avg_over_time(rate(container_cpu_usage_seconds_total{name="chargehand"}[5m])[6h:5m])` on VictoriaMetrics is below 1.38 (the 7-day baseline), and `lab logs chargehand --since 1h --grep "could not fetch"`
  counts far fewer lines than the 8638 of the 6 h before.
