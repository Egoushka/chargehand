using System.Globalization;

namespace Chargehand.Server;

/// <summary>The host's own one-minute load average, read from the kernel; a host that does not report it reads as idle, so the pool is never held by a number it cannot see.</summary>
internal static class HostLoad
{
    /// <summary>The cores the host is using now: the CPU time measured since the last look (<see cref="Chargehand.Kernel.ProcCpuProbe"/>, one window shared with the run gates),
    /// capped by the one-minute load average. The load average counts every waiting task, so a host that is half idle reads over its core count; the lower of the two is what a
    /// new worker would actually meet.</summary>
    public static double Busy()
    {
        var load = OneMinute();
        return Chargehand.Kernel.ProcCpuProbe.Shared.Read()?.Used is { } used ? Math.Min(load, used) : load;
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
