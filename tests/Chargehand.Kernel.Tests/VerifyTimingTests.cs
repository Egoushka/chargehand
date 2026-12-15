namespace Chargehand.Kernel.Tests;

/// <summary>Issue 1305: a verification's allowance comes from what the repository's own earlier runs took and from the live host, never from a number in settings.</summary>
public class VerifyTimingTests
{
    private static readonly LoadReading Idle = new(0, 4);

    private static TimeSpan[] Seconds(params int[] seconds) => [.. seconds.Select(s => TimeSpan.FromSeconds(s))];

    [Fact]
    public void Three_earlier_passes_of_40_50_and_60_seconds_give_the_slowest_plus_the_spread()
    {
        Assert.Equal(TimeSpan.FromSeconds(80), VerifyTiming.Derive(Seconds(40, 50, 60), Idle));
    }

    [Fact]
    public void A_lone_or_all_equal_history_has_no_spread_so_it_doubles()
    {
        Assert.Equal(TimeSpan.FromSeconds(100), VerifyTiming.Derive(Seconds(50), Idle));
        Assert.Equal(TimeSpan.FromSeconds(100), VerifyTiming.Derive(Seconds(50, 50, 50), Idle));
    }

    [Fact]
    public void A_host_busier_than_its_cores_stretches_the_allowance_in_proportion()
    {
        Assert.Equal(TimeSpan.FromSeconds(160), VerifyTiming.Derive(Seconds(40, 50, 60), new LoadReading(8, 4)));
        Assert.Equal(VerifyTiming.Derive(Seconds(40, 50, 60), Idle), VerifyTiming.Derive(Seconds(40, 50, 60), new LoadReading(3, 4)));
    }

    [Fact]
    public void With_no_history_the_allowance_comes_from_the_live_host()
    {
        Assert.Equal(TimeSpan.FromMinutes(4), VerifyTiming.Derive([], Idle));
        Assert.Equal(TimeSpan.FromMinutes(16), VerifyTiming.Derive([], new LoadReading(16, 16)));
        Assert.Equal(TimeSpan.FromMinutes(2), VerifyTiming.Derive([], new LoadReading(0, 2)));
        Assert.Equal(TimeSpan.FromMinutes(4), VerifyTiming.Derive([], new LoadReading(4, 2)));
    }

    [Fact]
    public void Recorded_passes_are_read_back_per_repository_and_the_file_names_no_repository()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("chargehand-timing-").FullName, "history");
        var timing = new VerifyTiming(file, () => Idle);
        foreach (var seconds in new[] { 40, 50, 60 })
            timing.Record("https://example.test/o/one.git", TimeSpan.FromSeconds(seconds));
        timing.Record("https://example.test/o/two.git", TimeSpan.FromSeconds(7));

        Assert.Equal(TimeSpan.FromSeconds(80), timing.For("https://example.test/o/one.git"));
        Assert.Equal(TimeSpan.FromSeconds(14), timing.For("https://example.test/o/two.git"));
        Assert.Equal(TimeSpan.FromMinutes(4), timing.For("https://example.test/o/new.git"));
        Assert.DoesNotContain("example.test", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void A_history_that_cannot_be_read_leaves_the_allowance_to_the_host()
    {
        var timing = new VerifyTiming(Path.Combine(Directory.CreateTempSubdirectory("chargehand-timing-").FullName, "absent"), () => Idle);
        Assert.Equal(TimeSpan.FromMinutes(4), timing.For("r"));
    }
}
