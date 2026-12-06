using System.Globalization;

namespace Chargehand.Kernel;

/// <summary>The one-minute load average against the processors this process may use: admit while it is under, hold at or over. No <c>/proc/loadavg</c> (not Linux): unknown.</summary>
/// <param name="readLoadAverage">The text of the load average file; null reads the system's.</param>
/// <param name="processors">Null: the processors the runtime says this process has.</param>
public sealed class ProcLoadProbe(Func<string?>? readLoadAverage = null, int? processors = null) : ILoadProbe
{
    public string Name => "load";

    public ValueTask<LoadReading?> ReadAsync(CancellationToken ct)
    {
        try
        {
            var text = readLoadAverage is null ? File.ReadAllText("/proc/loadavg") : readLoadAverage();
            var first = text?.Split(' ', 2)[0];
            return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var load)
                ? ValueTask.FromResult<LoadReading?>(new LoadReading(load, processors ?? Environment.ProcessorCount, 1))
                : ValueTask.FromResult<LoadReading?>(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult<LoadReading?>(null);
        }
    }
}

/// <summary>A probe over a delegate: queued CI runs, a free-model allowance, anything a host can measure.</summary>
public sealed class DelegateLoadProbe(string name, Func<CancellationToken, ValueTask<LoadReading?>> read) : ILoadProbe
{
    public string Name => name;

    public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => read(ct);
}
