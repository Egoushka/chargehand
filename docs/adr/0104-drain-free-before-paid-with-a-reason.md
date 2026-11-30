# 0104. Drain free models before paid, with a reason on every paid call

- Status: accepted
- Date: 2026-11-30

## Context

ADR 0103 offers a run the free models of its class, but paid calls stayed common. Reading `FreeFirstGate` and `FreeRoute` showed why:
a writing node is never offered a free model; a model that hit its limit was forgotten when the run ended, so every run paid a failed
call to relearn it; a paid call recorded no reason, so nothing could tell a justified one from a missed route; and the brief let the
model answer at length. A deployed profile that lists only one provider also hides the models of every other provider (assumption: the
profile's `free_first.providers` is the cause for those, not code).

## Prior art

Not searched: the rules come from the maintainer's workspace spec (drain free first, 2026-11-30) and this ports them.

## Options

1. Keep the per-run memory and add reasons only. Rejected: the repeated failed calls stay.
2. Remember cooling models in the server's memory, record a reason on every paid call, cap and shrink the output, and write one ledger line per call. **Chosen.**
3. Persist cooldowns on disk. Rejected: a restart forgets one rate limit, which costs one failed call; a file adds a failure mode.

## Decision

Option 2. `FreeCooldown` holds a model that hit a rate limit for `free_first.cooldown_minutes` (default 60). `FreeRoute.OfferAsync` lists every
eligible model graded good then ok for the repository's tier, minus those tried this run and those cooling; when none is left it says
why with a `PaidReasons` value: `grade-no`, `all-exhausted`, `free-failed`, `quality-class` (presets in `free_first.quality_presets`,
default `gate` and `escalate`), `no-free-task`, `work-fence`; `mixed-brief` and `stated:<why>` are accepted for callers that know more.
Employer work and `.devbox` stay fenced, and a private repository sees only private-tier models, as before.
`FreeBrief` appends a line asking for the smallest useful answer with a per-class cap (`free_first.max_output_tokens`, built-in starting
values). `CallLedger` appends one JSON line per model call to `free_first.ledger_file`, with the run id as consumer id and no row without
one; its fields are those of the workspace's `ws models record`.

## Consequences

- Edit (writing) runs still go paid, now with the reason `no-free-task`.
- The brief is a request, not an enforced limit: the runtime is not given a token cap.
- Cooldowns are per server process.

## Reopen if

A runtime port accepts a max-output parameter, or free models become graded for small edits.
