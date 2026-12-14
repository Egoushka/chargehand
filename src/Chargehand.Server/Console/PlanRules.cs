using System.Globalization;

namespace Chargehand.Server;

internal enum PlanLevel
{
    Ok,
    Watch,
    Tight,
    Hold,
}

internal sealed record PlanHit(PlanLevel Level, string Detail);

/// <summary>What a rule reads: the derived views, the read interval, the clock, the live sessions and the readings only the caller has.</summary>
internal sealed record PlanCtx(IReadOnlyDictionary<string, PlanView> Views, double Interval, double Now, IReadOnlyList<PlanSession> Sessions, IReadOnlyDictionary<string, double> OpusShare, double? CacheTtlMs);

/// <summary>The rule table (moved from the wheelhouse usage governor, which keeps none of it): every way the live windows say "we are spending faster than the window allows". Each rule is one trigger and returns a
/// level; the worst wins (ok, watch, tight, hold). Nothing in it is a fixed number: each cut comes from the samples seen, the window's own reset time or the session list. A window with no reset time is silent.</summary>
internal static class PlanRules
{
    public static readonly IReadOnlyList<(string Id, Func<PlanCtx, PlanHit?> Run)> All =
    [
        ("five_hour_projection", c => Projection(c, "five_hour", "Five-hour window")),
        ("seven_day_projection", c => Projection(c, "seven_day", "Seven-day window")),
        ("seven_day_slow_bleed", SlowBleed),
        ("burst", Burst),
        ("opus_share", OpusShare),
        ("concurrent_sessions", Concurrent),
        ("idle_rebuild", IdleRebuild),
        ("near_reset_release", NearReset),
    ];

    /// <summary>Level of a projection against its own spread: watch inside the noise below 1, tight over 1, hold over 1 plus the spread (needs a spread).</summary>
    public static PlanLevel ProjectionLevel(double projected, double? spread)
    {
        if (projected > 1)
            return spread is { } s && projected > 1 + s ? PlanLevel.Hold : PlanLevel.Tight;
        return spread is { } w && projected > 1 - w && w > 0 ? PlanLevel.Watch : PlanLevel.Ok;
    }

    /// <summary>How many working sessions the room left carries until reset: room / (per-session use * remaining / interval), floored, at least 1; null when the per-session use or the interval is unknown.</summary>
    public static int? Carry(PlanView f, double interval)
    {
        if (f.PerSession is not { } per || per <= 0 || interval <= 0 || f.Remaining <= 0)
            return null;
        return (int)Math.Max(1, Math.Floor((1 - f.Used) / (per * (f.Remaining / interval))));
    }

    public static PlanView? Live(PlanCtx c, string id) =>
        c.Views.TryGetValue(id, out var v) && !v.Quiet && v.Projected is not null && !(id == "five_hour" && v.Released) ? v : null;

