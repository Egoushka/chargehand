using System.Globalization;

namespace Chargehand.Server;

/// <summary>The host's own one-minute load average, read from the kernel; a host that does not report it reads as idle, so the pool is never held by a number it cannot see.</summary>
internal static class HostLoad
{
    private static readonly object Gate = new();
    private static (long Busy, long Total)? _last;

    /// <summary>The cores the host is using now: the CPU time spent since the last reading (so a tick sees its own window), capped by the one-minute load average. The load average counts every waiting task, so a host that is half idle reads over its core count; the lower of the two is what a new worker would actually meet.</summary>
    public static double Busy()
    {
        var load = OneMinute();
        var cpu = CpuBusyCores();
        return cpu is { } used ? Math.Min(load, used) : load;
    }

    private static double? CpuBusyCores()
    {
        try
        {
            var fields = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(long.Parse).ToArray();
            if (fields.Length < 5)
                return null;
            var total = fields.Take(8).Sum();
            var busy = total - fields[3] - fields[4];
            lock (Gate)
            {
                var before = _last;
                _last = (busy, total);
                return before is { } b && total > b.Total ? (double)(busy - b.Busy) / (total - b.Total) * Cores() : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public static double OneMinute()
    {
        try
        {
            var text = File.ReadAllText("/proc/loadavg");
            var first = text.Split(' ', 2)[0];
            return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var load) ? load : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>The host's cores as the kernel lists them; the load average counts the whole host, so the cores must too (a container's own limit would read a busy host as full).</summary>
    public static int Cores()
    {
        try
        {
            var n = File.ReadLines("/proc/stat").Count(l => l.Length > 3 && l.StartsWith("cpu", StringComparison.Ordinal) && char.IsAsciiDigit(l[3]));
            return n > 0 ? n : Environment.ProcessorCount;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Environment.ProcessorCount;
        }
    }
}
