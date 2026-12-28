using Chargehand.Automation;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Pool.Api;
using Microsoft.Extensions.DependencyInjection;

namespace Chargehand.Server;

/// <summary>Registers the task pool (ADR 0099) when the profile has <c>http.pool</c>: the store, the pool with its decisions valve, and the governor.</summary>
internal static class PoolRegistration
{
    public static void AddPool(IServiceCollection services, ServerSettings settings, IRunLog log, Chargehand.Driven.DrivenRun? driven, AccountSettings? account)
    {
        if (settings.Pool is not { } pool)
            return;
        var path = pool.Database ?? throw new InvalidOperationException("http.pool needs a database path (pool.db beside the run log)");
        Action<string> write = line => System.Console.Error.WriteLine("chargehand serve: " + line);
        services.AddSingleton(_ => SqlitePoolStore.Open(path));
        services.AddSingleton(_ => new PoolBreakerCheck(settings.Events?.Log, settings.Clock ?? TimeProvider.System));
        services.AddSingleton(sp => new PoolRunStarter(sp.GetRequiredService<RunService>(), account, settings.Profile?.Automation?.Github?.Repositories,
            sp.GetRequiredService<TaskPool>, pool, write, sp.GetRequiredService<PoolBreakerCheck>(), clones: settings.PoolClones));
        if (driven is not null)
            services.AddSingleton(new PoolOtherRuns(driven.LiveBatches, [.. settings.Profile?.Automation?.Github?.Repositories?.Keys ?? Enumerable.Empty<string>()]));
        if (driven?.Records is { } records)
            services.AddSingleton(_ => new PoolQuiet(records.Root, records.ReadEvents, settings.Clock ?? TimeProvider.System));
        services.AddSingleton(sp => WindowCheck(log, sp.GetRequiredService<SqlitePoolStore>(), settings.Clock ?? TimeProvider.System));
        services.AddSingleton(sp =>
        {
            var runs = sp.GetRequiredService<RunService>();
            var dismissals = settings.InboxDismissalsPath is { } file ? new InboxDismissals(file) : null;
            var context = new ConsoleContext(settings, runs, log, driven, new SecretPresence(settings.SecretPresent), dismissals);
            IPoolCheck? decisions = pool.MaxOpenDecisions is { } maxDecisions
                ? new DecisionsCheck(async ct => (await ConsoleInbox.CountsAsync(context, null, ct).ConfigureAwait(false)).Decide, maxDecisions) : null;
            var store = sp.GetRequiredService<SqlitePoolStore>();
            var clock = settings.Clock ?? TimeProvider.System;
            var capacity = new CapacityCheck(HostLoad.Busy, HostLoad.Cores(),
                async ct => (await store.LiveWorkersAsync(int.MaxValue, ct).ConfigureAwait(false)).Count(w => w.StartedAt > clock.GetUtcNow().AddMinutes(-1)),
                async ct => (await store.LiveWorkersAsync(int.MaxValue, ct).ConfigureAwait(false)).Count);
            Func<CancellationToken, Task<PoolControl>> control = store.ControlAsync;
            var ration = new RationCheck(control, HostLoad.Cores(), async ct => (await store.LiveWorkersAsync(int.MaxValue, ct).ConfigureAwait(false)).Count);
            IPoolCheck? peak = pool.PeakWindows is { Count: > 0 } peakWindows ? new PeakWindowCheck(peakWindows, clock) : null;
            return new TaskPool(store, pool, [new PauseCheck(control), ration, .. decisions is null ? Array.Empty<IPoolCheck>() : [decisions], capacity, .. peak is null ? Array.Empty<IPoolCheck>() : [peak], sp.GetRequiredService<PoolWindowCheck>(), sp.GetRequiredService<PoolBreakerCheck>(), sp.GetRequiredService<PoolBreakerCheck>().Problems], sp.GetRequiredService<PoolRunStarter>(), clock,
                new PoolSweep(store, new GhIssueFacts("gh", PoolService.Period, clock), clock));
        });
        services.AddSingleton(sp => new PoolWaiter(sp.GetRequiredService<TaskPool>(), new PoolWaitProbe(repo => driven?.ReadHost(repo), log, PoolService.Period), new WsWakePlanner("ws", PoolService.Period)));
        services.AddHostedService(sp => new PoolService(sp.GetRequiredService<TaskPool>(), sp.GetRequiredService<PoolRunStarter>().AdoptAsync, write, waiter: sp.GetRequiredService<PoolWaiter>(),
            jobs: settings.Events?.Log is { } events ? new JobEventPublisher(sp.GetRequiredService<SqlitePoolStore>(), events, write) : null, loop: settings.PoolLoop));
        if (pool.Board is { } board)
            services.AddHostedService(sp => new BoardProducerService(
                new BoardProducer(WorkKinds.Parse(File.ReadAllText(board.KindsFile!)), new WhBoardSource(board.Wh!, board.KindsFile!), sp.GetRequiredService<TaskPool>(),
                    new HourNightWindow(board.NightStartHourUtc, board.NightEndHourUtc), settings.Clock ?? TimeProvider.System, write),
                TimeSpan.FromSeconds(board.EverySeconds), write));
    }

    private static PoolWindowCheck WindowCheck(IRunLog log, SqlitePoolStore store, TimeProvider clock)
    {
        Func<PoolScope, CancellationToken, Task<bool>> routesFree = async (scope, ct) => PoolFreeKinds.ScopeIsFree(await store.ItemsAsync(scope, ct).ConfigureAwait(false));
        return new PoolWindowCheck(
            ct => log.SubscriptionUsageAsync(clock.GetUtcNow().AddDays(-UsageForecasts.SevenDayLength.Days), ct),
            ct => store.WorkersAsync(ct),
            routesFree,
            async ct =>
            {
                foreach (var scope in await store.StartableAsync(ct).ConfigureAwait(false))
                    if (await routesFree(scope, ct).ConfigureAwait(false))
                        return true;
                return false;
            },
            clock,
            async (since, ct) => Spans(await log.ListAsync(new RunListQuery(Since: since, Limit: 500, Kind: "batch"), ct).ConfigureAwait(false)));
    }

    /// <summary>The time each batch ran. A lost batch has no end on record, so it counts no hours: the burn then reads high, never low.</summary>
    internal static IReadOnlyList<WorkSpan> Spans(IReadOnlyList<RunSummary> batches) =>
        [.. batches.Where(b => b.FinishedAt is not null || b.Status == RunState.Running).Select(b => new WorkSpan(b.StartedAt, b.FinishedAt))];
}
