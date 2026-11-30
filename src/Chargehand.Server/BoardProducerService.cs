using Chargehand.Automation;
using Microsoft.Extensions.Hosting;

namespace Chargehand.Server;

/// <summary>The night window as a span of UTC hours that may wrap midnight; equal hours mean no window.</summary>
internal sealed class HourNightWindow(int startHourUtc, int endHourUtc) : INightWindow
{
    public bool IsOpen(DateTimeOffset now)
    {
        var h = now.UtcDateTime.Hour;
        return startHourUtc == endHourUtc ? false : startHourUtc < endHourUtc ? h >= startHourUtc && h < endHourUtc : h >= startHourUtc || h < endHourUtc;
    }
}

/// <summary>Reads the wheelhouse board on a timer and enqueues what the <see cref="BoardProducer"/> finds into the pool.</summary>
internal sealed class BoardProducerService(BoardProducer producer, TimeSpan period, Action<string> log) : IHostedService, IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    public Task StartAsync(CancellationToken ct)
    {
        _loop = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(period);
        do
        {
            try
            {
                var added = await producer.ProduceAsync(ct).ConfigureAwait(false);
                if (added > 0)
                    log($"board: {added} board item(s) enqueued");
            }
            catch (Exception e) when (e is not OutOfMemoryException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                log($"board: tick failed: {e.GetType().Name}");
            }
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _stop.CancelAsync();
        await _loop.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public void Dispose() => _stop.Dispose();
}
