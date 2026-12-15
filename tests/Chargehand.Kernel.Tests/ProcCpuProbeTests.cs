namespace Chargehand.Kernel.Tests;

/// <summary>Busy cores from measured CPU time, not the load average: a box whose threads queue behind container quotas while its cores idle reads as having room.</summary>
public class ProcCpuProbeTests
{
    private static string Stat(long user, long nice, long system, long idle, long iowait, int cores = 4) =>
        $"cpu  {user} {nice} {system} {idle} {iowait} 0 0 0 0 0\n" + string.Concat(Enumerable.Range(0, cores).Select(i => $"cpu{i} 0 0 0 0 0 0 0 0 0 0\n")) + "intr 1\n";

    private sealed class Fixed(double used) : ILoadProbe
    {
        public string Name => "load";

        public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => ValueTask.FromResult<LoadReading?>(new LoadReading(used, 4, 1));
    }

    [Fact]
    public async Task Busy_cores_come_from_the_cpu_time_between_two_looks_while_the_load_average_says_full()
    {
        var text = Stat(0, 0, 0, 0, 0);
        var probe = new ProcCpuProbe(() => text, new Fixed(43));

        var first = await probe.ReadAsync(CancellationToken.None);
        // one second on 4 cores = 400 ticks: 100 user, 50 nice, 50 system, 150 idle, 50 iowait. Free = nice + idle + iowait = 250 of 400 = 2.5 cores; busy 1.5.
        text = Stat(100, 50, 50, 150, 50);
        var second = await probe.ReadAsync(CancellationToken.None);

        Assert.Equal(43, first!.Value.Used);
        Assert.Equal((1.5, 4.0), (second!.Value.Used, second.Value.Capacity));
    }

    [Fact]
    public async Task A_window_shorter_than_a_fifth_of_a_second_keeps_the_last_reading()
    {
        var text = Stat(0, 0, 0, 0, 0);
        var probe = new ProcCpuProbe(() => text, new Fixed(43));
        await probe.ReadAsync(CancellationToken.None);
        text = Stat(400, 0, 0, 0, 0);
        var full = await probe.ReadAsync(CancellationToken.None);
        // 40 more ticks over 4 cores is a tenth of a second: too short, the full reading stands.
        text = Stat(400, 0, 0, 40, 0);
        var after = await probe.ReadAsync(CancellationToken.None);

        Assert.Equal(4, full!.Value.Used);
        Assert.Equal(4, after!.Value.Used);
    }

    [Fact]
    public async Task A_host_with_no_cpu_time_answers_with_the_load_average()
    {
        var probe = new ProcCpuProbe(() => null, new Fixed(3));

        Assert.Equal(3, (await probe.ReadAsync(CancellationToken.None))!.Value.Used);
        Assert.Null(probe.Read());
    }

    [Fact]
    public async Task Counters_that_go_back_start_the_window_over()
    {
        var text = Stat(1000, 0, 0, 1000, 0);
        var probe = new ProcCpuProbe(() => text, new Fixed(9));
        await probe.ReadAsync(CancellationToken.None);
        text = Stat(10, 0, 0, 10, 0);

        Assert.Equal(9, (await probe.ReadAsync(CancellationToken.None))!.Value.Used);
    }
}
