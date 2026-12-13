using System.Diagnostics;
using System.Globalization;
using System.Text;
using Chargehand.Kernel;
using Microsoft.Extensions.Hosting;

namespace Chargehand.Server;

/// <summary>Says where the process's CPU goes: once a <see cref="Period"/> it writes one line with the CPU seconds of the busiest threads (by the kernel's thread name),
/// the busiest other processes in the container (git and the like), the garbage collector's counts and pause, and the work counters (<see cref="WorkCounters"/>) that grew. Reads <c>/proc</c> only; nothing outside Linux is sampled.</summary>
internal sealed class CpuSampler(Action<string> write, TimeSpan? period = null) : BackgroundService
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(60);

    public TimeSpan Period { get; } = period ?? Default;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var ticks = 100.0;
        var self = Environment.ProcessId;
        var before = Snapshot(self);
        var wall = Stopwatch.StartNew();
        var gc0 = GcMark.Now();
        using var timer = new PeriodicTimer(Period);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var after = Snapshot(self);
                var gc1 = GcMark.Now();
                write(Line(before, after, gc0, gc1, wall.Elapsed.TotalSeconds, ticks));
                before = after;
                gc0 = gc1;
                wall.Restart();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    internal static string Line(Marks before, Marks after, GcMark gc0, GcMark gc1, double seconds, double ticksPerSecond)
    {
        var sb = new StringBuilder("cpu-sample");
        sb.Append(CultureInfo.InvariantCulture, $" window={seconds:0}s");
        sb.Append(CultureInfo.InvariantCulture, $" gc0={gc1.Gen0 - gc0.Gen0} gc1={gc1.Gen1 - gc0.Gen1} gc2={gc1.Gen2 - gc0.Gen2}");
        sb.Append(CultureInfo.InvariantCulture, $" gcpause={(gc1.Pause - gc0.Pause).TotalSeconds:0.00}s alloc={(gc1.Allocated - gc0.Allocated) / 1048576}MB heap={gc1.Heap / 1048576}MB");
        sb.Append(CultureInfo.InvariantCulture, $" tpitems={gc1.PoolItems - gc0.PoolItems} tpthreads={gc1.PoolThreads} lockcont={gc1.Contention - gc0.Contention}");
        // Which sources did the work in the window (a route served, a log read, a record decoded): the largest first, so a window with 13 GB of allocation names its cause.
        sb.Append(CultureInfo.InvariantCulture, $" work=[{string.Join(", ", WorkCounters.Growth(gc0.Work ?? [], gc1.Work ?? []).Take(12).Select(w => $"{w.Source}:{w.Count}"))}]");
        var thread = Delta(before.Threads, after.Threads, ticksPerSecond, seconds);
        sb.Append(CultureInfo.InvariantCulture, $" threads_cores={thread.Sum(t => t.Cores):0.00} top_threads=[{string.Join(", ", thread.Take(8).Select(t => $"{t.Name}#{t.Id}:{t.Cores:0.000}"))}]");
        var proc = Delta(before.Processes, after.Processes, ticksPerSecond, seconds);
        sb.Append(CultureInfo.InvariantCulture, $" procs_cores={proc.Sum(t => t.Cores):0.00} top_procs=[{string.Join(", ", proc.Take(5).Select(t => $"{t.Name}#{t.Id}:{t.Cores:0.000}"))}]");
        return sb.ToString();
    }

    private static List<(string Name, int Id, double Cores)> Delta(Dictionary<int, (string Name, long Ticks)> a, Dictionary<int, (string Name, long Ticks)> b, double hz, double seconds)
    {
        var list = new List<(string, int, double)>();
        foreach (var (id, now) in b)
        {
            var was = a.TryGetValue(id, out var w) ? w.Ticks : 0;
            var cores = (now.Ticks - was) / hz / seconds;
            if (cores >= 0.001)
                list.Add((now.Name, id, cores));
        }
        // A thread that ended in the window is not in `b`: its time is lost to the sample, which is why threads_cores can sit under the process figure.
        return list.OrderByDescending(x => x.Item3).ToList();
    }

    internal sealed record Marks(Dictionary<int, (string Name, long Ticks)> Threads, Dictionary<int, (string Name, long Ticks)> Processes);

    internal readonly record struct GcMark(int Gen0, int Gen1, int Gen2, TimeSpan Pause, long Allocated, long Heap, long PoolItems, int PoolThreads, long Contention, Dictionary<string, long>? Work = null)
    {
        public static GcMark Now() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes(),
            GC.GetTotalMemory(false), ThreadPool.CompletedWorkItemCount, ThreadPool.ThreadCount, Monitor.LockContentionCount, WorkCounters.Snapshot());
    }

    internal static Marks Snapshot(int self)
    {
        var threads = new Dictionary<int, (string, long)>();
        foreach (var dir in Directory.EnumerateDirectories($"/proc/{self}/task"))
            if (Parse(Path.Combine(dir, "stat")) is { } t && int.TryParse(Path.GetFileName(dir), out var tid))
                threads[tid] = t;
        var procs = new Dictionary<int, (string, long)>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
            if (int.TryParse(Path.GetFileName(dir), out var pid) && pid != self && Parse(Path.Combine(dir, "stat")) is { } p)
                procs[pid] = p;
        return new Marks(threads, procs);
    }

    /// <summary>The thread or process name and its user plus system time in clock ticks, from a <c>stat</c> file; null when it vanished or does not parse.</summary>
    internal static (string Name, long Ticks)? Parse(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            var open = text.IndexOf('(');
            var close = text.LastIndexOf(')');
            if (open < 0 || close < open)
                return null;
            var rest = text[(close + 2)..].Split(' ');
            return rest.Length > 12 ? (text[(open + 1)..close], long.Parse(rest[11], CultureInfo.InvariantCulture) + long.Parse(rest[12], CultureInfo.InvariantCulture)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }
}
