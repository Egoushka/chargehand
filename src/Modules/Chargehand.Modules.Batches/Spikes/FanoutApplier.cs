using System.Text.RegularExpressions;

namespace Chargehand.Modules.Batches.Spikes;

/// <summary>Spike prototype for the dynamic fan-out design (docs/specs/2026-10-18-dynamic-fan-out-design.md, "What the plan may change: FanoutApplier", lines 93-113). Not wired into
/// <see cref="Chargehand.Modules.Batches.Api.PlanApplier"/> or any shipped code path: internal, unreferenced outside this folder and its tests, so it can be thrown away or promoted after the spike's step 2.
/// Implements only what step 1 of the "Spike" section asks for: the count check, the overlap check, the budget reservation arithmetic and the 20-task ceiling. The shape of the parts/join tasks
/// themselves, the handover mode <c>branch</c>, and the <c>plan</c> artifact members are design lines 106-113, left for "after a pass" (design line 174).</summary>
internal sealed record FanoutPart(string? Goal, string? Size, IReadOnlyList<string>? Paths);

/// <summary>One part the applier kept, in proposed order, with the indices (into the original <c>parts</c> list the caller proposed) of the earlier parts it must wait for because their <see cref="FanoutPart.Paths"/>
/// overlapped (design line 98). Empty when the part can run in parallel with everything else kept.</summary>
internal sealed record FanoutKept(int Index, FanoutPart Part, IReadOnlyList<int> DependsOn);

/// <summary>A proposed part the applier did not use, and why: <c>empty</c> (no goal or no paths), <c>overlap</c> (every part ended up serial, so this is ADR 0049's chain, not a fan-out),
/// <c>budget</c> (trimmed so the parts plus the join fit the batch cap) or <c>ceiling</c> (trimmed so the batch stays at 20 tasks).</summary>
internal sealed record FanoutDropped(int Index, FanoutPart Part, string Reason);

/// <summary>The applier's decision for one task. <see cref="Kept"/> is empty when the task was not fanned out; <see cref="NotFannedOut"/> then says why (mirrors <c>PlanEntry.Kept</c> in
/// <see cref="Chargehand.Modules.Batches.Api.PlanApplier"/>). <see cref="IsChain"/> is true when the overlap check serialized every part end to end (design line 99's "If that leaves a single chain,
/// the result is ADR 0049's chain, not a fan-out"): the caller falls back to the existing serial split rather than running this as parallel parts.</summary>
internal sealed record FanoutResult(IReadOnlyList<FanoutKept> Kept, IReadOnlyList<FanoutDropped> Dropped, bool IsChain, string? NotFannedOut);

/// <summary>Pure function: no model, no repository I/O beyond the file list the caller passes in, so every rule is unit-tested without a live planner run (as <c>PlanApplier</c> is).</summary>
internal static partial class FanoutApplier
{
    public const int MinParts = 2;

    /// <summary>The batch's task ceiling (request/v1): parts plus the join count against it, same cap as the real planner's.</summary>
    public const int MaxBatchTasks = Chargehand.Modules.Batches.Api.PlanApplier.MaxTasks;

    private static readonly IReadOnlyDictionary<string, decimal> DefaultSizeCaps = new Dictionary<string, decimal> { ["S"] = 2m, ["M"] = 6m, ["L"] = 18m };

    private readonly record struct Candidate(int Index, FanoutPart Part, decimal Cap, IReadOnlyList<int> Deps);

    /// <param name="proposed">The planner's parts for one task, in the order it proposed them.</param>
    /// <param name="maxParts">The task's <c>max_parts</c> (request/v1, 2 to 8).</param>
    /// <param name="baseCommitFiles">The file list at the base commit, that <see cref="FanoutPart.Paths"/> globs are checked against for the overlap rule.</param>
    /// <param name="budgetLeftUsd">The batch cap left after the caller's other tasks are reserved at their caps (<c>B</c>).</param>
    /// <param name="joinCapUsd">The join's own reserved cap (<c>j</c>).</param>
    /// <param name="tasksAlreadyInBatch">Every other task the batch already has, so the ceiling counts the whole batch, not just this one task's parts and join.</param>
    /// <param name="sizeCaps">The per-size-class cap (<c>c</c>); defaults to the built-in flat budgets when not given.</param>
    public static FanoutResult Apply(IReadOnlyList<FanoutPart> proposed, int maxParts, IReadOnlySet<string> baseCommitFiles, decimal budgetLeftUsd, decimal joinCapUsd, int tasksAlreadyInBatch,
        IReadOnlyDictionary<string, decimal>? sizeCaps = null)
    {
        var (valid, dropped) = DropEmpty(proposed);
        if (valid.Count < MinParts || valid.Count > maxParts)
            return new FanoutResult([], dropped, IsChain: false, NotFannedOut: $"needs {MinParts} to {maxParts} parts with a goal and paths each, has {valid.Count}");

        var dependsOn = OverlapDependencies(valid, baseCommitFiles);
        if (IsTotalOrder(valid.Count, dependsOn))
        {
            foreach (var (index, part) in valid)
                dropped.Add(new FanoutDropped(index, part, "overlap"));
            return new FanoutResult([], dropped, IsChain: true, NotFannedOut: "every part overlapped the one before it: this is a serial chain, not a fan-out");
        }

        var caps = sizeCaps ?? DefaultSizeCaps;
        var kept = valid.Select((v, j) => new Candidate(v.Index, v.Part, CapOf(v.Part.Size, caps), dependsOn[j])).ToList();

        var withinBudget = TrimToFit(kept, list => list.Sum(c => c.Cap) + joinCapUsd <= budgetLeftUsd, "budget", dropped);
        if (withinBudget is null)
            return new FanoutResult([], dropped, IsChain: false, NotFannedOut: "the budget left does not fit 2 parts plus the join");

        var roomForParts = MaxBatchTasks - 1 - tasksAlreadyInBatch;
        var withinCeiling = TrimToFit(withinBudget, list => list.Count <= roomForParts, "ceiling", dropped);
        if (withinCeiling is null)
            return new FanoutResult([], dropped, IsChain: false, NotFannedOut: $"the batch has no room for {MinParts} parts plus the join within {MaxBatchTasks} tasks");

        var keptIndices = withinCeiling.Select(c => c.Index).ToHashSet();
        var result = withinCeiling.OrderBy(c => c.Index).Select(c => new FanoutKept(c.Index, c.Part, c.Deps.Where(keptIndices.Contains).ToArray())).ToList();
        return new FanoutResult(result, dropped, IsChain: false, NotFannedOut: null);
    }

