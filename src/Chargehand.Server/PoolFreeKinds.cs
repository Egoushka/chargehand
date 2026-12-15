using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Which pool items spend no subscription: the board kinds that read, research or classify run on free models (free-first, ADR 0103) and the window check does not hold them.
/// The kind is the <c>Kind:</c> line the board producer writes into an item's body; an item without one spends the subscription.</summary>
internal static class PoolFreeKinds
{
    private static readonly string[] Names = ["read", "research", "classify"];

    public static bool IsFree(PoolItem item)
    {
        foreach (var line in item.Body.Split('\n'))
            if (line.StartsWith("Kind:", StringComparison.Ordinal))
                return Names.Contains(line[5..].Trim(), StringComparer.Ordinal);
        return false;
    }

    /// <summary>True when the scope has queued items and every one of them is free-model work.</summary>
    public static bool ScopeIsFree(IEnumerable<PoolItem> items)
    {
        var queued = items.Where(i => i.Status == PoolStatus.Queued).ToList();
        return queued.Count > 0 && queued.All(IsFree);
    }
}
