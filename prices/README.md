# Model prices

`models.json` is the one price table (ADR 0110): USD per million tokens, a source URL and a date on every row. Served at `GET /v1/prices`.

Refresh when a provider changes a price: read the provider's price page that day, edit the row's numbers, `as_of` and `source_url` in a PR, run `dotnet test tests/Chargehand.Tests --filter PriceCatalog`. No page, no row: the model's cost stays UNKNOWN.
Never copy a number into another repo; read the route.
