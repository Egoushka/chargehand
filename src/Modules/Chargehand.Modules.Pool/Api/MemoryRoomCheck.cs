using System.Globalization;

namespace Chargehand.Modules.Pool.Api;

/// <summary>What is free to allocate right now, in bytes; null when it cannot be read.</summary>
public interface IMemoryRoomProbe
{
    Task<long?> MemAvailableBytesAsync(CancellationToken ct);
}

/// <summary>Linux's <c>MemAvailable</c> from <c>/proc/meminfo</c> (kernel's own estimate of what can be given to a new process without swapping). Null off Linux, or when the
/// file cannot be read or parsed.</summary>
public sealed class ProcMemoryRoomProbe(Func<string?>? readMemInfo = null) : IMemoryRoomProbe
{
    public Task<long?> MemAvailableBytesAsync(CancellationToken ct)
    {
        try
        {
            var text = readMemInfo is null ? (OperatingSystem.IsLinux() ? File.ReadAllText("/proc/meminfo") : null) : readMemInfo();
            foreach (var line in text?.Split('\n') ?? [])
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    continue;
                var value = line["MemAvailable:".Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                return Task.FromResult(long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) ? (long?)(kb * 1024) : null);
            }
            return Task.FromResult<long?>(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)
        {
            return Task.FromResult<long?>(null);
        }
    }
}

/// <summary>Holds a scope whose kind's last measured peak RSS would not fit in <c>MemAvailable</c> right now (issue #1193). A kind the pool has not measured, or a host where
/// <c>MemAvailable</c> cannot be read, is never held: the check only ever compares a kind against its own observed cost, never against a guess.</summary>
public sealed class MemoryRoomCheck(IMemoryRoomProbe memory, WorkerKindProfiles profiles) : IPoolCheck
{
    public string Name => "memory";

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        if (profiles.Of(scope.Area).PeakRssBytes is not { } rss)
            return null;
        if (await memory.MemAvailableBytesAsync(ct).ConfigureAwait(false) is not { } available || available >= rss)
            return null;
        return string.Create(CultureInfo.InvariantCulture, $"{available / 1_048_576}MB available; {scope.Area} last used {rss / 1_048_576}MB");
    }
}
