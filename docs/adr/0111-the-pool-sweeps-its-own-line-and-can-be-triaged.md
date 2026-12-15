# 0111. The sweep feeds the pool at the pool's pace; the queue can be triaged

- Status: accepted
- Date: 2026-12-15

## Context

The sweep (ADR 0101) queues every Ready issue into the pool (ADR 0099). The pool runs one worker at a time while the subscription window throttle holds (`PoolWindowCheck`), so the line only grew: 340 items were queued and 99 of the 281 sweep items were for issues already closed. Nothing took a closed issue's item out: `IssueOpenCheck` retired them only when their scope was about to start, and a scope behind the throttle never starts. The retirement landed meanwhile as `PoolSweep` (#1315), which runs every pool tick before the checks; this ADR relies on it. Nothing showed the owner what the line held or why it did not move.

Evidence: the queue and the closed count above are the owner's report of 2026-12-15; this ADR does not re-measure them.

## Prior art

Not searched: the change applies the pool's own records to its own queue.

## Options

1. Raise the pool's throughput. Out of scope: the throttle is the subscription's, and `PoolWindowCheck` keeps its meaning.
2. Cap the queue at a number. Rejected: any number is wrong for some day, and the repository forbids fixed limits.
3. Let the sweep retire what is closed, add only what the pool can drain, and give the owner a read of the queue. Chosen.

## Decision

1. **Retire.** Not built here: `PoolSweep` (#1315) cancels a queued item whose issue is closed, whichever scope holds it and whether or not the throttle holds, with reason `issue closed`; `PoolSweepTests` covers a sweep item for a closed issue and for an open one. An unreadable repository retires nothing.
2. **Backpressure.** At the start of a sweep the room is `ceil(finished × interval / span) − queued`, never below 0:
   - `queued` is the queued sweep items now;
   - `finished` is the sweep items that ended, not cancelled and not retired, and `span` runs from the first of them to now, never shorter than one interval, so a short history is not stretched into a high rate;
   - `interval` is the mean gap between the schedule's slots over its seven-day cycle (`SweepAdmission.Interval`; the seven days is the cycle of the `days` setting, not a tuning value).

   A Ready issue past the room is not queued; its verdict stays cached, so a later sweep admits it without a sort. With nothing finished, or a schedule with fewer than two slots, there is no pace to read and every open Ready issue is admitted. Rounding up keeps one place open while the pool finishes anything.
3. **Triage.** `GET /v1/pool/triage` (owner only) returns the queued items grouped by repository and area, with count, oldest enqueue time and age, and titles that repeat; the hold counts by check name; and `window`: whether `PoolWindowCheck` holds now and its reason text. An area that ends in a number (`issue-412`) groups under its stem (`issue`): the sweep gives each issue its own area, and one group per issue would be the queue again. `ws pool triage` reads it.

   The same answer carries `idle`: why nothing starts, from live data. `reason` is `empty`, `window` (the window holds the next scope), the name of the check holding most queued items, `scope busy`, or `none`; `running` lists the live workers' scope and age; `next` is the first scope in `StartableAsync` order with its highest queued priority. `window` adds the limiting window's name (`source`), the share left, its reset time, the workers it allows and the burn per worker-hour. These are shares of the provider's window, not dollars: the pool's data holds no dollar figure for a subscription, so none is reported.

`PoolWindowCheck` is unchanged apart from being registered once (`WindowCheck` in `PoolRegistration`), so the route reads the same check the pool uses.

## Consequences

- A closed issue's item leaves the line on the next pool tick, even while the throttle holds (#1315).
- The sweep line follows the measured pace; a pool that has stopped finishing admits at most one item at a time.
- The pace is an average since the first finish, so a pace that has recently fallen takes a while to show; the queued count still bounds the line.
- A manual-only sweep (no schedule slots) is not slowed.
- The hold text is read live from the forecast; hold counts come from the check name the store writes on queued items.

## Reopen if

The averaged pace admits too much or too little in practice (use a trailing span instead), or the pool gains a second source that needs the same retirement.
