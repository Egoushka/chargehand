using Chargehand.Automation;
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
        services.AddSingleton(sp =>
        {
            var store = sp.GetRequiredService<SqlitePoolStore>();
            return new PoolWindowCheck(sp.GetRequiredService<RunService>().SubscriptionForecastAsync,
                async ct => (await store.LiveWorkersAsync(int.MaxValue, ct).ConfigureAwait(false)).Count, settings.Clock ?? TimeProvider.System);
        });
        services.AddSingleton(sp =>
        {
            var runs = sp.GetRequiredService<RunService>();
            var dismissals = settings.InboxDismissalsPath is { } file ? new InboxDismissals(file) : null;
            var context = new ConsoleContext(settings, runs, log, driven, new SecretPresence(settings.SecretPresent), dismissals);
            IPoolCheck? decisions = pool.MaxOpenDecisions is { } maxDecisions
                ? new DecisionsCheck(async ct => (await ConsoleInbox.CountsAsync(context, null, ct).ConfigureAwait(false)).Decide, maxDecisions) : null;
            var store = sp.GetRequiredService<SqlitePoolStore>();
            var clock = settings.Clock ?? TimeProvider.System;
            var capacity = new CapacityCheck(HostLoad.OneMinute, HostLoad.Cores(),
                async ct => (await store.LiveWorkersAsync(int.MaxValue, ct).ConfigureAwait(false)).Count(w => w.StartedAt > clock.GetUtcNow().AddMinutes(-1)));
            return new TaskPool(store, pool, [.. decisions is null ? Array.Empty<IPoolCheck>() : [decisions], capacity, sp.GetRequiredService<PoolWindowCheck>(), new IssueOpenCheck(store, new GhOpenIssues("gh", PoolService.Period, clock), clock), sp.GetRequiredService<PoolBreakerCheck>(), sp.GetRequiredService<PoolBreakerCheck>().Problems], sp.GetRequiredService<PoolRunStarter>(), clock);
        });
        services.AddSingleton(sp => new PoolWaiter(sp.GetRequiredService<TaskPool>(), new PoolWaitProbe("gh", PoolService.Period), new WsWakePlanner("ws", PoolService.Period)));
        services.AddHostedService(sp => new PoolService(sp.GetRequiredService<TaskPool>(), sp.GetRequiredService<PoolRunStarter>().AdoptAsync, write, waiter: sp.GetRequiredService<PoolWaiter>()));
        if (pool.Board is { } board)
            services.AddHostedService(sp => new BoardProducerService(
                new BoardProducer(WorkKinds.Parse(File.ReadAllText(board.KindsFile!)), new WhBoardSource(board.Wh!, board.KindsFile!), sp.GetRequiredService<TaskPool>(),
                    new HourNightWindow(board.NightStartHourUtc, board.NightEndHourUtc), settings.Clock ?? TimeProvider.System, write),
                TimeSpan.FromSeconds(board.EverySeconds), write));
    }
}
