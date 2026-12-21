using System.Globalization;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Holds background pool starts during configured UTC weekday peak windows (official DeepSeek pricing is 2x on weekdays 01:00-04:00 and 06:00-10:00 UTC).
/// The windows are profile policy, never constants here. Interactive sessions never go through the pool's checks, and the owner's <c>run now</c> bypasses every check.</summary>
internal sealed class PeakWindowCheck(IReadOnlyList<PeakWindowSettings> windows, TimeProvider clock) : IPoolCheck
{
    public string Name => "peak";

    /// <summary>Every scope waits during a peak window, so the tick writes one global hold instead of one per scope.</summary>
    public bool Global => true;

    public Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var utc = now.UtcDateTime;
        var weekday = utc.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)utc.DayOfWeek;
        var hour = utc.Hour;
        foreach (var window in windows)
        {
            if (window.Weekdays?.Contains(weekday) != true || hour < window.StartHourUtc || hour >= window.EndHourUtc)
                continue;
            return Task.FromResult<string?>(string.Create(CultureInfo.InvariantCulture,
                $"UTC peak window {window.StartHourUtc:00}:00-{window.EndHourUtc:00}:00 (weekday {weekday}) holds background pool starts until {window.EndHourUtc:00}:00 UTC; interactive sessions are unaffected and run now bypasses this"));
        }
        return Task.FromResult<string?>(null);
    }
}
