using System.Collections.Concurrent;

namespace Chargehand.Kernel;

/// <summary>What the server's own loops and routes did, by source, so the cpu-sample line can say which source the allocation and thread-pool items of a window came from: each source adds what it did, the sampler
/// prints the change since its last mark. A source that did nothing adds nothing, and the registry allocates only when a source is first seen.</summary>
public static class WorkCounters
{
    private static readonly ConcurrentDictionary<string, StrongBox> Counters = new();

    public static void Add(string source, long amount = 1) => Counters.GetOrAdd(source, static _ => new()).Add(amount);

    /// <summary>Every source seen so far and its running total.</summary>
    public static Dictionary<string, long> Snapshot()
    {
        var all = new Dictionary<string, long>(Counters.Count);
        foreach (var (name, box) in Counters)
            all[name] = box.Value;
        return all;
    }

    /// <summary>The sources whose total grew from <paramref name="before"/> to <paramref name="after"/>, largest growth first.</summary>
    public static List<(string Source, long Count)> Growth(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after)
    {
        var grown = new List<(string, long)>();
        foreach (var (name, now) in after)
            if (now - (before.TryGetValue(name, out var was) ? was : 0) is > 0 and var delta)
                grown.Add((name, delta));
        grown.Sort((a, b) => b.Item2.CompareTo(a.Item2));
        return grown;
    }

    private sealed class StrongBox
    {
        private long _value;

        public long Value => Interlocked.Read(ref _value);

        public void Add(long amount) => Interlocked.Add(ref _value, amount);
    }
}
