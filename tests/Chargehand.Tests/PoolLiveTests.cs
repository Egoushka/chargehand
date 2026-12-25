using Chargehand.Contracts;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>A live worker's numbers come from the events of its run, not from the pool's own count, which is written when the run ends.</summary>
public sealed class PoolLiveTests
{
    private static PoolLiveWorker Worker(string id, long stored = 0) => new(id, new PoolScope("owner/repo", "docs"), stored, DateTimeOffset.UnixEpoch, 1);

    private static RunStatus Progress(string task, long? tokens) =>
        RunStatus.Of("run-1", RunState.Running, RunEventKind.SessionProgress) with { TaskId = task, Tokens = tokens };

    [Fact]
    public void A_running_worker_reads_the_newest_count_of_its_own_task()
    {
        using var run = new RunHandle("run-1", CancellationToken.None) { IsBatch = true };
        run.Publish(Progress("w-1", 12_000));
        run.Publish(Progress("w-2", 700));
        run.Publish(Progress("w-1", 48_000));
        run.Publish(Progress("w-1", null));

        var readings = PoolLive.Readings([run]);

        Assert.Equal(48_000, PoolLive.Tokens(Worker("w-1"), readings));
        Assert.Equal(700, PoolLive.Tokens(Worker("w-2"), readings));
    }

    [Fact]
    public void The_count_includes_cache_reads_and_writes()
    {
        using var run = new RunHandle("run-1", CancellationToken.None) { IsBatch = true };
        run.Publish(Progress("w-1", 190) with { CacheRead = 2_282_229, CacheWrite = 175_214 });

        Assert.Equal(2_457_633, PoolLive.Tokens(Worker("w-1"), PoolLive.Readings([run])));
    }

    [Fact]
    public void A_worker_with_no_reading_has_no_count_instead_of_zero()
    {
        using var run = new RunHandle("run-1", CancellationToken.None) { IsBatch = true };
        run.Publish(RunStatus.Of("run-1", RunState.Running, RunEventKind.ContainerStarted) with { TaskId = "w-1" });

        Assert.Null(PoolLive.Tokens(Worker("w-1"), PoolLive.Readings([run])));
        Assert.Equal(900, PoolLive.Tokens(Worker("w-1", stored: 900), PoolLive.Readings([])));
    }

    [Fact]
    public async Task The_line_and_the_overview_leave_the_count_out_until_there_is_a_reading()
    {
        await using var rig = await ConsoleRig.StartAsync(pool: dir => new TaskPoolSettings(Database: Path.Combine(dir, "pool.db")));
        using var store = SqlitePoolStore.Open(Path.Combine(rig.Root, "pool.db"));
        var pool = new TaskPool(store, new TaskPoolSettings(), [], new AcceptingStarter(), rig.Clock);
        Assert.Null((await pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "One", "body", 0, null), default)).Refusal);
        var worker = (await pool.TickAsync(default)).Worker!;

        var line = Assert.Single((await ConsoleRig.Get(rig.Owner, "/v1/pool/items")).GetProperty("workers").EnumerateArray());
        var overview = Assert.Single((await ConsoleRig.Get(rig.Owner, "/v1/overview")).GetProperty("pool").GetProperty("workers").EnumerateArray());

        Assert.Equal(worker, line.GetProperty("id").GetString());
        Assert.False(line.TryGetProperty("tokens", out _));
        Assert.False(overview.TryGetProperty("tokens", out _));
    }

    private sealed class AcceptingStarter : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }
}
