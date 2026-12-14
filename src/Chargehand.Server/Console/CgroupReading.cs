using System.Text.Json;

namespace Chargehand.Server;

/// <summary>The caller's own container memory, sent with a lease ask because chargehand cannot read another container's cgroup: what it uses (its <c>memory.current</c> less the cache the kernel can reclaim,
/// the caller's to work out) and its <c>memory.max</c>. The box can show room while the container is at its ceiling, and the container is what kills the process.</summary>
internal sealed record CgroupReading(long UsedBytes, long MaxBytes)
{
    private const long Mib = 1_048_576;

    /// <summary>MiB the container can still take: its maximum less the reserve (the same one the box keeps), what it uses and <paramref name="pendingMb"/>, the memory the leases taken against it have yet to grow into.
    /// A request fits when it is no more than this, so no fixed share of the maximum is assumed: the bound moves with the request.</summary>
    public long RoomMb(int reserveMb, int pendingMb) => (MaxBytes - UsedBytes) / Mib - reserveMb - pendingMb;

    /// <summary>The <c>cgroup</c> object of a lease ask, or null when it is absent; a malformed one adds to <paramref name="problems"/>.</summary>
    public static CgroupReading? Read(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty("cgroup", out var v) || v.ValueKind == JsonValueKind.Null)
            return null;
        if (v.ValueKind == JsonValueKind.Object && Bytes(v, "used_bytes") is { } used and >= 0 && Bytes(v, "max_bytes") is { } max and > 0)
            return new CgroupReading(used, max);
        problems.Add("cgroup is {\"used_bytes\": whole number of at least 0, \"max_bytes\": whole number above 0}");
        return null;
    }

    /// <summary>The reading of a peek, from <c>cgroup_used</c> and <c>cgroup_max</c> (bytes) in the query: null with no problem when neither is given, a problem text when one is missing or not a number.</summary>
    public static string? FromQuery(Microsoft.AspNetCore.Http.IQueryCollection query, out CgroupReading? reading)
    {
        reading = null;
        var hasUsed = query.TryGetValue("cgroup_used", out var used);
        var hasMax = query.TryGetValue("cgroup_max", out var max);
        if (!hasUsed && !hasMax)
            return null;
        if (long.TryParse(used.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var u)
            && long.TryParse(max.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) && m > 0)
        {
            reading = new CgroupReading(u, m);
            return null;
        }
        return "cgroup_used and cgroup_max are both whole numbers of bytes, and cgroup_max is above 0";
    }

    private static long? Bytes(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
}
