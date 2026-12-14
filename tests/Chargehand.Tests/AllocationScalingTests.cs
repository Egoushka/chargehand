using Chargehand.Kernel;
using Chargehand.Modules.Oversight.Api;
using Xunit.Abstractions;

namespace Chargehand.Tests;

/// <summary>What a request costs must follow the request, not the size of what the server has stored: the server served about 60 requests a minute and allocated 14 GB doing it, because the console's batch route and
/// run list read and decoded the whole learning file and every run record on each call. A route is measured at two store sizes; its allocation per call may not grow with the store.</summary>
[Collection("Allocation")]
public class AllocationScalingTests(ITestOutputHelper output)
{
    private const int Small = 20;
    private const int Large = 400;

    private static async Task SeedAsync(ConsoleRig rig, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            var batch = $"filler-{i}";
            await ConsoleSeed.BatchAsync(rig, batch, null, new SeedTask("t1", Goal: "Add a retry", PrUrl: "https://example.test/o/r/pull/7", Branch: "b", Artifacts: [ConsoleSeed.Inline("branch", new { branch = "b" })]));
            await ConsoleSeed.LearnAsync(rig, ConsoleSeed.Learned(batch, "t1", pr: ConsoleSeed.Pull(i + 100)));
        }
    }

    /// <summary>The middle value: a collection that happens to fall in one call clears the weakly held decoded records, so that one call decodes them again; the other calls show what a call costs.</summary>
    private static long Median(List<long> values) => values.Order().ElementAt(values.Count / 2);

    /// <summary>Bytes allocated per call (the median of ten), after a few calls to warm the route. With <paramref name="between"/> something is written before each call, so the call finds the store changed.</summary>
    private static async Task<long> PerCallAsync(HttpClient http, string path, Func<int, Task>? between = null)
    {
        for (var warm = 0; warm < 3; warm++)
            await ConsoleRig.Text(http, path);
        const int calls = 10;
        List<long> each = [];
        for (var i = 0; i < calls; i++)
        {
            if (between is not null)
                await between(i);
            var before = GC.GetTotalAllocatedBytes(precise: true);
            await ConsoleRig.Text(http, path);
            each.Add(GC.GetTotalAllocatedBytes(precise: true) - before);
        }
        return Median(each);
    }

    [Theory]
    [InlineData("/v1/batches/filler-3")]
    [InlineData("/v1/runs")]
    [InlineData("/v1/runs?limit=5")]
    public async Task A_read_route_allocates_the_same_whatever_the_store_holds(string path)
    {
        await using var rig = await ConsoleRig.StartAsync();
        await SeedAsync(rig, 0, Small);
        var small = await PerCallAsync(rig.Owner, path);
        await SeedAsync(rig, Small, Large);
        var large = await PerCallAsync(rig.Owner, path);
        output.WriteLine($"{path}: {Small} batches {small:N0} B/call, {Large} batches {large:N0} B/call, x{(double)large / small:F2}");
        Assert.True(large < small * 2, $"{path} allocated {small:N0} B per call over {Small} batches and {large:N0} B over {Large}: its cost grows with the store");
    }

    /// <summary>A write makes the next read take in the new line: that is the cost of the line, so the records decoded per call must not follow the size of the file. (Building the in-memory views again after a
    /// write still costs in proportion to the runs held; the measured bytes are printed, not asserted.)</summary>
    [Theory]
    [InlineData("/v1/batches/filler-3")]
    [InlineData("/v1/runs")]
    public async Task A_read_after_a_write_decodes_only_what_the_write_added(string path)
    {
        await using var rig = await ConsoleRig.StartAsync();
        var written = 1000;
        Task Write(int _) => SeedAsync(rig, written, ++written);
        await SeedAsync(rig, 0, Small);
        var (smallBytes, smallDecoded) = await DecodedPerCallAsync(rig.Owner, path, Write);
        await SeedAsync(rig, Small, Large);
        var (largeBytes, largeDecoded) = await DecodedPerCallAsync(rig.Owner, path, Write);
        output.WriteLine($"{path} after a write: {Small} batches {smallBytes:N0} B/call, {smallDecoded} decodes/call, {Large} batches {largeBytes:N0} B/call, {largeDecoded} decodes/call");
        Assert.True(largeDecoded <= smallDecoded, $"{path} decoded {smallDecoded} records per call over {Small} batches and {largeDecoded} over {Large} when each call followed a write: it reads the whole file again");
    }

    private static async Task<(long Bytes, long Decoded)> DecodedPerCallAsync(HttpClient http, string path, Func<int, Task> between)
    {
        for (var warm = 0; warm < 3; warm++)
            await ConsoleRig.Text(http, path);
        const int calls = 10;
        List<long> bytes = [], decoded = [];
        for (var i = 0; i < calls; i++)
        {
            await between(i);
            var counters = WorkCounters.Snapshot();
            var before = GC.GetTotalAllocatedBytes(precise: true);
            await ConsoleRig.Text(http, path);
            bytes.Add(GC.GetTotalAllocatedBytes(precise: true) - before);
            decoded.Add(WorkCounters.Growth(counters, WorkCounters.Snapshot()).Where(g => g.Source is "learning decode" or "runlog load").Sum(g => g.Count));
        }
        return (Median(bytes), Median(decoded));
    }
}

/// <summary>Allocation and work counters are process-wide: no other test may run while these measure.</summary>
[CollectionDefinition("Allocation", DisableParallelization = true)]
public sealed class AllocationCollection;
