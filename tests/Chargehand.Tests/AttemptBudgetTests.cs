using Chargehand.Kernel;
using Chargehand.Modules.Evaluation.Api;

namespace Chargehand.Tests;

/// <summary>Derived N (docs/specs/2026-11-30-best-of-n.md, wiring slice W1 to W5): the attempts come from the live load, never a constant.</summary>
public class AttemptBudgetTests
{
    private sealed class FakeGovernor(int admits) : ILoadGovernor
    {
        public int Asked;
        public int Ended_;
        public int Running => 0;

        public Task<LoadVerdict> PeekAsync(bool serving, CancellationToken ct) => Task.FromResult(new LoadVerdict(true, TimeSpan.Zero));

        public Task<LoadVerdict> TryStartAsync(bool serving, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref Asked);
            return Task.FromResult(n <= admits ? new LoadVerdict(true, TimeSpan.Zero) : new LoadVerdict(false, TimeSpan.FromSeconds(1), "full"));
        }

        public void Ended() => Interlocked.Increment(ref Ended_);

        public Task WaitToStartAsync(bool serving, CancellationToken ct) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 3)]
    public async Task N_is_one_plus_the_extras_the_governor_admits_before_its_first_hold(int admits, int expected)
    {
        var governor = new FakeGovernor(admits);
        var slots = await AttemptSlots.AcquireAsync(governor, 9, default);
        Assert.Equal(expected, slots.Count);
        Assert.Equal("full", slots.HeldBy);
    }

    [Fact]
    public async Task N_never_exceeds_the_cap_and_a_governor_with_room_is_not_asked_past_it()
    {
        var governor = new FakeGovernor(100);
        var slots = await AttemptSlots.AcquireAsync(governor, 3, default);
        Assert.Equal(3, slots.Count);
        Assert.Equal(2, governor.Asked);
        Assert.Null(slots.HeldBy);
        Assert.Equal(4, (await AttemptSlots.AcquireAsync(null, 4, default)).Count);
    }

    [Fact]
    public async Task Every_admitted_extra_is_released_once()
    {
        var governor = new FakeGovernor(2);
        var slots = await AttemptSlots.AcquireAsync(governor, 9, default);
        slots.Release();
        slots.Release();
        Assert.Equal(2, governor.Ended_);
    }

    [Fact]
    public async Task A_throwing_attempt_still_releases_the_extras()
    {
        var governor = new FakeGovernor(2);
        var options = new BestOfNOptions(["free/a", "free/b", "free/c"], new HashSet<string> { "free/a", "free/b", "free/c" }, "paid/sonnet");
        var runner = new Throwing();
        var record = await new BestOfN(options, runner, new Paying(), governor: governor).RunAsync("t", false, default);
        Assert.Equal(3, record.N);
        Assert.Equal(2, governor.Ended_);
    }

    [Fact]
    public async Task A_hot_ci_queue_holds_the_extras_and_a_probe_that_cannot_answer_does_not()
    {
        var queued = 0.0;
        var ci = new DelegateLoadProbe("ci-queue", _ => ValueTask.FromResult<LoadReading?>(new LoadReading(queued, 4)));
        var silent = new DelegateLoadProbe("ci-queue", _ => ValueTask.FromResult<LoadReading?>(null));
        var own = new LoadGovernor([ci]);
        await own.TryStartAsync(false, default); // the task's own slot
        queued = 9;
        Assert.Equal(1, (await AttemptSlots.AcquireAsync(own, 3, default)).Count);

        var quiet = new LoadGovernor([ci]);
        queued = 0;
        await quiet.TryStartAsync(false, default);
        Assert.True((await AttemptSlots.AcquireAsync(quiet, 3, default)).Count > 1);

        var unknown = new LoadGovernor([silent]);
        await unknown.TryStartAsync(false, default);
        // Nothing answers: the governor runs one start at a time, so no extra is admitted.
        Assert.Equal(1, (await AttemptSlots.AcquireAsync(unknown, 3, default)).Count);
    }

    private sealed class Paying : IAttemptRunner
    {
        public Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct) =>
            Task.FromResult(new AttemptResult(model, false, true, new TokenCounts(1, 1, 0, 0, 0)));
    }

    private sealed class Throwing : IAttemptRunner
    {
        public Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct) => throw new InvalidOperationException("boom");
    }
}
