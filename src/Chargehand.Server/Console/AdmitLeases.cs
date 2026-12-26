using System.Security.Cryptography;
using Chargehand.Modules.Runners.Api;

namespace Chargehand.Server;

/// <summary>A claim on a share of the box: cores and memory held for a caller that has been admitted and whose process may not show in the host's load or free memory yet.</summary>
/// <param name="Class">The caller's own class (interactive, build, test, heavy); echoed, and the key of the observed silences that set its expiry.</param>
/// <param name="RssMb">Measured resident memory the caller reported; null until it reports one.</param>
/// <param name="ParentId">The lease this one runs inside: its cores are part of the parent's, so it is not counted against the box a second time.</param>
/// <param name="InCgroup">The caller sent a cgroup reading with it, so its memory is held against that cgroup and the next asker with one sees it.</param>
/// <param name="Landing">It checks a change on its way to main: admitted on measured free cores, a few at once.</param>
/// <param name="Session">The agent session it works for, as the caller names it: the unit of the fair share (<see cref="LeaseShare"/>).</param>
internal sealed record AdmitLease(string Id, string Class, string? Holder, int Cores, int RequestMb, int? RssMb, long? Pid, DateTimeOffset Acquired, DateTimeOffset Seen, TimeSpan Ttl, string? ParentId = null, bool InCgroup = false, bool Landing = false, string? Session = null)
{
    public DateTimeOffset ExpiresAt => Seen + Ttl;

    /// <summary>Memory the lease still has to grow into: what it asked for less what it measures now. A lease with no measurement counts in full.</summary>
    public int PendingMb => Math.Max(0, RequestMb - (RssMb ?? 0));
}

/// <summary>The claims behind <c>POST /v1/admit/leases</c>: one count for every agent launcher on the box. A lease lives until its holder releases it or stays silent past its expiry, so a caller that
/// died decays by itself. Held in memory: a restart of the server forgets them, while the runs they stand for go on. A holder that then renews an unknown id restores it (<see cref="Restore"/>), and until the
/// holders have had time to, no new heavy run is admitted (<see cref="HoldHeavyFor"/>).</summary>
internal sealed class AdmitLeases(TimeProvider? clock = null)
{
    // derive: the host's load figure is a one-minute average, so a process started now is not fully seen by it for that long; a lease must cover at least that gap.
    internal static readonly TimeSpan LoadWindow = TimeSpan.FromSeconds(60);

    private readonly object _lock = new();
    private readonly Dictionary<string, AdmitLease> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeSpan> _silence = new(StringComparer.Ordinal);

    /// <summary>Askers take this one at a time: each sees the claims of those before it, which is the whole point of a lease.</summary>
    public SemaphoreSlim Claiming { get; } = new(1, 1);

    /// <summary>The CPU time the box has spent idle, sampled at each ask: what the room is measured from.</summary>
    public CpuWindow Cpu { get; } = new();

    internal DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary>Cores of the leases the CPU window cannot show yet: for each lease that is not inside another, its width less the share of it that has aged into the window (<c>width * (1 - age / window)</c>), so an idle
    /// lease stops holding cores once the window has passed over it.</summary>
    public double UnseenCores(IReadOnlyList<AdmitLease> live, double windowSeconds)
    {
        var now = Now;
        double Unseen(AdmitLease l)
        {
            var age = Math.Max(0, (now - l.Acquired).TotalSeconds);
            return age < windowSeconds ? l.Cores * (1 - age / windowSeconds) : 0;
        }
        return live.Where(l => l.ParentId is null).Sum(Unseen);
    }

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

    // derive: runlease.py asks again every 3 to 4.5 s, so three missed asks mean the landing is gone or was admitted elsewhere.
    internal static readonly TimeSpan LandingSilence = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, LandingWait> _landings = new(StringComparer.Ordinal);
    private long _arrivals;

    private sealed record LandingWait(long Arrived, DateTimeOffset Asked, bool Ahead, bool ForCores);

    /// <summary>A landing's check was refused: it keeps its place until it is admitted or stops asking. One refused for cores holds them, no other heavy ask is granted what it waits for.</summary>
    /// <param name="ahead">It checks a change before that change's turn in the queue of its repository.</param>
    public void LandingWaits(string holder, bool ahead = false, bool forCores = true)
    {
        lock (_lock)
        {
            DropSilentLandings(); // so one that comes back after it was gone queues anew
            var arrived = _landings.TryGetValue(holder, out var was) ? was.Arrived : ++_arrivals;
            _landings[holder] = new(arrived, Now, ahead, forCores);
        }
    }

