using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public class PoolServiceStartTests
{
    private sealed class AcceptingStarter : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private sealed class RefusingStarter(string reason) : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(reason);
    }

    [Fact]
    public async Task A_held_tick_says_why_the_starter_refused()
    {
        var dir = Directory.CreateTempSubdirectory("pool-held").FullName;
        try
        {
            using var store = SqlitePoolStore.Open(Path.Combine(dir, "pool.db"));
            var pool = new TaskPool(store, new TaskPoolSettings(WorkerTokens: 1000, MaxOpenDecisions: 3), [], new RefusingStarter("the account is out of room"), TimeProvider.System);
            await pool.EnqueueAsync(new EnqueueRequest("o/r", "a", "one", "body", 0, null), CancellationToken.None);
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var service = new PoolService(pool, _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()), lines.Enqueue, TimeSpan.FromMilliseconds(20));

            await service.StartAsync(CancellationToken.None);
            await Task.Delay(300);
            await service.StopAsync(CancellationToken.None);

            Assert.Contains(lines, l => l.Contains("held o/r a: starter") && l.Contains("the account is out of room"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_server_ticks_its_pool_unless_told_otherwise() => Assert.True(new ServerSettings(0, "key", "presets").PoolLoop);

    [Fact]
    public async Task A_service_without_its_loop_settles_on_start_and_leaves_the_ticks_to_the_caller()
    {
        var dir = Directory.CreateTempSubdirectory("pool-no-loop").FullName;
        try
        {
            using var store = SqlitePoolStore.Open(Path.Combine(dir, "pool.db"));
            var pool = new TaskPool(store, new TaskPoolSettings(WorkerTokens: 1000, MaxOpenDecisions: 3), [], new AcceptingStarter(), TimeProvider.System);
            await pool.EnqueueAsync(new EnqueueRequest("o/r", "a", "one", "body", 0, null), CancellationToken.None);
            var worker = (await pool.TickAsync(CancellationToken.None)).Worker!;
            using var service = new PoolService(pool, _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()), _ => { }, loop: false);

            await service.StartAsync(CancellationToken.None);

            Assert.True(service.Loop.IsCompleted);
            Assert.DoesNotContain(await store.WorkersAsync(CancellationToken.None), w => w.Id == worker && w.ReleasedAt is null);
            await service.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Starting_the_service_has_released_the_workers_of_a_stopped_process_when_it_returns()
    {
        var dir = Directory.CreateTempSubdirectory("pool-start").FullName;
        try
        {
            using var store = SqlitePoolStore.Open(Path.Combine(dir, "pool.db"));
            var pool = new TaskPool(store, new TaskPoolSettings(WorkerTokens: 1000, MaxOpenDecisions: 3), [], new AcceptingStarter(), TimeProvider.System);
            await pool.EnqueueAsync(new EnqueueRequest("o/r", "a", "one", "body", 0, null), CancellationToken.None);
            var worker = (await pool.TickAsync(CancellationToken.None)).Worker!;
            Assert.NotNull(worker);
            using var service = new PoolService(pool, _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()), _ => { }, TimeSpan.FromHours(1));

            await service.StartAsync(CancellationToken.None);

            Assert.DoesNotContain(await store.WorkersAsync(CancellationToken.None), w => w.Id == worker && w.ReleasedAt is null);
            await service.StopAsync(CancellationToken.None);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
