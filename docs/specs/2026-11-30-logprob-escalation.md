# Confidence escalation on token logprobs

- Status: proposed 2026-11-30. Phase 2, item 3 of the compute-quality plan. No GPU, no spend, no real model call.

## Problem

A cheap-tier model sometimes writes a tool call or patch it is unsure of; the gate then fails and a retry costs a round. A low mean token logprob on the turn is a cheap signal to send that turn to the next tier first. Whether it predicts gate failure is not known: this change records the evidence and ships the switch off.

## Provider support (checked 2026-11-30 against current docs)

| Provider (in Bifrost config) | Returns logprobs on chat completions | Source |
|---|---|---|
| Groq | No. Both `logprobs` and `top_logprobs`: "This is not yet supported by any of our models." | https://console.groq.com/docs/api-reference |
| Cerebras | Yes. `logprobs` boolean, `top_logprobs` 0 to 20, response `choices[].logprobs`; no model caveat in the doc | https://inference-docs.cerebras.ai/api-reference/chat-completions |
| Gemini | Native API: yes (`responseLogprobs`, `logprobs` 0 to 20), per-model support UNKNOWN. Its OpenAI-compatible page never mentions logprobs: UNKNOWN there. Bifrost converts Gemini's `logprobsResult` (`core/providers/gemini/chat.go`) | https://aistudio.google.com/api-reference/generate-content , https://aistudio.google.com/docs/openai |
| Mistral | Request body lists `logprobs`, `top_logprobs` (and `prompt_logprobs`); no description and no per-model statement: UNKNOWN which models return them | https://docs.mistral.ai/api/endpoint/chat |
| Cloudflare Workers AI (`gpt-oss-*`) | Not in the documented parameter list; raw schema not read: UNKNOWN | https://developers.cloudflare.com/workers-ai/models/gpt-oss-120b/ |
| OpenRouter (free) | Doc: "refer to the model's provider section"; per model: UNKNOWN | https://openrouter.ai/docs/api-reference/parameters |
| OpenCode Zen free models | UNKNOWN (no doc read) | none |

Bifrost: its chat schema has request `logprobs` / `top_logprobs` and response `BifrostLogProbs`; the Groq, Cerebras and Mistral providers hand chat requests to the shared OpenAI handler (`openai.HandleOpenAIChatCompletionRequest`), so the field is forwarded by code, source read at commit 5ca2ca3 of maximhq/bifrost. The deployed version and a live call: UNKNOWN (no real calls here).

Second unknown: chargehand drives OpenCode, and whether OpenCode surfaces a turn's token logprobs to chargehand is UNKNOWN. So the policy takes the logprobs as an input; no live feed is wired by this PR.

## Design

- `pools.logprob_escalation` (`LogprobSettings`): `enabled` (default false), `mean_below` (default -0.5, a starting value, not measured), `providers` (default `["cerebras"]`: the only row above with a clean yes).
- `LogprobEscalation.Decide(settings, model, tokenLogprobs)`: Skipped when off, when the model's provider is not listed, or when the turn carries no logprobs (silent, nothing recorded); else Escalate if the mean is below `mean_below`, Kept otherwise.
- `LogprobEscalation.Raise(TaskTier, top)`: one tier up through the existing `TaskTier`; `ModelRouter` is untouched (the best-of-N change lands in parallel).
- Run records: `ScoreRecord`s on the task's run id, named `logprob.mean`, `logprob.escalated` (0/1) and `logprob.gate` (1 pass, 0 fail). No new record kind, no schema change.
- `chargehand escalations [run-log.jsonl ...]` prints JSON: `tasks`, `escalated`, `caught` (escalated, gate failed), `unneeded` (escalated, gate passed), `missed` (not escalated, gate failed), `pending`, and per-task `items`.

Choices logged: scores instead of a new run-log record (keeps `RunLogData` and the best-of-N diff clear); Cerebras-only default (Groq documented no; the rest unverified).

## Acceptance checks (machine-run, `dotnet test tests/Chargehand.Modules.Economics.Tests --filter LogprobEscalationTests`)

| # | Check |
|---|---|
| L1 | Mean below threshold escalates; at or above keeps |
| L2 | Off, a provider without logprobs (Groq), a turn with none: skipped |
| L3 | Providers configurable; a non-negative threshold is a profile problem |
| L4 | `Raise` moves one tier, stops at the top |
| L5 | Records pair each verdict with the gate; the report counts caught, unneeded, missed, pending; a skipped turn leaves none |
| L6 | The report is JSON; an empty log reports zero |
| G | `dotnet format --verify-no-changes` and the Economics, Architecture and schema tests pass |

## Reopen if

`escalations` over real runs shows `missed` well above `caught` (the signal does not predict), or OpenCode cannot surface logprobs (then the feed needs a direct provider call).
