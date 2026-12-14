using System.Diagnostics;

namespace Chargehand.Kernel;

/// <summary>What a probe measured: <paramref name="Used"/> of <paramref name="Capacity"/> (same unit), and how much one more start adds to <paramref name="Used"/> before the probe can see it.</summary>
public readonly record struct LoadReading(double Used, double Capacity, double PerStart = 0);

/// <summary>One live signal of how busy the box or the models are. A probe that cannot answer returns null: the governor ignores it, it never blocks a start.</summary>
public interface ILoadProbe
{
    string Name { get; }

    ValueTask<LoadReading?> ReadAsync(CancellationToken ct);
}

/// <summary>The governor's answer to "may one more start now?".</summary>
/// <param name="Admit">True: the start is counted as running until <see cref="ILoadGovernor.Ended"/>.</param>
/// <param name="RecheckAfter">When held, how long until asking again, derived from how the load moved and how long the readings took.</param>
/// <param name="Detail">When held, what is full; when admitted without a reading, why.</param>
public sealed record LoadVerdict(bool Admit, TimeSpan RecheckAfter, string? Detail = null);

/// <summary>Admits runs or tasks from the live load, not from a fixed count (ADR 0103 follow-up: no fixed limits).</summary>
public interface ILoadGovernor
{
    /// <summary>Starts counted as running now.</summary>
    int Running { get; }

    /// <summary>Asks once. <paramref name="serving"/>: the start serves a parent that already runs and waits for it, so one such start is never held (no deadlock).</summary>
    Task<LoadVerdict> TryStartAsync(bool serving, CancellationToken ct);

    /// <summary>Asks without starting: the verdict <see cref="TryStartAsync"/> would give now, with nothing counted and no state moved. For callers that only need to know whether the box has room.</summary>
    Task<LoadVerdict> PeekAsync(bool serving, CancellationToken ct);

    /// <summary>A start admitted by <see cref="TryStartAsync"/> has ended; waiters ask again at once.</summary>
    void Ended();

    /// <summary>Returns once a start is admitted; it must be matched by <see cref="Ended"/>.</summary>
    Task WaitToStartAsync(bool serving, CancellationToken ct);
}

/// <summary>Admits a start while every answering probe is under its capacity, counting starts the probes have not seen yet at <see cref="LoadReading.PerStart"/> each. With no probe
/// answering it admits one start at a time (a start must be able to make progress, and nothing says more is safe). <paramref name="ceiling"/> is an operator override, null: derived.</summary>
public sealed class LoadGovernor(IReadOnlyList<ILoadProbe> probes, int? ceiling = null, TimeProvider? time = null) : ILoadGovernor
{
    private readonly object _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, double> _lastUsed = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running;
    private int _unsettled;
    private int _holds;
    private double? _lastPressure;
    private DateTimeOffset _lastAt;
    private TimeSpan _lastRecheck;
    private DateTimeOffset? _holdSince;

    public int Running
    {
        get
        {
            lock (_lock)
                return _running;
        }
    }

    /// <summary>How many start requests were held so far; a test waits on it instead of sleeping.</summary>
    public int Holds
    {
        get
        {
            lock (_lock)
                return _holds;
        }
    }

