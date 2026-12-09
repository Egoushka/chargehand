namespace Chargehand.Modules.Pool.Api;

/// <summary>What a worker of one kind needs while it runs, measured from its own last runs (issue #1193). <paramref name="Width"/> at or below zero: the kind holds
/// no CPU room — it is bound by something other than this box's cores (network, CI, a subscription's forecast) — so <see cref="CpuRoomCheck"/> never holds it.
/// <paramref name="PeakRssBytes"/> null: not yet measured, so <see cref="MemoryRoomCheck"/> never holds it either.</summary>
public sealed record WorkerKindProfile(double Width = 0, long? PeakRssBytes = null);

/// <summary>The measured width and peak RSS of each worker kind, keyed by the scope's area (issue #1193). A kind not in <paramref name="measured"/> gets <paramref name="fallback"/>,
/// which defaults to no CPU or memory requirement at all: a scope whose area names no measured kind is never held by <see cref="CpuRoomCheck"/> or <see cref="MemoryRoomCheck"/>.</summary>
public sealed class WorkerKindProfiles(IReadOnlyDictionary<string, WorkerKindProfile>? measured = null, WorkerKindProfile? fallback = null)
{
    private readonly IReadOnlyDictionary<string, WorkerKindProfile> _measured = measured ?? new Dictionary<string, WorkerKindProfile>(StringComparer.Ordinal);
    private readonly WorkerKindProfile _fallback = fallback ?? new WorkerKindProfile();

    public WorkerKindProfile Of(string kind) => _measured.TryGetValue(kind, out var profile) ? profile : _fallback;
}
