using Chargehand.Automation;
using Chargehand.Kernel;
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
            sp.GetRequiredService<TaskPool>, pool, write, sp.GetRequiredService<PoolBreakerCheck>()));
        services.AddSingleton(sp =>
        {
            var runs = sp.GetRequiredService<RunService>();
            var dismissals = settings.InboxDismissalsPath is { } file ? new InboxDismissals(file) : null;
            var context = new ConsoleContext(settings, runs, log, driven, new SecretPresence(settings.SecretPresent), dismissals);
            var decisions = new DecisionsCheck(async ct => (await ConsoleInbox.CountsAsync(context, null, ct).ConfigureAwait(false)).Decide, pool.MaxOpenDecisions);
            // No kind is measured yet (issue #1193): both checks' fallback profile asks for no CPU or memory room, so neither holds anything until a kind's width or RSS is configured.
            var kinds = new WorkerKindProfiles();
            var clock = settings.Clock ?? TimeProvider.System;
            var cpu = new CpuRoomCheck(new ProcLoadProbe(), kinds, clock);
            var memory = new MemoryRoomCheck(new ProcMemoryRoomProbe(), kinds);
            return new TaskPool(sp.GetRequiredService<SqlitePoolStore>(), pool, [decisions, sp.GetRequiredService<PoolBreakerCheck>(), sp.GetRequiredService<PoolBreakerCheck>().Problems, cpu, memory], sp.GetRequiredService<PoolRunStarter>(), clock);
        });
        services.AddHostedService(sp => new PoolService(sp.GetRequiredService<TaskPool>(), sp.GetRequiredService<PoolRunStarter>().AdoptAsync, write));
        if (pool.Board is { } board)
            services.AddHostedService(sp => new BoardProducerService(
                new BoardProducer(WorkKinds.Parse(File.ReadAllText(board.KindsFile!)), new WhBoardSource(board.Wh!, board.KindsFile!), sp.GetRequiredService<TaskPool>(),
                    new HourNightWindow(board.NightStartHourUtc, board.NightEndHourUtc), settings.Clock ?? TimeProvider.System, write),
                TimeSpan.FromSeconds(board.EverySeconds), write));
    }
}