    public async Task<LoadVerdict> TryStartAsync(bool serving, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var readings = await ReadAllAsync(ct);
        var latency = watch.Elapsed;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (ceiling is { } cap && _running >= cap)
                return Hold(now, null, latency, $"{_running} running, the operator's ceiling");
            var (full, pressure) = Assess(readings);
            if (readings.Count == 0 && _running > 0)
                return Hold(now, null, latency, "no load probe answers: one start at a time");
            if (full is not null && _running > 0)
                return Hold(now, pressure, latency, full);
            _running++;
            _unsettled++;
            _holdSince = null;
            _lastRecheck = default;
            return new LoadVerdict(true, TimeSpan.Zero);
        }
    }

    public async Task<LoadVerdict> PeekAsync(bool serving, CancellationToken ct)
    {
        var readings = await ReadAllAsync(ct);
        lock (_lock)
        {
            if (ceiling is { } cap && _running >= cap)
                return new LoadVerdict(false, TimeSpan.Zero, $"{_running} running, the operator's ceiling");
            if (readings.Count == 0 && _running > 0)
                return new LoadVerdict(false, TimeSpan.Zero, "no load probe answers: one start at a time");
            var (full, _) = Assess(readings, commit: false);
            return full is not null && _running > 0 ? new LoadVerdict(false, TimeSpan.Zero, full) : new LoadVerdict(true, TimeSpan.Zero);
        }
    }

    public void Ended()
    {
        TaskCompletionSource old;
        lock (_lock)
        {
            _running = Math.Max(0, _running - 1);
            old = _changed;
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        old.TrySetResult();
    }

    public async Task WaitToStartAsync(bool serving, CancellationToken ct)
    {
        while (true)
        {
            var verdict = await TryStartAsync(serving, ct);
            if (verdict.Admit)
                return;
            Task changed;
            lock (_lock)
                changed = _changed.Task;
            using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var wait = Task.Delay(verdict.RecheckAfter, _time, wake.Token);
            await Task.WhenAny(changed, wait);
            await wake.CancelAsync();
            ct.ThrowIfCancellationRequested();
        }
    }

    private async Task<List<(string Name, LoadReading Reading)>> ReadAllAsync(CancellationToken ct)
    {
        var found = new List<(string, LoadReading)>();
        foreach (var probe in probes)
        {
            try
            {
                if (await probe.ReadAsync(ct) is { Capacity: > 0 } reading)
                    found.Add((probe.Name, reading));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A probe that fails is a probe that does not know.
            }
        }
        return found;
    }

    /// <summary>What is full (null when nothing is) and the highest pressure, the share of capacity in use, among the probes.</summary>
    private (string? Full, double? Pressure) Assess(List<(string Name, LoadReading Reading)> readings, bool commit = true)
    {
        var moved = false;
        foreach (var (name, reading) in readings)
        {
            if (!_lastUsed.TryGetValue(name, out var before) || before != reading.Used)
                moved = true;
            if (commit)
                _lastUsed[name] = reading.Used;
        }
        // A start shows in the next changed reading; until then it is counted at its own weight.
        var unsettled = _unsettled;
        if (moved)
        {
            unsettled = 0;
            if (commit)
                _unsettled = 0;
        }
        string? full = null;
        double? worst = null;
        foreach (var (name, reading) in readings)
        {
            var projected = reading.Used + unsettled * reading.PerStart;
            var pressure = projected / reading.Capacity;
            worst = Math.Max(worst ?? pressure, pressure);
            if (projected >= reading.Capacity)
                full ??= string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name} {projected:0.##} of {reading.Capacity:0.##}");
        }
        return (full, worst);
    }

    private LoadVerdict Hold(DateTimeOffset now, double? pressure, TimeSpan latency, string detail)
    {
        _holds++;
        _holdSince ??= now;
        var floor = latency > TimeSpan.Zero ? latency : TimeSpan.FromTicks(1);
        var recheck = Math.Max(_lastRecheck.Ticks * 2, floor.Ticks);
        if (pressure is { } p && _lastPressure is { } before && now > _lastAt)
        {
            var slope = (p - before) / (now - _lastAt).TotalSeconds;
            // Falling: look again halfway to where it would drop under capacity.
            if (slope < 0 && p >= 1)
                recheck = (long)((p - 1) / -slope / 2 * TimeSpan.TicksPerSecond);
        }
        // Never wait longer than it has already waited: a long hold is looked at ever less often, and never forgotten.
        recheck = Math.Min(Math.Max(recheck, floor.Ticks), Math.Max((now - _holdSince.Value).Ticks, floor.Ticks));
        _lastPressure = pressure;
        _lastAt = now;
        _lastRecheck = TimeSpan.FromTicks(recheck);
        return new LoadVerdict(false, _lastRecheck, detail);
    }
}
