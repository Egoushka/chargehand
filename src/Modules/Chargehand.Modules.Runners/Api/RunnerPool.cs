using System.Text.Json;
using Chargehand.Kernel;

namespace Chargehand.Modules.Runners.Api;

/// <summary>One runner as <see cref="RunnerPool"/> places tasks on it: its settings from the profile and its <c>GET /host</c>.</summary>
/// <param name="Config">What the profile says about it.</param>
/// <param name="Host">Its <c>GET /host</c>; null: tasks are placed on it by count only. When it is also an <see cref="IImageAllowlistSource"/>, <paramref name="Images"/> are checked against it.</param>
/// <param name="Images">The session images this runner will be asked to start (<c>driven.images</c> for its platform): what its allowlist must carry. Null or empty: not checked.</param>
public sealed record PoolSite(DrivenRunnerEntry Config, IHostSource? Host = null, IReadOnlyList<string>? Images = null)
{
    public string Name => Config.Name;
}

/// <summary>A runner as <see cref="RunnerPool.StatusAsync"/> reports it: whether it answered, why not, its last host figures, the sessions this server runs there, and what of the session images its
/// allowlist lacks (<see cref="ImageAllowlist.Missing"/>; null when nothing, or when it did not answer).</summary>
public sealed record RunnerStatus(PoolSite Site, bool Reachable, string? Why, HostSnapshot? Snapshot, int Running, long ElapsedMs, string? ImageMismatch = null);

