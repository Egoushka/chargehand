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
- Other processes read `GET /v1/prices`. One that cannot reach it fails loudly, or uses the last fetched copy and shows its age; none carries a fallback table. Repos run Egoushka/ci `bin/price-guard` through `scripts/ci-part` (this repo in `scripts/check.sh`); it fails on a model name next to two rate fields.
- `engines` (additive, same file): speech vendors priced per hour and per million audio/text tokens (Soniox, from https://soniox.com/pricing, 2026-12-13). `PriceCatalog` reads `models` only; nytka-server and kiwi read `engines`.
- Refresh: when a provider changes a price, open a PR editing the row, its `as_of` and `source_url`; the number comes from the provider's page, read that day. Rates with no page are not added.

## Consequences

One edit changes every tool's cost. A new provider's models cost UNKNOWN until a row with a source lands. `GET /v1/prices` is the contract other repos depend on (`prices/v1`; additive changes only).

## Reopen if

A price needs a per-account or per-contract rate: that is data per account, not a second table of list prices.

## Amendment 2026-12-13: the table refreshes itself

A table edited by PR meant a new model cost UNKNOWN until someone shipped a release. The seed stays (the offline start, aliases, speech engines), and the server overlays a live datasheet on it (`PriceRefresher`, `PriceDatasheet`, `PriceCatalog.Refresh`).

- Source: a LiteLLM-format datasheet (default the public Bifrost one, `CHARGEHAND_PRICE_DATASHEET` names another, `off` disables). Only a vendor's own model id is read (no `provider/` or region prefix, no cloud version suffix: those are reseller prices) and only a row with its own `source` URL and both token costs; any other model stays UNKNOWN. Each row keeps that `source` as `source_url` and the fetch date as `as_of`. A model with no cache price is billed at its input price.
- Order: a refreshed row replaces the seed row of the same id (keeping its `match` patterns, and its long-prompt tier when the datasheet gives none and agrees on input and output). A seed row the datasheet lacks stays. A row the datasheet stops listing keeps its last price and old `as_of`: a refresh adds or changes, never deletes.
- Rhythm: no fixed interval. The source sends no cache headers, so the wait starts at the time one fetch took, doubles while nothing changes, and settles at the interval that caught a change (a gap longer than the wait asked for is downtime and counts as that wait); a failed fetch keeps the rhythm and doubles the delay, and the only bound is what a platform timer takes (`PriceRefreshSchedule`); it is saved with the last good copy so a restart does not begin again.
- Failure: a fetch that fails or does not parse keeps the last good copy and logs it with its age; `GET /v1/prices` shows `refreshed_at` and `seed_as_of`, so a consumer shows the age and never needs a table of its own. A changed price logs `price-changed`; a model looked up with no row logs once (`price-refresh: no price for model`).
- A zero price for a model that has one is held back (`price-held`); a rate that falls to zero from a positive one, and a new model priced at nothing, are held back the same way; a datasheet with no priced model, or one that fails, times out (twice the delay just waited, which doubles per failure; the first fetch only has the platform timer limit) or is larger than the last good body doubled per failure (or half the process's memory, the first time), counts as a failed fetch and doubles the delay. A model looked up as `provider/id` is priced by its last segment, as the seed's patterns already did, so the vendor's list price applies to a reseller's id; a reseller's own rate is a per-account price (see Reopen if). The datasheet carries no cache price for some vendors; those tokens are billed as input.
- Not done here: writing these as event-log events (the log needs a grant and a schema per type), and the in-container driven sessions, which price from the seed unless they are handed the refreshed table.

## Amendment 2026-12-14: every served row is complete

The datasheet refresh added rows with no `match` and no `cache_write_1h`, and a consumer that checks the row contract rejected the whole table. `GET /v1/prices` now gives every row every field: a row with no patterns matches its own id (`^<escaped id>$`), and a vendor with no 1-hour cache price bills the 1-hour write as the 5-minute write (the same rule as "billed as input" when a vendor has no cache price). The long-prompt tier follows the same rule. The file a process persists to keep refreshed rows stays as the datasheet gave it. `PriceRowContractTests` fails when any served row, seed or refreshed, lacks a field.
