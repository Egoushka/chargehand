using Chargehand.Modules.Economics.Api;

namespace Chargehand.Server;

/// <summary>What <c>GET /v1/route</c> answers (route/v1): the budget router's decision for one call, taken from nothing and counted nowhere. <paramref name="Decision"/> is
/// <c>choice</c> (run on <paramref name="Model"/> from <paramref name="Pool"/>), <c>wait</c> (every pool is out until <paramref name="Until"/>), <c>blocked</c> (no pool pays for a model that may see the data) or
/// <c>off</c> (the profile has no pools block, so the caller keeps its own model).</summary>
public sealed record RouteBody(string ContractVersion, DateTimeOffset GeneratedAt, string Decision, string Kind, string? Size, string DataClass, string? Tier, string? Pool, string? Model,
    decimal? RoomUsd, string? Warning, DateTimeOffset? Until, IReadOnlyList<RouteStanding>? Standings);

/// <summary>One pool's standing in a wait: why it cannot take the call now.</summary>
public sealed record RouteStanding(string Pool, bool HasRoom, string? Why, DateTimeOffset? Refill);

/// <summary>The one door to the budget router (ADR 0095) for every launcher that routes a call: the same <see cref="PoolRouting"/> the runs use, so there is one router and its refusals are shared. Owner only.</summary>
internal static class ConsoleRoute
{
    public const string Contract = "route/v1";

    public static bool TryClass(string? raw, out DataClass dataClass)
    {
        dataClass = DataClass.Restricted;
        switch (raw)
        {
            case null or "" or "restricted":
                return true;
            case "public":
                dataClass = DataClass.Public;
                return true;
            case "owner_private":
                dataClass = DataClass.OwnerPrivate;
                return true;
            default:
                return false;
        }
    }

    public static async Task<RouteBody> BuildAsync(ConsoleContext c, string kind, string? size, DataClass dataClass, CancellationToken ct)
    {
        var name = dataClass switch { DataClass.Public => "public", DataClass.OwnerPrivate => "owner_private", _ => "restricted" };
        var size1 = string.IsNullOrEmpty(size) ? null : size;
        if (c.Profile?.Pools is not { Enabled: true } pools)
            return new(Contract, c.Now, "off", kind, size1, name, null, null, null, null, null, null, null);
        var routing = c.Driven?.Routing ?? new PoolRouting(pools, c.Log);
        return await routing.DecideAsync(kind, size1, dataClass, ct).ConfigureAwait(false) switch
        {
            RouteChoice choice => new(Contract, c.Now, "choice", kind, size1, name, choice.Tier, choice.Pool, choice.Model, choice.RoomUsd, choice.Warning, null, null),
            RouteWait wait => new(Contract, c.Now, "wait", kind, size1, name, wait.Tier, null, null, null, null, wait.Until,
                [.. wait.Standings.Select(s => new RouteStanding(s.Pool, s.HasRoom, s.Why, s.Refill))]),
            RouteBlocked blocked => new(Contract, c.Now, "blocked", kind, size1, name, blocked.Tier, null, null, null, null, null, null),
            _ => new(Contract, c.Now, "off", kind, size1, name, null, null, null, null, null, null, null),
        };
    }
}