    public static string Pct(double x) => Math.Round(x * 100, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + "%";

    private static PlanHit? Projection(PlanCtx c, string id, string label)
    {
        if (Live(c, id) is not { } v)
            return null;
        var level = ProjectionLevel(v.Projected!.Value, v.Spread);
        if (level is not (PlanLevel.Tight or PlanLevel.Hold))
            return null;
        var noise = v.Spread is { } s ? $" (recent spread {Pct(s)})" : "";
        return new(level, $"{label} at {Pct(v.Used)} with {Pct(v.Elapsed)} elapsed projects {Pct(v.Projected.Value)} at reset{noise}");
    }

    // Slow bleed: the week runs ahead of its straight line (inside the projection's noise band, or just over) while the five-hour window is calm.
    private static PlanHit? SlowBleed(PlanCtx c)
    {
        if (Live(c, "seven_day") is not { } w)
            return null;
        if (c.Views.TryGetValue("five_hour", out var f) && f.Projected is { } fp)
        {
            if (!f.Quiet && ProjectionLevel(fp, f.Spread) != PlanLevel.Ok)
                return null;
            if (fp > 1)
                return null;
        }
        var band = w.Spread ?? 0;
        return w.Projected!.Value > 1 - band && w.Used > 0
            ? new(PlanLevel.Watch, $"Seven-day pace {w.Pace!.Value.ToString("F2", CultureInfo.InvariantCulture)}x its elapsed share ({Pct(w.Elapsed)} of the week) while the five-hour window is calm")
            : null;
    }

    // Burst: the last step is bigger than the median of the steps before it.
    private static PlanHit? Burst(PlanCtx c)
    {
        foreach (var id in new[] { "five_hour", "seven_day" })
        {
            if (!c.Views.TryGetValue(id, out var v) || v.Quiet || v.LastStep is not { } last || (id == "five_hour" && v.Released))
                continue;
            var prior = v.Steps.Take(v.Steps.Count - 1).Where(s => s > 0).ToList();
            if (prior.Count < 2)
                continue;
            var m = PlanHistory.Median(prior);
            // derive: float noise when two steps are compared.
            if (last - m > 1e-9)
                return new(PlanLevel.Watch, $"{id} grew {Pct(last)} in the last interval, over its recent median step {Pct(m)}");
        }
        return null;
    }

    // Opus share of recent spend above the headroom the window leaves. The caller reads the share since the window began (its reset time less its length).
    private static PlanHit? OpusShare(PlanCtx c)
    {
        var f = Live(c, "five_hour") ?? Live(c, "seven_day");
        if (f is null || !c.OpusShare.TryGetValue(f.Id, out var share))
            return null;
        var projected = c.Views.Values.Where(x => !x.Quiet && x.Projected is not null && !(x.Id == "five_hour" && x.Released)).Max(x => x.Projected!.Value);
        var allowed = Math.Max(0, 1 - projected);
        return share > allowed ? new(PlanLevel.Watch, $"Opus is {Pct(share)} of recent spend, the window's headroom allows {Pct(allowed)}") : null;
    }

    // Many sessions working: what they would burn at the observed per-session rate until reset is more than the room left.
    private static PlanHit? Concurrent(PlanCtx c)
    {
        if (Live(c, "five_hour") is not { PerSession: { } per } f || per <= 0 || c.Interval <= 0)
            return null;
        var n = c.Sessions.Count(s => s.Counts);
        var need = n * per * (f.Remaining / c.Interval);
        var room = 1 - f.Used;
        return n > 1 && need > room
            ? new(PlanLevel.Watch, $"{n} sessions working at {Pct(per)} each per interval would use {Pct(need)} before reset, {Pct(room)} is left")
            : null;
    }

    // Idle sessions past the cache lifetime with nothing registered to wake them: the next turn pays a full cache rebuild. Only counts under pressure.
    private static PlanHit? IdleRebuild(PlanCtx c)
    {
        if (c.CacheTtlMs is not { } ttl || ttl <= 0 || c.Sessions.Count == 0)
            return null;
        var pressed = c.Views.Values.Any(v => !v.Quiet && v.Projected is { } p && !(v.Id == "five_hour" && v.Released) && ProjectionLevel(p, v.Spread) != PlanLevel.Ok);
        if (!pressed)
            return null;
        var idle = c.Sessions.Count(s => !s.Working && !s.HasWait && !s.Typing && c.Now - s.UpdatedAtMs > ttl);
        var minutes = Math.Round(ttl / 60_000, MidpointRounding.AwayFromZero);
        return idle > 0
            ? new(PlanLevel.Watch, $"{idle} idle session{(idle > 1 ? "s" : "")} past the {minutes.ToString(CultureInfo.InvariantCulture)} min cache life with no wait: resuming rebuilds the cache")
            : null;
    }

    // Near reset with room left: released (the five-hour rules above skip it); this only says so.
    private static PlanHit? NearReset(PlanCtx c) =>
        c.Views.TryGetValue("five_hour", out var f) && f.Released && !f.Quiet
            ? new(PlanLevel.Ok, $"Five-hour window resets in {Math.Round(f.Remaining / 60_000, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)} min with {Pct(1 - f.Used)} unspent: nothing is held")
            : null;
}
