using Chargehand.Modules.Pool.Api;
using Microsoft.Extensions.Hosting;

namespace Chargehand.Server;

/// <summary>The pool's governor loop (ADR 0099): on start, workers whose batch the run service took up again are adopted and every other claim goes
/// back to the queue; then one tick every <see cref="Period"/>, each starting at most one worker.</summary>
/// <param name="adopt">Returns the workers still live after a restart and watches their end; runs after <see cref="BatchResumer"/>, which is registered first.</param>
/// <param name="loop">False: the service only settles on start, and whoever turned the loop off drives the ticks.</param>
internal sealed class PoolService(TaskPool pool, Func<CancellationToken, Task<IReadOnlySet<string>>> adopt, Action<string> log, TimeSpan? period = null, PoolWaiter? waiter = null, JobEventPublisher? jobs = null, bool loop = true) : IHostedService, IDisposable
{
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _stop = new();

    public Task Loop { get; private set; } = Task.CompletedTask;

    /// <summary>Settles the workers of a stopped process before it returns, so a worker started after the host is up is never taken for a lost one.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        await SettleAsync(_stop.Token).ConfigureAwait(false);
        if (loop)
            Loop = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
    }

    private async Task SettleAsync(CancellationToken ct)
    {
        try
        {
            var live = await adopt(ct).ConfigureAwait(false);
            var lost = await pool.ReleaseLostAsync(live, ct).ConfigureAwait(false);
            if (lost > 0)
                log($"pool: {lost} worker(s) of a stopped process released; their items went back to the queue");
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            log($"pool: could not settle the workers of a stopped process: {e.GetType().Name}");
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(period ?? Period);
        string? held = null;
        do
        {
            try
            {
                if (waiter is not null)
                    foreach (var continued in await waiter.CheckAsync(ct).ConfigureAwait(false))
                        log($"pool: a wait ended; queued {continued.Key} for {continued.Repository} {continued.Area}");
                var tick = await pool.TickAsync(ct).ConfigureAwait(false);
                var line = tick.Worker is not null ? $"pool: started worker {tick.Worker} for {tick.Scope!.Repository} {tick.Scope.Area}"
                    : tick.Reason is not "empty" ? $"pool: held {tick.Scope?.Repository} {tick.Scope?.Area}: {tick.Reason}{(tick.Detail is { Length: > 0 } detail ? $" ({detail})" : "")}" : null;
                // A hold repeats every tick while it lasts; it is said once.
                if (line is not null && line != held)
                    log(line);
                held = tick.Worker is null ? line : null;
            }
            catch (Exception e) when (e is not OutOfMemoryException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                log($"pool: tick failed: {e.GetType().Name}");
            }
            await PublishAsync(ct).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Apart from the tick: an event log that refuses must not hold the queue, and what it did not take is sent again next time.</summary>
    private async Task PublishAsync(CancellationToken ct)
    {
        if (jobs is null)
            return;
        try
        {
            await jobs.PublishAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            log($"pool: job events not published: {e.GetType().Name}");
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _stop.CancelAsync();
        await Loop.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public void Dispose() => _stop.Dispose();
}
