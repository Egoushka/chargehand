# Spec: modernize chargehand's spend (2026-12-06)

Status: draft, awaiting design review. Public text: no hosts, ids, prompts or budgets. Raw baseline numbers live in the
gitignored `runs/` and the owner's Langfuse, never here.

## Intent

Chargehand spends model money and turns in ways newer workspace capabilities already do cheaper. The class: every
place a run pays for a model call, a session turn or a wait that a derived route, a cached proof, an event or a smaller
context would avoid. Fixing one call site is not the goal; each slice below closes a class, and the first slice makes the
rest measurable.

## What the 14-day measurement showed (2026-11-22 to 2026-12-06)

Source: the owner's Langfuse `chargehand.*` spans, Bifrost `lab spend`, `bin/events.py` (baseline file kept in `scratch/`).

1. All 11,623 model calls were one paid model. Free-first routing (ADR 0103) is built, yet no call in the window went to
   a free or cheaper model. Why is unknown; slice 1 finds out.
2. 96% of the cost is the `review` preset's `worker` node; every call sits under one node name, so phase is UNKNOWN.
3. Cache reads dominate tokens (about 9 calls per run, tens of thousands of cached tokens per call); turns and context per
   run are the lever, not price per token.
4. Cost per merged issue is UNKNOWN: spans carry no PR or issue key. The cost field is list price; the gateway bills far
   less for the same model, so billed spend is UNKNOWN until the route is confirmed.
5. 5% of cost is runs that did not complete; driven tasks fail often (rate limit, stall, verification, push rejected).

## Capability map (each: uses / partly / does not, then the action)

| Capability | State | Action (slice) |
|---|---|---|
| Free-first routing, D-308 | built, effect not seen in records | 1: find why no call routed free; add `paid_reason` to the record |
| Haiku/Sonnet/Opus by phase | slots exist, one paid model used | 3: route mechanical nodes to the cheapest model whose eval score holds |
| Proof store (`ws prove`) | not used | 6: measure identical-tree test reruns first; build only if the share is non-zero |
| Admission from live load | memory-based; parallel limits fixed | 5: derive limits and poll interval from live headroom |
| No-nudge (workspace#1865) | one live nudge (verify feedback re-enters the writer session) | 4: emit as event, next fix round is a new session |
| Cheap context per turn | fixed character caps on follow-ups | 4: derive caps from the session window |
| Event-bus waits | 30 s polls in code | 6: code polls cost no tokens; do only if measured to cost turns |
| Spend ledger rule | attempts link to outcomes; usage rows do not | 1: outcome, phase and paid_reason on every usage row |
| Tiered gate, D-188 | critic disabled; support check on every run | 3: tier by live-derived diff size, or delete the dead critic config |

Fixed constants to replace by live derivation (owner rule): fix rounds, continuations, check retries, concurrent and
parallel run limits, poll intervals, follow-up character caps. The CI-fix attempt cap has no located source: UNKNOWN.

## Slices (one PR each, in order)

1. Ledger. Every usage row and run span carries `issue`, `pr`, `phase`, `outcome`, `paid_reason`. New
   `chargehand cost report --since <t>` prints cost per merged issue, per phase and per model from the records.
   Also reports why free-first did not route (reason histogram).
2. Free-first fix, whatever slice 1 finds (config in the deployment repo or a code defect), with a test using
   `ScriptedRuntime.GenerateFailures`.
3. Model per phase and tiered gate: cheapest model that holds the eval score per node; gate tier from diff size.
4. Context and no-nudge: caps derived from the window; verify failure becomes a run event, the next round a new session.
5. Derived limits: replace the fixed constants above with values computed from the run records (rounds past runs needed
   to succeed, live host headroom).
6. Only if slice 1 data justifies it: proof reuse for identical trees; event-driven CI waits.

## Acceptance checks (machine-run)

- A1 (ledger): `chargehand cost report --since <deploy time> --json` shows zero runs with `pr`, `phase` or `outcome`
  UNKNOWN among runs started after the deploy. Fails if any is missing.
- A2 (headline): `chargehand cost replay --set <file>` runs the replay set (recent merged-issue runs, listed by the owner's
  records, not committed) on the before build and the after build and prints median cost per merged issue for each.
  Pass when the after median is below the before median by more than the spread of the before arm (bootstrap 95% interval
  over the set). The threshold is computed from the data; no constant.
- A3 (free-first): after slice 2, the share of calls routed free is above zero on a replay set where a free model is
  eligible, and `paid_reason` explains every paid call.
- A4 (no fixed limits): a test greps the listed constants and fails if any remains a literal.
- A5 (quality guard): the eval score of the after build on the replay set is not below the before build's by more than the
  before arm's own run-to-run spread.
- A6 (live): after deploy, one real agent-ready issue runs end to end; `cost report` shows its cost per merged issue and
  compares it with the A2 before median.
- Every slice: `scripts/check.sh` per the devbox rule in CLAUDE.md, architecture tests, guide-claims check.

## Out of scope

Changing prompts' task content, the OpenCode contract, or schemas below an additive change.

## Risks

- Billed spend may differ from the list-price field; slice 1 reconciles both and A2 reports both.
- Reducing context can lower success; A5 is the guard.
- Run records live on the server; the cost report must read them there, not via the owner's laptop.
