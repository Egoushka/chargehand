using Chargehand.Kernel;

namespace Chargehand.Server;

/// <summary>The host's own one-minute load average, read through the shared <see cref="ProcLoadProbe"/>; a host that does not report it reads as idle, so the pool is never held by a number it cannot see.</summary>
internal static class HostLoad
{
    /// <summary>The cores the host is using now: the CPU time measured since the last look (<see cref="ProcCpuProbe"/>, one window shared with the run gates),
    /// capped by the one-minute load average. The load average counts every waiting task, so a host that is half idle reads over its core count; the lower of the two is what a
    /// new worker would actually meet.</summary>
    public static double Busy()
    {
        var load = OneMinute();
        return ProcCpuProbe.Shared.Read()?.Used is { } used ? Math.Min(load, used) : load;
    }

    public static double OneMinute() => new ProcLoadProbe().Read()?.Used ?? 0;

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
