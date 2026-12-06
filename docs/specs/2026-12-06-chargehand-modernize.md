# Spec: modernize chargehand's spend (2026-12-06)

Status: reviewed once (design review, approve with changes; changes applied). Public text: no counts, hosts, ids,
prompts or budgets. The raw baseline lives in the gitignored `runs/` and the owner's Langfuse.

## Intent

Chargehand spends model money and turns in ways newer capabilities of the owner's workspace do cheaper. The class: every
place a run pays for a model call, a session turn or a wait that a derived route, a reused result, an event or a smaller
context would avoid. Each slice closes a class; the first makes the rest measurable.

## What the measurement showed

Source: the owner's trace store, gateway spend view and event log, over the fortnight before this spec.

1. Every model call used one paid model. Free-first routing (ADR 0103) and its ledger (ADR 0104, `FreeFirstGate.Record`,
   `CallLedger`) are built and already record a paid reason per paid call. Why no call routed free is unknown. The first
   step is to read the server's call ledger and the run records' free-first notes; if the ledger is empty, the deployed
   profile does not enable free-first and the fix is a config change in the deployment's repository.
2. The review preset dominates spend, although it is read-only. Every call sits under one node, so phase is UNKNOWN; the
   usable label is task class (review, ask, edit), not phase.
3. Cache reads dominate tokens, so turns and context per run are the lever, not the per-token price.
4. Cost per merged issue is UNKNOWN: spans carry no issue or PR key. The cost field is a list price. Chargehand's calls do
   not pass through the gateway, so billed spend and its route are UNKNOWN; the first slice finds the route.
5. Driven sessions (the edit path) are a separate spend, with frequent failures (rate limit, stall, verification, push
   rejected), and their cost carries no issue or outcome key.
6. One day carried about a third of the spend; its cause is unknown.

## Capability map

| Capability | State | Action (slice) |
|---|---|---|
| Free-first routing | built and ledgered; effect not seen | 1: read the ledger, then fix config or code |
| Cheapest model per task class | slots exist, one paid model used | 3: per node, the cheapest model whose eval score holds |
| Subagent model guard | none on the route | 1: small additive change in `TaskRunner.Route` |
| Proof reuse (keyed by tree hash) | not used | 3 and 6: a review cache for repeat reviews of one PR at new heads; test-rerun proof only if measured |
| Admission from live load | memory-based; parallel limits fixed | 5 |
| No-nudge | verify feedback re-enters the writer session (caller in `Orchestrator`, via the general turn submit) | 4, gated on the live cost delta |
| Cheap context per turn | fixed character caps, on continuation and CI-fix goal and body text only, not on review turns | 4: derive from the window; expect no saving on review spend |
| Event-driven waits | 30 s polls in code; code polls cost no tokens | 6, only if measured to cost turns |
| Spend ledger rule | attempts link to outcomes; usage rows and driven sessions do not | 1 |
| Tiered gate | critic disabled; support check on every run | 3: tier by live-derived diff size, or delete the dead config |
| CI-fix sessions | edit runs never route free, so they always pay | 3 |

Fixed constants to replace by derivation: fix rounds, continuations, check retries, concurrent and parallel run limits,
poll intervals, follow-up character caps, and the review preset's own budgets (input tokens, dollar cap, compaction
buffer). The CI-fix attempt cap has no located source: UNKNOWN. Hard cost caps stay until a bound derived from records
exists, with a fallback when there are no records.

## Slices (one PR each, in order)

1. Ledger and reading. Read the call ledger first. Every usage row, run span and driven session carries `issue`, `pr`,
   `task_class`, `outcome` and the ledger's paid reason, and a review run carries the PR it reviewed. New
   `chargehand cost report --since <t>` prints cost per merged issue (including every review of that issue's PR), reviews
   per merged PR, cost by task class and model, driven-session cost, and the free-first reason histogram. It also finds
   the billing route and the cause of the spend spike. A feature file under `context/wired/` declares what the report
   needs; `ws wired` passes.
2. Free-first fix: whatever slice 1 finds (config in the deployment repository, or a code defect), tested with
   `ScriptedRuntime.GenerateFailures`.
3. Cheapest model per task class (review preset first), review reuse for a PR whose reviewed tree is unchanged, tiered
   gate, free routing for CI-fix sessions.
4. Context and no-nudge, gated on the live cost delta (a new session loses the cache; larger caps raise cost).
5. Derived limits, with fallbacks.
6. Only if slice 1 data justifies it: test-rerun proof, event-driven waits.

## Acceptance checks (machine-run)

- A1 ledger: `chargehand cost report --since <deploy time> --json` shows zero runs with `issue`, `pr`, `task_class` or
  `outcome` UNKNOWN, among runs where the field applies; runs with no PR by nature (an ask, a review of an outside PR) are
  `not_applicable`, counted separately. Fails on any UNKNOWN.
- A2 live headline: cost per merged issue over a window after each slice's deploy against an equal window before, from
  the slice-1 report. Pass when the after median is below the before median by more than the before window's bootstrap
  interval (derive: from the before window's own spread). No constant.
- A2b replay: `chargehand cost replay --set <file>` replays runs whose PR is verified merged on the before and after
  builds. A replay costs about twice the set size in real runs; that spend is recorded against this result. The set size
  is derived from the observed spread until the interval is narrower than the expected gain. A replay stands in for A2
  when traffic is too thin.
- A3 free-first: every paid call whose class was free-eligible carries a reason (`free_failed` or `all_exhausted`), and
  the free share is reported against the share before the change.
- A4 no fixed limits: for each replaced constant, a test feeds two different record sets and asserts the derived value
  changes, and that it falls back safely with no records.
- A5 quality: the eval score on the replay set is not lower than before by more than the before arm's own spread.
- A6 live: after the last slice deploys, one real agent-ready issue runs end to end; the report's cost for it is shown
  next to the A2 before median (a single run is evidence, not a pass condition).
- Each slice: `scripts/check.sh` per the devbox rule in CLAUDE.md, architecture tests, guide-claims check.

## Out of scope

Prompt task content, the OpenCode contract, schema changes beyond additive ones.

## Risks

- Billed spend may differ from the list-price field; the report shows both once the route is known.
- Less context or fresh sessions can lower success or lose the cache and raise cost; A2 and A5 gate slices 3 to 5.
- Run records live on the server; the report reads them there.
