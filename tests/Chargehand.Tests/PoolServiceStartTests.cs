using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public class PoolServiceStartTests
{
    private sealed class AcceptingStarter : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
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
