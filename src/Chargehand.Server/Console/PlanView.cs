namespace Chargehand.Server;

/// <summary>One subscription window as the caller read it: <paramref name="Used"/> is a fraction (0 to 1), <paramref name="ResetsAtMs"/> epoch milliseconds, null when the provider did not say.</summary>
internal sealed record PlanWindow(string Id, double Used, double? ResetsAtMs);

/// <summary>One live session as the caller sees it: working means a turn is running, a wait means it is expected to sleep, typing means the owner has an unsent draft in it.</summary>
internal sealed record PlanSession(string Id, bool Working, bool HasWait, bool Typing, double UpdatedAtMs)
{
    public bool Counts => Working && !HasWait && !Typing;
}

internal sealed record PlanReason(string Rule, string Detail);

internal sealed record PlanSample(double T, double Used, double? Projected, int Sessions);

/// <summary>What one window looks like once derived; a null field means "cannot say" and the rules stay silent about it.</summary>
internal sealed record PlanView(
    string Id, double Used, double ResetsAt, double Len, double Remaining, double Elapsed, double? Pace, double? Projected, double? Spread,
    IReadOnlyList<double> Steps, double? LastStep, double? PerSession, bool Quiet, bool Released);

/// <summary>The samples kept per window, and the derivation of a window's view from them. Nothing here is a fixed threshold: every cut comes from the interval between reads, the window's own length and reset time.</summary>
internal sealed class PlanHistory
{
    // derive: the provider's window names say their length (a five-hour and a seven-day window); a window of another name cannot be placed in time.
    private const double FiveHourMs = 5 * 3_600_000;

    // derive: the provider's window names say their length.
    private const double SevenDayMs = 7 * 86_400_000;

    // derive: the least reads that give a spread (two earlier projections) and a last step to compare it with.
    private const int RecentReads = 3;

    // derive: float noise when two shares of one window are compared.
    private const double Noise = 1e-9;

    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);

    private sealed class Track(double resetsAt)
    {
        public double ResetsAt { get; set; } = resetsAt;

        public List<PlanSample> Samples { get; set; } = [];
    }

    public static double? Length(string id) => id switch { "five_hour" => FiveHourMs, "seven_day" => SevenDayMs, _ => null };

    public static double Horizon => SevenDayMs;

    public static double Median(IEnumerable<double> values)
    {
        var s = values.Order().ToList();
        if (s.Count == 0)
            return 0;
        var m = s.Count / 2;
        return s.Count % 2 == 1 ? s[m] : (s[m - 1] + s[m]) / 2;
    }

    /// <summary>Samples one window and derives its view; null when it cannot be placed in time (no reset time, an unknown length, or a reset already past).</summary>
    public PlanView? View(PlanWindow x, double now, double interval, int working)
    {
        if (Length(x.Id) is not { } len || x.ResetsAtMs is not { } resets || !double.IsFinite(resets) || !double.IsFinite(x.Used))
            return null;
        var remaining = resets - now;
        if (remaining <= 0)
            return null;
        var elapsed = Math.Clamp(1 - remaining / len, 0, 1);
        var track = TrackOf(x, resets, len);
        // A projection from the first sliver of a window says nothing: wait for one read interval's worth of it.
        var early = interval <= 0 || elapsed * len < interval;
        double? pace = !early && elapsed > 0 ? x.Used / elapsed : null;
        track.Samples.Add(new(now, x.Used, pace, working));
        // Recent means the later half of what has elapsed, and never fewer than the last few reads.
        var cutoff = now - elapsed * len / 2;
        var all = track.Samples;
        var keep = all.Where((s, i) => s.T >= cutoff || i >= all.Count - RecentReads).ToList();
        track.Samples = keep;
        return Derive(x, resets, len, remaining, elapsed, early, interval, pace, keep);
    }

    private Track TrackOf(PlanWindow x, double resets, double len)
    {
        _tracks.TryGetValue(x.Id, out var h);
        var last = h?.Samples.Count > 0 ? h.Samples[^1] : null;
        // A new window: use fell, or the reset moved on by more than half a window length (a fresh window resets a whole length later, so half is the midpoint).
        if (h is null || (last is not null && (x.Used < last.Used - Noise || resets - h.ResetsAt > len / 2)))
        {
            h = new Track(resets);
            _tracks[x.Id] = h;
        }
        h.ResetsAt = resets;
        return h;
    }

    private static PlanView Derive(PlanWindow x, double resets, double len, double remaining, double elapsed, bool early, double interval, double? pace, List<PlanSample> keep)
    {
        var prior = keep.Take(keep.Count - 1).Select(s => s.Projected).OfType<double>().ToList();
        double? spread = prior.Count >= 2 ? prior.Max() - prior.Min() : null;
        var steps = keep.Skip(1).Select((s, i) => s.Used - keep[i].Used).ToList();
        double? lastStep = steps.Count > 0 ? steps[^1] : null;
        var perSession = Median(keep.Skip(1).Select((s, i) => s.Sessions > 0 ? (s.Used - keep[i].Used) / s.Sessions : -1).Where(p => p >= 0));
        // Near its reset with room left: use is under the straight line and the time still to come is shorter than the share already spent.
        var released = x.Used < elapsed && remaining / len < x.Used;
        return new(x.Id, x.Used, resets, len, remaining, elapsed, pace, pace, spread, steps, lastStep, perSession > 0 ? perSession : null, early || (interval > 0 && remaining <= interval), released);
    }
}
