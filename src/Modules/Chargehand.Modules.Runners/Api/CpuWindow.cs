using System.Globalization;

namespace Chargehand.Modules.Runners.Api;

/// <summary>The aggregate <c>cpu</c> line of <c>/proc/stat</c>: how many ticks (USER_HZ, a hundredth of a second each, summed over every core) the box spent idle and in all.</summary>
/// <param name="Free">Ticks a new process could have used: idle, waiting on io, and niced work, which gives way to a normal one.</param>
/// <param name="Total">Every tick of every core (guest time is already inside user and nice).</param>
/// <param name="Cores">The <c>cpuN</c> lines the file has: how many cores the ticks are summed over.</param>
/// <param name="Nice">The niced part of <paramref name="Free"/>: a core a niced process holds, which is not idle.</param>
public sealed record CpuTicks(long Free, long Total, int Cores, long Nice = 0)
{
    /// <summary>Null when the text has no aggregate line (macOS), or one that does not read.</summary>
    public static CpuTicks? Parse(string? stat)
    {
        long[]? fields = null;
        var cores = 0;
        foreach (var line in (stat ?? "").Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || !parts[0].StartsWith("cpu", StringComparison.Ordinal))
                continue;
            if (parts[0] != "cpu")
            {
                cores++;
                continue;
            }
            var numbers = parts.Skip(1).Take(8).Select(p => long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToArray();
            if (numbers.Length >= 4 && numbers.All(n => n >= 0))
                fields = numbers;
        }
        if (fields is null || cores == 0)
            return null;
        // user, nice, system, idle, iowait, irq, softirq, steal
        long At(int i) => i < fields.Length ? fields[i] : 0;
        return new CpuTicks(At(1) + At(3) + At(4), fields.Sum(), cores, At(1));
    }
}

/// <summary>What the box had free over the window two samples apart.</summary>
/// <param name="FreeCores">The share of the window's CPU time that was free, in cores.</param>
/// <param name="WindowSeconds">How long the window was.</param>
/// <param name="IdleCores">The free cores with niced work counted as busy.</param>
public sealed record CpuRead(double FreeCores, double WindowSeconds, double IdleCores);

/// <summary>Free cores from measured CPU time rather than from who says they hold them: the rule of the workspace's box room (a one-second window at least, so a single poll is not read as the load of an instant). Work that holds no
/// lease shows here as busy cores. Keeps the samples it needs and nothing else; the counters going back (a reboot) start it over.</summary>
public sealed class CpuWindow
{
    // derive: USER_HZ is 100 on Linux, so a core yields 100 ticks a second; a window of one second of CPU time is cores*100 ticks.
    private const int TicksPerSecond = 100;

    // derive: the workspace box room's shortest window, a fifth of a second of CPU time: below it a reading is noise, so the last one stands.
    private const double ShortestWindowSeconds = 0.2;

    // derive: a sample is kept per tenth of a second of CPU time, so a burst of asks does not grow the list and a one-second base is still found.
    private const double SampleEverySeconds = 0.1;

    private readonly object _lock = new();
    private readonly List<CpuTicks> _samples = [];
    private CpuRead? _last;

    /// <summary>True once an earlier sample is held, so a reading has something to be measured against.</summary>
    public bool HasEarlier
    {
        get
        {
            lock (_lock)
                return _samples.Count > 0;
        }
    }

    /// <param name="cap">The most cores the caller may use (the processors it sees), which a container's limit can put below the box's.</param>
    /// <returns>Null until two samples a short while apart exist, or when the box says nothing.</returns>
    public CpuRead? Observe(CpuTicks now, int? cap = null)
    {
        lock (_lock)
        {
            if (_samples.Count > 0 && (now.Total < _samples[^1].Total || now.Cores != _samples[^1].Cores))
            {
                _samples.Clear();
                _last = null;
            }
            var cores = now.Cores;
            var full = _samples.LastOrDefault(s => now.Total - s.Total >= (long)cores * TicksPerSecond);
            var from = full ?? _samples.FirstOrDefault(s => now.Total - s.Total >= cores * TicksPerSecond * ShortestWindowSeconds);
            if (from is not null)
                _last = Between(from, now, cap);
            if (full is not null)
                _samples.RemoveRange(0, _samples.IndexOf(full));
            if (_samples.Count == 0 || now.Total - _samples[^1].Total >= cores * TicksPerSecond * SampleEverySeconds)
                _samples.Add(now);
            return _last;
        }
    }

    private static CpuRead? Between(CpuTicks from, CpuTicks to, int? cap)
    {
        var total = to.Total - from.Total;
        if (total <= 0)
            return null;
        var share = Math.Clamp((double)(to.Free - from.Free) / total, 0, 1);
        var niced = Math.Clamp((double)(to.Nice - from.Nice) / total, 0, share);
        var (free, idle) = (share * to.Cores, (share - niced) * to.Cores);
        var most = cap ?? to.Cores;
        return new CpuRead(Math.Min(free, most), (double)total / to.Cores / TicksPerSecond, Math.Min(idle, most));
    }
}
