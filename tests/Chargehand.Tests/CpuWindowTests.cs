using Chargehand.Modules.Runners.Api;

namespace Chargehand.Tests;

/// <summary>The measured-CPU rule behind lease room: the aggregate line of <c>/proc/stat</c> and the window between two samples of it.</summary>
public class CpuWindowTests
{
    private const string Stat = "cpu  100 10 50 800 20 5 5 10 0 0\ncpu0 50 5 25 400 10 2 3 5 0 0\ncpu1 50 5 25 400 10 3 2 5 0 0\nintr 1 2 3\n";

    [Fact]
    public void The_aggregate_line_gives_free_ticks_as_idle_iowait_and_nice_and_all_of_them_as_total()
    {
        var ticks = CpuTicks.Parse(Stat);

        Assert.Equal(new CpuTicks(10 + 800 + 20, 100 + 10 + 50 + 800 + 20 + 5 + 5 + 10, 2, 10), ticks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("intr 1 2 3\n")]
    [InlineData("cpu  1 2 x 4\ncpu0 1 2 3 4\n")]
    public void Text_without_a_readable_cpu_line_gives_nothing(string? text) => Assert.Null(CpuTicks.Parse(text));

    [Fact]
    public void A_box_idle_for_a_quarter_of_a_four_core_window_has_one_free_core()
    {
        var window = new CpuWindow();
        window.Observe(new CpuTicks(0, 0, 4));

        var read = window.Observe(new CpuTicks(1000, 4000, 4));

        Assert.Equal(1.0, read!.FreeCores, 3);
        Assert.Equal(10.0, read.WindowSeconds, 3);
    }

    [Fact]
    public void Niced_time_is_free_for_a_run_but_not_idle_and_both_stop_at_the_cap()
    {
        var window = new CpuWindow();
        window.Observe(new CpuTicks(0, 0, 4));

        var read = window.Observe(new CpuTicks(3000, 4000, 4, Nice: 2000), cap: 2);

        Assert.Equal(2.0, read!.FreeCores, 3);
        Assert.Equal(1.0, read.IdleCores, 3);
    }

    [Fact]
    public void A_single_look_has_no_reading_and_a_window_under_the_shortest_keeps_the_last_one()
    {
        var window = new CpuWindow();
        Assert.Null(window.Observe(new CpuTicks(0, 0, 4)));
        Assert.True(window.HasEarlier);
        Assert.Null(window.Observe(new CpuTicks(10, 40, 4)));

        var read = window.Observe(new CpuTicks(400, 800, 4));
        var again = window.Observe(new CpuTicks(400, 801, 4));

        Assert.InRange(read!.FreeCores, 2.0, 2.1);
        Assert.InRange(again!.FreeCores, 2.0, 2.1);
    }

    [Fact]
    public void The_base_is_the_newest_sample_a_second_of_cpu_time_old()
    {
        var window = new CpuWindow();
        window.Observe(new CpuTicks(0, 0, 4));
        window.Observe(new CpuTicks(0, 400, 4));
        window.Observe(new CpuTicks(400, 800, 4));

        var read = window.Observe(new CpuTicks(800, 1200, 4));

        Assert.Equal(4.0, read!.FreeCores, 3);
        Assert.Equal(1.0, read.WindowSeconds, 3);
    }

    [Fact]
    public void Counters_that_go_back_start_over_and_the_cap_limits_the_cores()
    {
        var window = new CpuWindow();
        window.Observe(new CpuTicks(0, 0, 8));
        Assert.NotNull(window.Observe(new CpuTicks(800, 800, 8), cap: 2));
        Assert.Equal(2.0, window.Observe(new CpuTicks(1600, 1600, 8), cap: 2)!.FreeCores, 3);

        Assert.Null(window.Observe(new CpuTicks(5, 10, 8)));
    }
}
