using System.Globalization;
using System.Text.Json.Serialization;

namespace Chargehand.Modules.Runners.Api;

/// <summary>What the host that runs the session containers has free right now (ADR 0045, admission). A field the host does not report is null.</summary>
/// <param name="AvailableMb"><c>MemAvailable</c>: what can be handed out without swapping, page cache included.</param>
/// <param name="SliceFreeMb">The memory left under the ceilings of the slice the session containers run under (<see cref="SliceRoom"/>); null where none is read, and then left out of the runner's answer, so a server older than this field still reads a runner that sees no slice.</param>
/// <param name="Load1">The one-minute load average.</param>
/// <param name="Cpus">The processors the probing process sees.</param>
/// <param name="MemoryPressureAvg10">Linux pressure stall information, <c>/proc/pressure/memory</c>: the percentage of the last ten seconds in which some task was stalled waiting for memory. Null where the host has none (macOS, a kernel without PSI).</param>
/// <param name="State"><c>draining</c> when the host asks for no new session (a laptop on battery or with its lid closed, ADR 0058); null: ready. Left out of the runner's answer while ready, so a server older than this field still reads it.</param>
/// <param name="StateReason">Why it is draining.</param>
/// <param name="Cpu">The CPU time counters of <c>/proc/stat</c>; null where the host has none (macOS). Two of them a while apart say how many cores were free in between.</param>
/// <param name="CpuPressureAvg60">The <c>some</c> line of <c>/proc/pressure/cpu</c>: the percentage of the last minute in which some task waited for a processor. Null where the host has none.</param>
public sealed record HostSnapshot(long? AvailableMb, long? TotalMb, long? SwapTotalMb, long? SwapFreeMb, double? Load1, int? Cpus, double? MemoryPressureAvg10 = null, string? State = null, string? StateReason = null, CpuTicks? Cpu = null, double? CpuPressureAvg60 = null, long? SliceFreeMb = null)
{
    public const string Draining = "draining";

    [JsonIgnore]
    public bool IsDraining => State == Draining;
}

/// <summary>Where the scheduler gets the host's snapshot: the local probe, or the runner over HTTP.</summary>
public interface IHostSource
{
    /// <returns>Null when the source cannot say (an older runner without <c>GET /host</c>).</returns>
    Task<HostSnapshot?> ReadAsync(CancellationToken ct);
}

/// <summary>Reads <c>/proc/meminfo</c>, <c>/proc/loadavg</c>, <c>/proc/stat</c> and the memory and CPU files of <c>/proc/pressure</c>. The parsing takes text so it is testable; a file that does not exist (macOS) leaves its fields null.</summary>
public sealed class HostProbe(string meminfoPath = "/proc/meminfo", string loadavgPath = "/proc/loadavg", string pressurePath = "/proc/pressure/memory", string statPath = "/proc/stat", string cpuPressurePath = "/proc/pressure/cpu", Func<long?>? sliceFreeMb = null) : IHostSource
{
    public Task<HostSnapshot?> ReadAsync(CancellationToken ct) =>
        Task.FromResult<HostSnapshot?>(Parse(ReadOrNull(meminfoPath), ReadOrNull(loadavgPath), Environment.ProcessorCount, ReadOrNull(pressurePath), ReadOrNull(statPath), ReadOrNull(cpuPressurePath)) with { SliceFreeMb = sliceFreeMb?.Invoke() });

    public static HostSnapshot Parse(string? meminfo, string? loadavg, int? cpus, string? memoryPressure = null, string? stat = null, string? cpuPressure = null)
    {
        var memory = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in (meminfo ?? "").Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2 && parts[0].EndsWith(':') && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
                memory[parts[0][..^1]] = kb;
        }
        long? Mb(string key) => memory.TryGetValue(key, out var kb) ? kb / 1024 : null;
        double? load = null;
        if ((loadavg ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } first
            && double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            load = parsed;
        return new HostSnapshot(Mb("MemAvailable"), Mb("MemTotal"), Mb("SwapTotal"), Mb("SwapFree"), load, cpus, Pressure(memoryPressure, "avg10="), Cpu: CpuTicks.Parse(stat), CpuPressureAvg60: Pressure(cpuPressure, "avg60="));
    }

    /// <summary>One average of the <c>some</c> line (<c>some avg10=0.00 avg60=0.00 avg300=0.00 total=0</c>), named by its prefix; null when the text has none.</summary>
    private static double? Pressure(string? text, string field)
    {
        foreach (var line in (text ?? "").Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts is ["some", ..] && parts.FirstOrDefault(p => p.StartsWith(field, StringComparison.Ordinal)) is { } avg
                && double.TryParse(avg[field.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                return percent;
        }
        return null;
    }

    private static string? ReadOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
