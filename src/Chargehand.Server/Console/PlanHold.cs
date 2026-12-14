namespace Chargehand.Server;

/// <summary>What the caller hands over with a reading (or with a peek): the windows, the sessions and the knobs only it holds.</summary>
internal sealed record PlanReading(
    IReadOnlyList<PlanWindow> Windows, IReadOnlyList<PlanSession>? Sessions, bool PauseGiven, double? PausePercent, bool? Lifted,
    IReadOnlyDictionary<string, double> OpusShare, double? CacheTtlMs);

/// <summary>Why a start waits (<paramref name="Wait"/>) or null when it does not.</summary>
internal sealed record PlanStart(bool Wait, string? Why);

internal sealed record PlanState(
    PlanLevel Level, PlanLevel Previous, IReadOnlyList<PlanReason> Reasons, double ProjectedFiveHour, double ProjectedSevenDay,
    double IntervalSeconds, int? Allowance, long UpdatedSeconds, bool Lifted, double? PausePercent, int Working, PlanStart Start, PlanStart Urgent);

/// <summary>The plan-window hold: "may this start spend plan window". The caller reads the subscription windows and posts them; this keeps the samples, derives the pace, the spread and the per-session use from
/// them, runs the rule table and answers per start. The decision moved here from the wheelhouse usage governor; nothing is read from the box. In memory only: a restart forgets the samples and the door answers
/// "no hold" until two reads have been seen again (fail open: a missing reading never stops work).</summary>
internal sealed class PlanHold(TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly PlanHistory _history = new();
    private List<double> _observes = [];
    private Dictionary<string, PlanView> _views = [];
    private IReadOnlyList<PlanSession> _sessions = [];
    private IReadOnlyDictionary<string, double> _opus = new Dictionary<string, double>();
    private double? _cacheTtl;
    private double? _pause;
    private bool _lifted;
    private double _interval;
    private double? _used;
    private PlanLevel _level = PlanLevel.Ok;
    private PlanState? _state;

    private double NowMs => (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>The last answer, or null before the first reading.</summary>
    public PlanState? Current()
    {
        lock (_gate)
            return _state is null ? null : Answer(_state.Level, _state.Previous, _state.Reasons, _state.ProjectedFiveHour, _state.ProjectedSevenDay, _state.UpdatedSeconds);
    }

    /// <summary>Takes a reading (windows given) or only refreshes the sessions and knobs (no windows), and answers.</summary>
    public PlanState Take(PlanReading x)
    {
        lock (_gate)
        {
            var now = NowMs;
            if (x.Sessions is not null)
                _sessions = x.Sessions;
            if (x.PauseGiven)
                _pause = x.PausePercent;
            if (x.Lifted is { } l)
                _lifted = l;
            if (x.CacheTtlMs is not null)
                _cacheTtl = x.CacheTtlMs;
            if (x.OpusShare.Count > 0)
                _opus = x.OpusShare;
            return x.Windows.Count > 0 ? Observe(x.Windows, now) : _state is null ? Observe([], now, record: false) : Replan(now);
        }
    }

    private PlanState Observe(IReadOnlyList<PlanWindow> windows, double now, bool record = true)
    {
        if (record)
        {
            _observes.Add(now);
            var gaps = _observes.Skip(1).Select((t, i) => t - _observes[i]).Where(g => g > 0);
            _interval = PlanHistory.Median(gaps);
            _observes = [.. _observes.Where(t => t >= now - PlanHistory.Horizon)];
        }
        _used = windows.FirstOrDefault(w => w.Id == "five_hour")?.Used ?? (record ? null : _used);
        var working = _sessions.Count(s => s.Counts);
        var views = new Dictionary<string, PlanView>(StringComparer.Ordinal);
        foreach (var w in windows)
            if (_history.View(w, now, _interval, working) is { } v)
                views[w.Id] = v;
        _views = views;
        return Replan(now);
    }

    // Runs the rules over the last views and the current sessions and knobs.
    private PlanState Replan(double now)
    {
        var ctx = new PlanCtx(_views, _interval, now, _sessions, _opus, _cacheTtl);
        var reasons = new List<PlanReason>();
        var level = PlanLevel.Ok;
        foreach (var (id, run) in PlanRules.All)
        {
            if (run(ctx) is not { } hit)
                continue;
            reasons.Add(new(id, hit.Detail));
            if (hit.Level > level)
                level = hit.Level;
        }
        var allowance = PlanRules.Live(ctx, "five_hour") is { } f ? PlanRules.Carry(f, _interval) : null;
        var knob = KnobWhy();
        if (knob is not null)
        {
            reasons.Insert(0, new("five_hour_pause_percent", knob));
            level = PlanLevel.Hold;
        }
        else if (_lifted)
        {
            reasons.Insert(0, new("owner_lift", $"The owner lifted the usage hold: the derived holds are off, the real level was {level.ToString().ToLowerInvariant()}"));
            level = PlanLevel.Ok;
        }
        var previous = _level;
        _level = level;
        return Settle(level, previous, reasons, allowance, now);
    }

    private PlanState Settle(PlanLevel level, PlanLevel previous, List<PlanReason> reasons, int? allowance, double now)
    {
        var five = _views.TryGetValue("five_hour", out var a) ? a.Projected ?? 0 : 0;
        var seven = _views.TryGetValue("seven_day", out var b) ? b.Projected ?? 0 : 0;
        _state = new(level, previous, reasons, Round(five), Round(seven), Math.Round(_interval / 1000, 3), allowance, (long)(now / 1000), _lifted, _pause, 0, new(false, null), new(false, null));
        return Answer(level, previous, reasons, Round(five), Round(seven), (long)(now / 1000));
    }

    private PlanState Answer(PlanLevel level, PlanLevel previous, IReadOnlyList<PlanReason> reasons, double five, double seven, long updated)
    {
        var s = _state!;
        var working = _sessions.Count(x => x.Counts);
        var normal = Why(false, level, reasons, s.Allowance, working);
        var urgent = Why(true, level, reasons, s.Allowance, working);
        return s with { Level = level, Previous = previous, Reasons = reasons, ProjectedFiveHour = five, ProjectedSevenDay = seven, UpdatedSeconds = updated, Working = working, Start = normal, Urgent = urgent };
    }

    private static double Round(double x) => Math.Round(x, 4);

    // The knob holds every start, urgent or not, once the five-hour window is past it.
    private string? KnobWhy() =>
        _pause is { } limit && _used is { } used && used * 100 > limit
            ? $"Five-hour window at {Math.Round(used * 100, MidpointRounding.AwayFromZero)}%, past the {limit}% pause: new non-urgent starts wait"
            : null;

    private PlanStart Why(bool urgent, PlanLevel level, IReadOnlyList<PlanReason> reasons, int? allowance, int working)
    {
        if (KnobWhy() is { } knob)
            return new(true, knob);
        if (urgent || _lifted)
            return new(false, null);
        // tight: serialise. A start waits while the working sessions already fill what the room carries; running sessions are never touched.
        if (level == PlanLevel.Tight && allowance is { } carried && working >= carried)
            return new(true, $"Usage tight: {working} sessions working, the room left carries {carried}: new non-urgent starts wait");
        if (level != PlanLevel.Hold)
            return new(false, null);
        return reasons.FirstOrDefault(r => r.Rule != "five_hour_pause_percent") is { } first ? new(true, $"Usage hold: {first.Detail}") : new(false, null);
    }
}