    public void LandingDone(string holder)
    {
        lock (_lock)
            _landings.Remove(holder);
    }

    /// <summary>Landings refused for cores that still ask.</summary>
    public int WaitingLandings()
    {
        lock (_lock)
        {
            DropSilentLandings();
            return _landings.Values.Count(w => w.ForCores);
        }
    }

    /// <summary>Waiting checks of changes at the front of their queue that a free slot goes to before this ask: all of them before a check run ahead of its turn, else those that came earlier.</summary>
    public int FrontLandingsBefore(string holder, bool ahead)
    {
        lock (_lock)
        {
            DropSilentLandings();
            var since = !ahead && _landings.TryGetValue(holder, out var mine) ? mine.Arrived : long.MaxValue;
            return _landings.Count(l => l.Key != holder && !l.Value.Ahead && l.Value.Arrived < since);
        }
    }

    private void DropSilentLandings()
    {
        var gone = Now - LandingSilence;
        foreach (var holder in _landings.Where(l => l.Value.Asked < gone).Select(l => l.Key).ToList())
            _landings.Remove(holder);
    }

    private readonly Dictionary<string, (string Session, DateTimeOffset At)> _waits = new(StringComparer.Ordinal);

    /// <summary>A session's ask was refused for want of cores: until it is admitted or stops asking, the other sessions keep to their share. One entry per run: a session may have several waiting.</summary>
    public void SessionWaits(string session, string? holder)
    {
        lock (_lock)
        {
            DropSilentWaits(); // here too: on a full box no ask gets as far as the share, and nothing else would drop them
            _waits[WaitKey(session, holder)] = (session, Now);
        }
    }

    public void SessionServed(string session, string? holder)
    {
        lock (_lock)
            _waits.Remove(WaitKey(session, holder));
    }

    /// <summary>Sessions refused for cores that still ask. They ask at the pace a landing does, so the same silence means one is gone.</summary>
    public IReadOnlyCollection<string> WaitingSessions()
    {
        lock (_lock)
        {
            DropSilentWaits();
            return _waits.Values.Select(w => w.Session).ToHashSet(StringComparer.Ordinal);
        }
    }

    private void DropSilentWaits()
    {
        var gone = Now - LandingSilence;
        foreach (var key in _waits.Where(w => w.Value.At < gone).Select(w => w.Key).ToList())
            _waits.Remove(key);
    }

    private static string WaitKey(string session, string? holder) => $"{session}\n{holder}";

    public AdmitLease Add(string kind, string? holder, int cores, int requestMb, int? rssMb, long? pid, TimeSpan ttl, string? parentId = null, bool inCgroup = false, bool landing = false, string? session = null)
    {
        var now = Now;
        var lease = new AdmitLease(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), kind, holder, cores, requestMb, rssMb, pid, now, now, ttl, parentId, inCgroup, landing, session);
        lock (_lock)
            _held[lease.Id] = lease;
        return lease;
    }

    private DateTimeOffset _heavyFrom = DateTimeOffset.MinValue;

    /// <summary>For a server that has just started: it holds no lease, yet what it admitted before is still running.</summary>
    public void HoldHeavyFor(TimeSpan grace) => _heavyFrom = Now + grace;

    /// <summary>Whole seconds until a new heavy run may be admitted; 0 when none is held back.</summary>
    public int HeldSeconds => (int)Math.Ceiling(Math.Max(0, (_heavyFrom - Now).TotalSeconds));

    /// <summary>Takes back the lease of a run that is already running, under the id it had, so the leases inside it still name their parent. No room is asked: its cores are in use whether they are counted or not.</summary>
    public AdmitLease Restore(AdmitLease lease)
    {
        lock (_lock)
        {
            Sweep();
            return _held.TryGetValue(lease.Id, out var held) ? held : _held[lease.Id] = lease;
        }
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

    private readonly Dictionary<string, DateTimeOffset> _said = new(StringComparer.Ordinal);

    /// <summary>True when this line was not said in the last window, so a waiter that asks every few seconds does not fill the log.</summary>
    public bool FirstInAWhile(string line)
    {
        lock (_lock)
        {
            if (_said.TryGetValue(line, out var at) && Now - at < LoadWindow)
                return false;
            _said[line] = Now;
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
