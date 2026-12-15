using System.Globalization;

namespace Chargehand.Kernel;

/// <summary>Busy cores measured from the CPU time the kernel counted (<c>/proc/stat</c>) since the last look, against the box's cores. The load average counts every runnable
/// or blocked thread, including those a container's CPU quota holds back while the box's cores sit idle, so it read 43 of 24 on a box with 14 cores idle and held every start.
/// Idle, io-wait and niced time count as free: niced work gives way to a new process. Until a first window exists, and where the host has no <c>/proc/stat</c> (macOS), the
/// load average answers instead.</summary>
/// <param name="readStat">The text of <c>/proc/stat</c>; null reads the system's.</param>
/// <param name="fallback">What answers with no window; null: <see cref="ProcLoadProbe"/>.</param>
public sealed class ProcCpuProbe(Func<string?>? readStat = null, ILoadProbe? fallback = null) : ILoadProbe
{
    // derive: USER_HZ is 100 on Linux, so a core yields 100 ticks a second.
    private const int TicksPerSecond = 100;

    // derive: below a fifth of a second of CPU time per core a window is noise, so the last reading stands (the same floor as the console's CpuWindow).
    private const double ShortestWindowSeconds = 0.2;

    private readonly object _lock = new();
    private readonly ILoadProbe _fallback = fallback ?? new ProcLoadProbe();
    private (long Free, long Total, int Cores)? _base;
    private LoadReading? _last;

    /// <summary>One probe per process, so every gate that asks extends the same window instead of each keeping its own.</summary>
    public static ProcCpuProbe Shared { get; } = new();

    public string Name => "cpu";

    public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => Read() is { } reading ? ValueTask.FromResult<LoadReading?>(reading) : _fallback.ReadAsync(ct);

    /// <summary>The measured reading, or null when there is no window yet or the host does not say.</summary>
    public LoadReading? Read()
    {
        var now = Ticks();
        lock (_lock)
        {
            if (now is not { } sample)
                return null;
            if (_base is not { } from || sample.Total < from.Total || sample.Cores != from.Cores)
            {
                _base = sample;
                _last = null;
                return null;
            }
            var total = sample.Total - from.Total;
            if (total >= sample.Cores * TicksPerSecond * ShortestWindowSeconds)
            {
                var free = Math.Clamp((double)(sample.Free - from.Free) / total, 0, 1) * sample.Cores;
                _last = new LoadReading(sample.Cores - free, sample.Cores, 1);
                _base = sample;
            }
            return _last;
        }
    }

    private (long Free, long Total, int Cores)? Ticks()
    {
        string? text;
        try
        {
            text = readStat is null ? (File.Exists("/proc/stat") ? File.ReadAllText("/proc/stat") : null) : readStat();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return Parse(text);
    }

    /// <summary>The aggregate <c>cpu</c> line: free (nice, idle, iowait) and total ticks, and the <c>cpuN</c> lines counted as cores.</summary>
    internal static (long Free, long Total, int Cores)? Parse(string? stat)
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
        long At(int i) => i < fields.Length ? fields[i] : 0;
        return (At(1) + At(3) + At(4), fields.Sum(), cores);
    }
}
