using System.Diagnostics;

namespace Chargehand.Kernel;

/// <summary>What the server process uses of the memory it may use, in bytes.</summary>
public readonly record struct MemoryReading(long UsedBytes, long LimitBytes);

/// <summary>A live reading of this process's memory against its limit. Null: it cannot say.</summary>
public interface IMemoryProbe
{
    MemoryReading? Read();
}

/// <summary>The process working set against the memory the runtime may use: the container (cgroup) limit when there is one, else the machine's memory.</summary>
public sealed class ProcessMemoryProbe : IMemoryProbe
{
    public MemoryReading? Read()
    {
        try
        {
            var limit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            using var self = Process.GetCurrentProcess();
            return limit > 0 ? new MemoryReading(self.WorkingSet64, limit) : null;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or PlatformNotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>How many unfinished top-level runs the server can hold, from live state (ADR 0106). A queued run costs a record and a task, so the bound is memory: the
/// runs held now plus how many more the free memory fits at what each held run costs on average. No reading: the runs this process has already finished plus the ones
/// it holds now plus one, so a server that has cleared runs may queue as many again and a fresh one still takes the first.</summary>
public static class RoomBound
{
    public static int Derive(MemoryReading? memory, int held, long finished)
    {
        if (memory is not { } m)
            return (int)Math.Min(int.MaxValue, 1L + held + finished);
        var perRun = Math.Max(1.0, (double)m.UsedBytes / (held + 1));
        var room = Math.Max(0.0, m.LimitBytes - m.UsedBytes);
        return (int)Math.Min(int.MaxValue, held + (long)Math.Min(long.MaxValue / 2.0, room / perRun));
    }
}
