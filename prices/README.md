# Model prices

`models.json` is the one price table (ADR 0110): USD per million tokens, a source URL and a date on every row. Served at `GET /v1/prices`.

The server refreshes the table by itself (ADR 0110, amendment): it reads a LiteLLM-format datasheet (`CHARGEHAND_PRICE_DATASHEET`, default the public Bifrost one; `off` keeps only this file), keeps each row's own vendor `source` URL and the fetch date as `as_of`, and overlays it on this file. A new model is priced without a PR or a release. `GET /v1/prices` carries `refreshed_at` (null until the first refresh) and `seed_as_of`, so a reader shows the age. A failed fetch keeps the last good copy and writes a `price-refresh: kept the previous prices` line; a changed price writes `price-changed`; a model with no price writes `price-refresh: no price for model` (unknown cost, never free).

Edit this file only for what a datasheet cannot say: aliases (`opus`, `sonnet[1m]`), the `match` patterns, `engines` (speech vendors), and a price while the datasheet is wrong (the datasheet wins where both have a row, so fix it at the source or drop the row). Run `dotnet test tests/Chargehand.Tests --filter PriceCatalog`. No page, no row.
Never copy a number into another repo; read the route.