    private static (List<(int Index, FanoutPart Part)> Valid, List<FanoutDropped> Dropped) DropEmpty(IReadOnlyList<FanoutPart> proposed)
    {
        List<(int Index, FanoutPart Part)> valid = [];
        List<FanoutDropped> dropped = [];
        for (var i = 0; i < proposed.Count; i++)
        {
            var part = proposed[i];
            if (string.IsNullOrWhiteSpace(part.Goal) || part.Paths is not { Count: > 0 })
                dropped.Add(new FanoutDropped(i, part, "empty"));
            else
                valid.Add((i, part));
        }
        return (valid, dropped);
    }

    /// <summary>Keeps the largest subset of <paramref name="items"/> (worst, by <see cref="Candidate.Cap"/>, dropped first) for which <paramref name="fits"/> holds and at least <see cref="MinParts"/>
    /// remain; every part this drops along the way, or at the end if nothing fits, is recorded in <paramref name="dropped"/> with <paramref name="reason"/>. Null when nothing of size
    /// <see cref="MinParts"/> or more fits.</summary>
    private static List<Candidate>? TrimToFit(List<Candidate> items, Func<List<Candidate>, bool> fits, string reason, List<FanoutDropped> dropped)
    {
        var list = items.OrderByDescending(c => c.Cap).ToList();
        while (list.Count > MinParts && !fits(list))
        {
            var worst = list[0];
            list.RemoveAt(0);
            dropped.Add(new FanoutDropped(worst.Index, worst.Part, reason));
        }
        if (list.Count >= MinParts && fits(list))
            return list;
        foreach (var c in list)
            dropped.Add(new FanoutDropped(c.Index, c.Part, reason));
        return null;
    }

    private static decimal CapOf(string? size, IReadOnlyDictionary<string, decimal> caps) =>
        size?.Trim().ToUpperInvariant() is { } s && caps.TryGetValue(s, out var cap) ? cap : caps.GetValueOrDefault("M", 6m);

    /// <summary>Part <c>j</c> depends on every earlier part <c>i</c> (by proposed order) whose <see cref="FanoutPart.Paths"/> resolve to a file the file list has in common with part <c>j</c>'s own
    /// (design line 98: "one glob matches a path the other names"). Indices here are into <paramref name="valid"/>, not the original proposal.</summary>
    private static List<IReadOnlyList<int>> OverlapDependencies(List<(int Index, FanoutPart Part)> valid, IReadOnlySet<string> baseCommitFiles)
    {
        var matches = valid.Select(v => Expand(v.Part.Paths!, baseCommitFiles)).ToList();
        var dependsOn = new List<IReadOnlyList<int>>();
        for (var j = 0; j < valid.Count; j++)
        {
            List<int> deps = [];
            for (var i = 0; i < j; i++)
            {
                if (matches[i].Overlaps(matches[j]))
                    deps.Add(i);
            }
            dependsOn.Add(deps);
        }
        return dependsOn;
    }

    /// <summary>True when the dependency graph makes every pair of the <paramref name="count"/> parts comparable (one is reachable from the other, directly or transitively): no two parts are free
    /// to run in parallel, so the fan-out is really ADR 0049's serial chain (design line 99).</summary>
    private static bool IsTotalOrder(int count, List<IReadOnlyList<int>> dependsOn)
    {
        if (count < 2)
            return false;
        var reachable = new bool[count, count];
        for (var j = 0; j < count; j++)
        {
            foreach (var i in dependsOn[j])
                reachable[j, i] = true;
        }
        for (var k = 0; k < count; k++)
            for (var a = 0; a < count; a++)
                for (var b = 0; b < count; b++)
                    if (reachable[a, k] && reachable[k, b])
                        reachable[a, b] = true;

        for (var a = 0; a < count; a++)
            for (var b = a + 1; b < count; b++)
                if (!reachable[a, b] && !reachable[b, a])
                    return false;
        return true;
    }

    /// <summary>The base-commit files a part's globs match (<c>*</c> any run of characters, <c>**</c> across <c>/</c> too, anything else literal; a glob with no <c>*</c> also matches as a
    /// directory prefix, so <c>src/Modules/Foo</c> covers every file under it).</summary>
    private static HashSet<string> Expand(IReadOnlyList<string> globs, IReadOnlySet<string> baseCommitFiles)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var glob in globs)
        {
            var pattern = ToRegex(glob);
            var prefix = glob.TrimEnd('/') + "/";
            foreach (var file in baseCommitFiles)
            {
                if (pattern.IsMatch(file) || file.StartsWith(prefix, StringComparison.Ordinal))
                    result.Add(file);
            }
        }
        return result;
    }

    private static Regex ToRegex(string glob)
    {
        var escaped = Regex.Escape(glob).Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal);
        return new Regex($"^{escaped}$", RegexOptions.None);
    }
}
