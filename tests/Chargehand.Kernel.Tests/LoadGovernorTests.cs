namespace Chargehand.Kernel.Tests;

/// <summary>Admission from live load: the same governor admits or holds as the probes say, and nothing in it is a fixed count.</summary>
public class LoadGovernorTests
{
    private sealed class Dial(string name, LoadReading? value) : ILoadProbe
    {
        public LoadReading? Value { get; set; } = value;

        public string Name => name;

        public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => ValueTask.FromResult(Value);
    }

    private static LoadReading Load(double used, double cores = 8) => new(used, cores, 1);

    [Theory]
    [InlineData("1.20 0.80 0.60 2/345 6789", 1.2)]
    [InlineData("{ 2.50 1.10 0.90 }", 2.5)]
    public async Task The_load_probe_reads_the_linux_file_and_the_macos_sysctl_shape(string text, double load)
    {
        var reading = await new ProcLoadProbe(() => text, 4).ReadAsync(CancellationToken.None);
        Assert.Equal((load, 4), (reading!.Value.Used, reading.Value.Capacity));
    }

    [Fact]
    public async Task A_load_the_host_does_not_say_is_unknown_not_idle()
    {
        Assert.Null(await new ProcLoadProbe(() => throw new FileNotFoundException("/proc/loadavg"), 4).ReadAsync(CancellationToken.None));
        Assert.Null(await new ProcLoadProbe(() => null, 4).ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Low_load_admits_every_start_the_box_has_room_for_and_holds_the_rest()
    {
        var load = new Dial("load", Load(0.5));
        var governor = new LoadGovernor([load]);
        var admitted = 0;
        while ((await governor.TryStartAsync(false, CancellationToken.None)).Admit)
        {
            admitted++;
            Assert.True(admitted < 100, "a governor on a quiet box must still stop when its starts fill the processors");
        }
        // Eight processors and a load of 0.5: eight starts fit while the ones not yet visible in the load count at one each.
        Assert.Equal(8, admitted);
    }

    [Fact]
    public async Task A_peek_answers_as_a_start_would_and_counts_nothing()
    {
        var load = new Dial("load", Load(8));
        var governor = new LoadGovernor([load]);
        for (var i = 0; i < 5; i++)
            Assert.True((await governor.PeekAsync(false, CancellationToken.None)).Admit, "with nothing running a peek admits, however often it is asked");
        Assert.Equal(0, governor.Running);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
        var held = await governor.PeekAsync(false, CancellationToken.None);
        Assert.False(held.Admit);
        Assert.Contains("load", held.Detail);
        Assert.Equal(1, governor.Running);
        load.Value = Load(2);
        Assert.True((await governor.PeekAsync(false, CancellationToken.None)).Admit);
        Assert.Equal(1, governor.Running);
    }

    [Fact]
    public async Task Peeks_leave_the_unsettled_starts_for_the_next_real_start_to_count()
    {
        var governor = new LoadGovernor([new Dial("load", Load(7))]);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
        for (var i = 0; i < 3; i++)
            Assert.False((await governor.PeekAsync(false, CancellationToken.None)).Admit);
        Assert.False((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
    }

    [Fact]
    public async Task Load_at_the_processor_count_holds_and_under_it_admits()
    {
        var load = new Dial("load", Load(8));
        var governor = new LoadGovernor([load]);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit, "with nothing running, one start is never held for load others cause");
        var held = await governor.TryStartAsync(false, CancellationToken.None);
        Assert.False(held.Admit);
        Assert.Contains("load", held.Detail);
        load.Value = Load(6.9);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
    }

    [Fact]
    public async Task The_same_load_admits_more_on_more_processors()
    {
        var small = new LoadGovernor([new Dial("load", Load(2, 4))]);
        var large = new LoadGovernor([new Dial("load", Load(2, 32))]);
        Assert.Equal(2, await Fill(small));
        Assert.Equal(30, await Fill(large));
    }

    [Fact]
    public async Task Probes_that_cannot_answer_are_ignored_and_never_hold()
    {
        var governor = new LoadGovernor([new Dial("ci", null), new Dial("load", Load(1)), new ThrowingProbe()]);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
    }

    [Fact]
    public async Task With_no_probe_answering_one_start_runs_at_a_time()
    {
        var governor = new LoadGovernor([new Dial("load", null)]);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
        Assert.False((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
        governor.Ended();
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
    }

    [Fact]
    public async Task A_long_CI_queue_holds_even_when_the_load_is_low()
    {
        var queue = new Dial("ci queue", new LoadReading(9, 3));
        var governor = new LoadGovernor([new Dial("load", Load(0.2)), queue]);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
        var held = await governor.TryStartAsync(false, CancellationToken.None);
        Assert.False(held.Admit);
        Assert.Contains("ci queue", held.Detail);
        queue.Value = new LoadReading(1, 3);
        Assert.True((await governor.TryStartAsync(false, CancellationToken.None)).Admit);
    }

    [Fact]
    public async Task With_nothing_running_one_start_is_admitted_even_under_full_load_and_the_next_is_held()
    {
        var governor = new LoadGovernor([new Dial("load", Load(50))]);
        Assert.True((await governor.TryStartAsync(true, CancellationToken.None)).Admit);
        Assert.False((await governor.TryStartAsync(true, CancellationToken.None)).Admit);
    }

    [Fact]
    public async Task An_operator_ceiling_holds_below_what_the_load_allows()
    {
        var governor = new LoadGovernor([new Dial("load", Load(0))], ceiling: 2);
        Assert.Equal(2, await Fill(governor));
    }

    [Fact]
    public async Task How_soon_a_held_start_asks_again_follows_the_load_trend()
    {
        var load = new Dial("load", Load(0));
        var time = new StepTime();
        var governor = new LoadGovernor([load], time: time);
        await governor.TryStartAsync(false, CancellationToken.None);
        load.Value = Load(40);
        var first = await governor.TryStartAsync(false, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(10));
        load.Value = Load(30);
        var falling = await governor.TryStartAsync(false, CancellationToken.None);
        Assert.False(falling.Admit);
        // 30 on 8: falls 1 a second, needs 22 more; it asks again halfway, about 11 s.
        Assert.InRange(falling.RecheckAfter.TotalSeconds, 10, 12);
        Assert.True(first.RecheckAfter < falling.RecheckAfter);
    }

    [Fact]
    public async Task A_waiting_start_is_released_when_the_load_clears()
    {
        var load = new Dial("load", Load(20));
        var governor = new LoadGovernor([load]);
        await governor.TryStartAsync(false, CancellationToken.None);
        var waiting = governor.WaitToStartAsync(false, CancellationToken.None);
        while (governor.Holds < 1)
            await Task.Yield();
        Assert.False(waiting.IsCompleted);
        load.Value = Load(1);
        await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, governor.Running);
    }

    private static async Task<int> Fill(LoadGovernor governor)
    {
        var n = 0;
        while (n < 1000 && (await governor.TryStartAsync(false, CancellationToken.None)).Admit)
            n++;
        return n;
    }

    private sealed class ThrowingProbe : ILoadProbe
    {
        public string Name => "broken";

        public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => throw new InvalidOperationException("no");
    }

    private sealed class StepTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
