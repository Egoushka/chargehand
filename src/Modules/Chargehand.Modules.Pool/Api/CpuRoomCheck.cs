using System.Globalization;
using System.Linq;
using Chargehand.Kernel;

namespace Chargehand.Modules.Pool.Api;

/// <summary>Holds a scope whose kind needs more cores than are free right now: room = cores - (the one-minute load average + the width of leases this check granted that
/// <paramref name="load"/> has not shown moving yet) (issue #1193; the load gate's own rule). A kind with no measured width (the default) holds no CPU room at all — it is
/// bound by something other than this box's cores — so it is never held here, matching "a worker blocked on network or CI holds no CPU room".</summary>
public sealed class CpuRoomCheck(ILoadProbe load, WorkerKindProfiles profiles, TimeProvider? time = null, TimeSpan? leaseWindow = null) : IPoolCheck
{
    /// <summary>How long a granted lease still counts before <paramref name="load"/> is trusted to have caught up with it (a starting value).</summary>
    public static readonly TimeSpan DefaultLeaseWindow = TimeSpan.FromSeconds(75);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _leaseWindow = leaseWindow ?? DefaultLeaseWindow;
    private readonly Lock _gate = new();
    private readonly List<(double Width, DateTimeOffset At)> _leases = [];

    public string Name => "cpu";

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        var width = profiles.Of(scope.Area).Width;
        if (width <= 0)
            return null;
        if (await load.ReadAsync(ct).ConfigureAwait(false) is not { } reading)
            return null;
        var now = _time.GetUtcNow();
        double leased;
        lock (_gate)
        {
            _leases.RemoveAll(l => now - l.At > _leaseWindow);
            leased = _leases.Sum(l => l.Width);
        }
        var room = reading.Capacity - reading.Used - leased;
        if (room < width)
            return string.Create(CultureInfo.InvariantCulture, $"{room:0.00} of {reading.Capacity:0.##} cores free; {scope.Area} needs {width:0.##}");
        lock (_gate)
            _leases.Add((width, now));
        return null;
    }
}
