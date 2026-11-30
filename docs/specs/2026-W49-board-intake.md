# Board intake (one-system step 8)

chargehand takes approved board items without the owner (ADR 0102).

## Acceptance (machine-run)

1. `dotnet test tests/Chargehand.Tests --filter "FullyQualifiedName~BoardIntakeTests|FullyQualifiedName~BoardHostTests"` passes: claim, start with the item's checks as acceptance, post, review, caps, retry after a refused claim or start, once across a restart.
2. `dotnet format --verify-no-changes` exits 0.
3. Live on the server host: `wh board ls --state active` lists an item whose owner is `intake` within one poll cycle of enabling `automation.board`.
