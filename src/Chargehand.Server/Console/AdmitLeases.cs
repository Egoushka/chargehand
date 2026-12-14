using System.Security.Cryptography;

namespace Chargehand.Server;

/// <summary>A claim on a share of the box: cores and memory held for a caller that has been admitted and whose process may not show in the host's load or free memory yet.</summary>
/// <param name="Class">The caller's own class (interactive, build, test, heavy); echoed, and the key of the observed silences that set its expiry.</param>
/// <param name="RssMb">Measured resident memory the caller reported; null until it reports one.</param>
internal sealed record AdmitLease(string Id, string Class, string? Holder, int Cores, int RequestMb, int? RssMb, long? Pid, DateTimeOffset Acquired, DateTimeOffset Seen, TimeSpan Ttl)
{
    public DateTimeOffset ExpiresAt => Seen + Ttl;

    /// <summary>Memory the lease still has to grow into: what it asked for less what it measures now. A lease with no measurement counts in full.</summary>
    public int PendingMb => Math.Max(0, RequestMb - (RssMb ?? 0));
}

/// <summary>The claims behind <c>POST /v1/admit/leases</c>: one count for every agent launcher on the box. A lease lives until its holder releases it or stays silent past its expiry, so a caller that
/// died decays by itself. Held in memory: a restart of the server forgets them, and a holder that then renews or releases an unknown id is told so and asks again.</summary>
internal sealed class AdmitLeases(TimeProvider? clock = null)
{
    // derive: the host's load figure is a one-minute average, so a process started now is not fully seen by it for that long; a lease must cover at least that gap.
    internal static readonly TimeSpan LoadWindow = TimeSpan.FromSeconds(60);

    private readonly object _lock = new();
    private readonly Dictionary<string, AdmitLease> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeSpan> _silence = new(StringComparer.Ordinal);

    /// <summary>Askers take this one at a time: each sees the claims of those before it, which is the whole point of a lease.</summary>
    public SemaphoreSlim Claiming { get; } = new(1, 1);

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public IReadOnlyList<AdmitLease> Live()
    {
        lock (_lock)
        {
            Sweep();
            return [.. _held.Values.OrderBy(l => l.Acquired).ThenBy(l => l.Id, StringComparer.Ordinal)];
        }
    }

    /// <summary>How long a lease of this class lives without a sign of its holder: the caller's own word, else twice the longest silence seen between two signs of a lease of the class, never less than the load window.</summary>
    public TimeSpan TtlFor(string kind, TimeSpan? asked)
    {
        lock (_lock)
            return asked ?? (_silence.TryGetValue(kind, out var longest) ? TimeSpan.FromTicks(Math.Max(LoadWindow.Ticks, longest.Ticks * 2)) : LoadWindow);
    }

    /// <summary>The largest resident memory a live lease of this class reports: what the next one of the class is sized by when the asker names no size.</summary>
    public int? MeasuredMb(string kind)
    {
        lock (_lock)
        {
            Sweep();
            var measured = _held.Values.Where(l => l.Class == kind && l.RssMb is > 0).Select(l => l.RssMb!.Value).ToList();
            return measured.Count == 0 ? null : measured.Max();
        }
    }

    public AdmitLease Add(string kind, string? holder, int cores, int requestMb, int? rssMb, long? pid, TimeSpan ttl)
    {
        var now = Now;
        var lease = new AdmitLease(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), kind, holder, cores, requestMb, rssMb, pid, now, now, ttl);
        lock (_lock)
            _held[lease.Id] = lease;
        return lease;
    }

    /// <summary>A sign of life (and a fresh measurement when the holder has one). Null when the lease is not held: released, expired, or lost with a restart.</summary>
    public AdmitLease? Renew(string id, int? rssMb)
    {
        lock (_lock)
        {
            Sweep();
            if (!_held.TryGetValue(id, out var lease))
                return null;
            var now = Now;
            Heard(lease.Class, now - lease.Seen);
            return _held[id] = lease with { Seen = now, RssMb = rssMb ?? lease.RssMb };
        }
    }

    public bool Release(string id)
    {
        lock (_lock)
        {
            Sweep();
            if (!_held.Remove(id, out var lease))
                return false;
            Heard(lease.Class, Now - lease.Seen);
            return true;
        }
    }

    private void Heard(string kind, TimeSpan silence) =>
        _silence[kind] = _silence.TryGetValue(kind, out var longest) && longest > silence ? longest : silence;

    private void Sweep()
    {
        var now = Now;
        foreach (var id in _held.Where(l => l.Value.ExpiresAt <= now).Select(l => l.Key).ToList())
            _held.Remove(id);
    }
}
