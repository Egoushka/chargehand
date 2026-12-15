# 0112. Rule rows in the worker's prompt chain

- Status: accepted
- Date: 2026-12-15

## Context

Instructions for agents are moving into rows (the agent-checks `rule` kind: `id`, `text`, `scope`, `why`, `source`, `enforced_by`). A run should show which rules its worker was under, the way the prompt chain already shows which prompt blocks it was under (ADR 0007).

## Decision

- The profile gains `rules_file`, a path to a TOML file of `[[rule]]` rows. No path: nothing changes, the instructions and the chain are what they were.
- `RuleSet` (`Chargehand.Modules.Research.Api`) reads the rows on every run, so an edit reaches the next run without a restart. A hand-written reader (`RuleToml`) covers the subset the rows use, so there is no reflection and no new package under Native AOT.
- The request context gains an optional `paths`: repository-relative paths the task touches (additive to `request/v1`). A rule with no scope always applies; a rule whose `scope.paths` has a glob matching a task path applies. A scope of `commands` alone says what a worker runs, which a task's paths cannot tell, so paths do not select it. Globs: `*` and `?` stay in one directory name, `**` crosses directories, no slash means a match against the whole path.
- The selected rules go to the worker as one instruction, `chargehand-rules`, one `- [id] text` line each, and join the chain as `rule/<id>` blocks of source `runtime`, version `1`, hashed over the rule text. No schema change: `prompt_chain` already holds blocks of that source. The instruction is part of the instructions hash, so siblings of one run still fork from the same instructions (ADR 0010).
- A rules file that is missing or does not parse fails the run with a hint. Reading it as empty would send a worker out without rules and show no sign.

## Consequences

A run's result lists the rule ids its worker received. Whether a worker followed them is a separate check. A caller that sends no `context.paths` gets only the rules with no scope.
