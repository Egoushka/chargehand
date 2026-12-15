using System.Globalization;

namespace Chargehand.Server;

/// <summary>The host's own one-minute load average, read from the kernel; a host that does not report it reads as idle, so the pool is never held by a number it cannot see.</summary>
internal static class HostLoad
{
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
