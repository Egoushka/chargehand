# 0110. One price table

- Status: accepted
- Date: 2026-12-13

## Context

Model prices lived in several places, each kept by hand: the orchestrator's profile `prices` (gitignored, per machine), wheelhouse `packages/protocol/src/prices.ts`, the feed-eater FactGold bench, Synapse `bench.py`. Measured on 2026-12-13 against the provider's list page (https://platform.claude.com/docs/en/about-claude/pricing): wheelhouse priced Fable at 10/50 (the 5.1 price; 5.2 is 8/40), Sonnet cache reads at 0.2 (5.5 is 0.1) and every Opus 4 at 5/25 (Opus 4 and 4.1 are 15/75). The same task cost a different amount in each tool.

## Prior art

Query: "price table model cost per token" (brickyard `find`, `dups`, `git grep` across `personal/`). Coverage: hit. The orchestrator held the only typed implementation (`PriceTable`); the others were literals.

## Options

1. Keep a copy per consumer and sync by hand: what failed.
2. A shared package: forces C#, TypeScript and Python consumers to link one language.
3. One data file served over HTTP, read by every consumer: no linking, any language.

## Decision

Option 3. `prices/models.json` in this repo is the one table, embedded in `Chargehand.Modules.Ledger` (`PriceCatalog`) and served as-is at `GET /v1/prices`.

- Row: `id`, `match` (case-insensitive regexes searched in the model id; first row wins), `input`, `output`, `cache_write` (5 minute), `cache_write_1h`, `cache_read` (USD per million tokens), optional `long_prompt` (rates above a prompt size), `source_url`, `as_of`. A row without `source_url` and `as_of` is refused on load. A model with no row is UNKNOWN cost, never free and never guessed.
- The profile `prices` key is deprecated: ignored on load with a warning. Chargehand's token counts carry no cache TTL, so it prices cache writes at `cache_write`; a consumer that sees the TTL (wheelhouse reads the CLI's usage) picks `cache_write_1h` from the same row.
- Other processes read `GET /v1/prices`. One that cannot reach it fails loudly, or uses the last fetched copy and shows its age; none carries a fallback table. Repos run `scripts/price-guard.py` (this repo in `scripts/check.sh`); it fails on a model name next to two rate fields.
- `engines` (additive, same file): speech vendors priced per hour and per million audio/text tokens (Soniox, from https://soniox.com/pricing, 2026-12-13). `PriceCatalog` reads `models` only; nytka-server and kiwi read `engines`.
- Refresh: when a provider changes a price, open a PR editing the row, its `as_of` and `source_url`; the number comes from the provider's page, read that day. Rates with no page are not added.

## Consequences

One edit changes every tool's cost. A new provider's models cost UNKNOWN until a row with a source lands. `GET /v1/prices` is the contract other repos depend on (`prices/v1`; additive changes only).

## Reopen if

A price needs a per-account or per-contract rate: that is data per account, not a second table of list prices.