/// <summary>Picks a runner for each task (ADR 0058). A runner is eligible when it answered <c>GET /host</c> within <see cref="ProbeTimeout"/> (an answer is reused for <see cref="HealthTtl"/>; a
/// runner that did not answer is skipped for 15 seconds, then 30, doubling to 2 minutes), is not draining, has a session slot under its <c>max_sessions</c>, and passes the memory and load rule of
/// ADR 0045 against its own host's figures. Of the eligible runners the one with the most free memory, times its weight, wins; equal scores go to the one listed first, and a runner that
/// cannot report memory comes last. When none is eligible the task waits, and when some runner would take it but for its memory, nothing of this server is running anywhere and no runner is
/// eligible, the one with the most free memory takes it anyway, as ADR 0045 admits one task on an idle host. A task that must stay on its runner (one a restart took up) is counted there and never
/// waits: its session may be running, and the task runner waits out a runner that does not answer. When no runner has been usable for <see cref="Patience"/> the pool refuses the task, and the
/// batch does not start it. A runner whose allowlist lacks a session image of its <see cref="PoolSite.Images"/> is not usable (issue #425), and when every runner answered so the task is refused
/// at once: it would only fail at its start. One instance serves every batch of a server. A runner can join while the server runs (<see cref="Add"/>) and leave placement (<see cref="Retire"/>), as ADR 0089
/// has elastic runners and a maintainer's machine do: every runner, whatever its kind, takes tasks from the same placement under one gate, so no task starts twice.</summary>
/// <param name="log">Told when a runner stops and starts answering, and once per runner that cannot report memory.</param>
public sealed class RunnerPool : IAdmission, IDisposable
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan HealthTtl = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(2);

    /// <summary>How long no runner may be usable before the pool refuses a task.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(15);

    private sealed class State(PoolSite site, HostAdmission admission)
    {
        public PoolSite Site { get; } = site;
        public HostAdmission Admission { get; } = admission;
        public HostSnapshot? Snapshot { get; set; }
        public string? Mismatch { get; set; }
        public DateTimeOffset? Probed { get; set; }
        public DateTimeOffset DownUntil { get; set; }
        public string? Why { get; set; }
        public int Failures { get; set; }
        public bool NeedsSweep { get; set; }
        public bool SaidUnknown { get; set; }
        public volatile bool Retired;
    }

    private sealed record Probe(bool Healthy, HostSnapshot? Snapshot, string? Why, string? Mismatch = null);

    // Copy-on-write: Add replaces the list, so a placement round reads one consistent set of runners.
    private volatile IReadOnlyList<State> _states;
    private readonly DrivenAdmission _admissionDefaults;
    private readonly Lock _joining = new();
    private readonly SemaphoreSlim _gate = new(1);
    private readonly TimeProvider _time;
    private readonly Action<string>? _log;
    private readonly TimeSpan _probeTimeout;
    private DateTimeOffset? _noneUsableSince;

    /// <param name="interval">How often a waiting task asks again; <see cref="HostAdmission"/>'s default when null.</param>
    /// <param name="probeTimeout"><see cref="ProbeTimeout"/> when null.</param>
    public RunnerPool(IReadOnlyList<PoolSite> sites, DrivenAdmission admission, TimeSpan? interval = null, TimeProvider? time = null, Action<string>? log = null, TimeSpan? probeTimeout = null)
    {
        _time = time ?? TimeProvider.System;
        _log = log;
        _probeTimeout = probeTimeout ?? ProbeTimeout;
        Interval = interval ?? TimeSpan.FromSeconds(5);
        _admissionDefaults = admission;
        _states = [.. sites.Select(NewState)];
    }

    public TimeSpan Interval { get; }

    /// <summary>Every runner the pool knows, retired ones included: a retired runner still holds the tasks placed on it.</summary>
    public IReadOnlyList<PoolSite> Sites => [.. _states.Select(s => s.Site)];

    /// <summary>Sessions this server runs now across every runner, retired ones included, whatever kind of runner each is.</summary>
    public int Running => _states.Sum(s => s.Admission.Running);

    /// <summary>A runner joins while the server runs (ADR 0089): from the next placement round it takes tasks like any runner of the profile, judged on its own host and limits.</summary>
    /// <exception cref="ArgumentException">The pool already knows a runner of that name, retired or not: a retired one may still hold a task under it.</exception>
    public void Add(PoolSite site)
    {
        ArgumentNullException.ThrowIfNull(site);
        lock (_joining)
        {
            if (Find(site.Name) is not null)
                throw new ArgumentException($"runner '{site.Name}' is already in the pool", nameof(site));
            _states = [.. _states, NewState(site)];
        }
        _log?.Invoke($"runner '{site.Name}' joined the pool");
    }

    /// <summary>A runner leaves placement (ADR 0089): it takes no new task, while the tasks already on it stay there and keep counting until they end.</summary>
    /// <returns>False when the pool does not know the runner.</returns>
    public bool Retire(string runner)
    {
        if (Find(runner) is not { } state)
            return false;
        state.Retired = true;
        _log?.Invoke($"runner '{runner}' retired: it takes no new task");
        return true;
    }

    /// <summary>Cleans a runner of what no batch owns the first time it answers (ADR 0043); set after the sweep at a server start. Until it has run for a runner, nothing is placed there.</summary>
    public Func<PoolSite, CancellationToken, Task>? Sweep { get; set; }

    /// <summary>The runner did not answer at the sweep at a server start: it is swept before its first task.</summary>
    public void MarkUnswept(string runner)
    {
        if (Find(runner) is { } state)
            state.NeedsSweep = true;
    }

    /// <summary>A call to the runner found it unreachable (a task could not start there): skip it for a while.</summary>
    public void Failed(string runner, string why)
    {
        if (Find(runner) is { } state)
            lock (state)
                Down(state, why);
    }

    /// <summary>Each runner as admission last saw it, asked again only where its answer is older than <see cref="HealthTtl"/> and it is not skipped; never sweeps. For the console.</summary>
    public async Task<IReadOnlyList<RunnerStatus>> StatusAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            List<RunnerStatus> statuses = [];
            foreach (var state in _states)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var probe = await ProbeAsync(state, ct, sweep: false);
                statuses.Add(new RunnerStatus(state.Site, probe.Healthy, probe.Why, probe.Snapshot, state.Admission.Running, clock.ElapsedMilliseconds, probe.Mismatch));
            }
            return statuses;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AdmissionDecision> TryAdmitAsync(int requestMb, string? runner, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (runner is not null)
            {
                // Already on that runner: count it there, and let the task runner deal with a runner that is away.
                if (Find(runner) is { } pinned)
                    pinned.Admission.Commit(requestMb);
                return new AdmissionDecision(true, Runner: runner);
            }

            var now = _time.GetUtcNow();
            List<string> reasons = [];
            var (candidates, usable, mismatched) = await CandidatesAsync(requestMb, reasons, ct);

            // Every runner answered and none carries the session image: waiting changes nothing until an operator restarts one, and starting it would only fail inside the task.
            if (mismatched == _states.Count)
                return new AdmissionDecision(false, $"no runner can start the session image ({string.Join("; ", reasons)})", Refuse: true);
            if (usable == 0)
            {
                _noneUsableSince ??= now;
                return now - _noneUsableSince > Patience
                    ? new AdmissionDecision(false, $"no runner has been usable for {(int)Patience.TotalMinutes} minutes ({string.Join("; ", reasons)})", Refuse: true)
                    : new AdmissionDecision(false, $"waiting for a runner ({string.Join("; ", reasons)})");
            }
            _noneUsableSince = null;

            var fits = candidates.Where(c => c.Assessment.Fits).ToList();
            if (fits.Count > 0)
                return Place(fits.Select((c, i) => (c.State, Score: c.Assessment.FreeMb is { } free ? free * c.State.Site.Config.Weight : -1d, Order: i))
                    .OrderByDescending(c => c.Score).ThenBy(c => c.Order).First().State, requestMb, null);
            var forcible = candidates.Where(c => !c.Assessment.Walled).ToList();
            if (forcible.Count > 0 && Running == 0)
            {
                var (forced, why) = forcible.OrderByDescending(c => c.Assessment.FreeMb ?? long.MinValue).Select(c => (c.State, c.Assessment.Detail)).First();
                return Place(forced, requestMb, $"admitted on runner '{forced.Site.Name}' with nothing else running, though its host says: {why}");
            }
            return new AdmissionDecision(false, $"waiting for a runner ({string.Join("; ", reasons)})");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Ended(string? runner)
    {
        if (runner is not null && Find(runner) is { } state)
            state.Admission.Ended();
    }

    public void Dispose()
    {
        _gate.Dispose();
        foreach (var state in _states)
            state.Admission.Dispose();
    }

    /// <summary>Every runner that answered and is not draining counts as usable; of those, the ones with a session slot are assessed against <paramref name="requestMb"/>. Why each one
    /// cannot take the task goes into <paramref name="reasons"/>; <c>Mismatched</c> counts the runners that answered with an allowlist that lacks a session image.</summary>
    private async Task<(List<(State State, HostAssessment Assessment)> Candidates, int Usable, int Mismatched)> CandidatesAsync(int requestMb, List<string> reasons, CancellationToken ct)
    {
        List<(State State, HostAssessment Assessment)> candidates = [];
        var (usable, mismatched) = (0, 0);
        foreach (var state in _states)
        {
            if (state.Retired)
            {
                reasons.Add($"{state.Site.Name}: retired");
                continue;
            }
            var probe = await ProbeAsync(state, ct);
            if (!probe.Healthy)
            {
                reasons.Add($"{state.Site.Name}: {probe.Why}");
                continue;
            }
            if (probe.Mismatch is { } mismatch)
            {
                mismatched++;
                reasons.Add($"{state.Site.Name}: {mismatch}");
                continue;
            }
            if (probe.Snapshot is { IsDraining: true } draining)
            {
                reasons.Add($"{state.Site.Name}: draining{(draining.StateReason is null ? "" : $" ({draining.StateReason})")}");
                continue;
            }
            usable++;
            if (state.Site.Config.MaxSessions is { } max && state.Admission.Running >= max)
            {
                reasons.Add($"{state.Site.Name}: {state.Admission.Running} of {max} sessions running");
                continue;
            }
            var assessment = state.Admission.Assess(probe.Snapshot, requestMb);
            if (!assessment.Known && !state.SaidUnknown)
            {
                state.SaidUnknown = true;
                _log?.Invoke($"admission: runner '{state.Site.Name}' reports neither memory nor load; tasks are placed on it by count only");
            }
            candidates.Add((state, assessment));
            if (!assessment.Fits)
                reasons.Add($"{state.Site.Name}: {assessment.Detail}");
        }
        return (candidates, usable, mismatched);
    }

    private static AdmissionDecision Place(State state, int requestMb, string? detail)
    {
        state.Admission.Commit(requestMb);
        return new AdmissionDecision(true, detail, state.Site.Name);
    }

    private State NewState(PoolSite site) =>
        new(site, new HostAdmission(site.Host ?? new NoHost(), new DrivenAdmission(site.Config.ReserveMb ?? _admissionDefaults.ReserveMb, _admissionDefaults.MaxLoadPerCpu), Interval, _time));

    private State? Find(string name) => _states.FirstOrDefault(s => s.Site.Name == name);

    private async Task<Probe> ProbeAsync(State state, CancellationToken ct, bool sweep = true)
    {
        var now = _time.GetUtcNow();
        if (now < state.DownUntil)
            return new Probe(false, null, $"unreachable ({state.Why}), asked again in {(int)Math.Ceiling((state.DownUntil - now).TotalSeconds)} s");
        if (state.Probed is { } at && now - at < HealthTtl)
            return new Probe(true, state.Snapshot, null, state.Mismatch);

        HostSnapshot? snapshot = null;
        string? mismatch = null;
        try
        {
            if (state.Site.Host is { } host)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(_probeTimeout);
                try
                {
                    mismatch = await ImageAllowlist.CheckAsync(host, state.Site.Images, timeout.Token);
                    snapshot = await host.ReadAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"no answer in {_probeTimeout.TotalSeconds:0.#} s");
                }
            }
            if (sweep && state.NeedsSweep && Sweep is { } sweeper)
            {
                await sweeper(state.Site, ct);
                state.NeedsSweep = false;
            }
        }
        catch (JsonException)
        {
            // A runner newer than the server answers with a member this server does not know: it is up; it is judged by count.
            snapshot = null;
        }
        catch (Exception e) when (e is ChargehandException or HttpRequestException or TimeoutException or IOException)
        {
            Down(state, e.Message);
            return new Probe(false, null, $"unreachable ({e.Message}), asked again in {(int)Math.Ceiling((state.DownUntil - _time.GetUtcNow()).TotalSeconds)} s");
        }
        if (state.Failures > 0)
            _log?.Invoke($"runner '{state.Site.Name}' answers again");
        if (mismatch != state.Mismatch)
            _log?.Invoke(mismatch is null ? $"runner '{state.Site.Name}' carries the session images again" : $"runner '{state.Site.Name}': {mismatch}");
        (state.Failures, state.Snapshot, state.Mismatch, state.Probed) = (0, snapshot, mismatch, now);
        return new Probe(true, snapshot, null, mismatch);
    }

    private void Down(State state, string why)
    {
        state.Failures++;
        var backoff = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, FirstBackoff.Ticks << Math.Min(state.Failures - 1, 4)));
        (state.DownUntil, state.Why, state.Probed) = (_time.GetUtcNow() + backoff, why, null);
        _log?.Invoke($"runner '{state.Site.Name}' skipped for {backoff.TotalSeconds:0} s: {why}");
    }

    private sealed class NoHost : IHostSource
    {
        public Task<HostSnapshot?> ReadAsync(CancellationToken ct) => Task.FromResult<HostSnapshot?>(null);
    }
}
