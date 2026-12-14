using System.Diagnostics.Tracing;
using System.Globalization;
using Microsoft.Extensions.Hosting;

namespace Chargehand.Server;

/// <summary>Says what the process allocates: for <see cref="Window"/> every <see cref="Every"/> it listens to the runtime's allocation ticks (one per ~100 KB allocated) and writes one line with the
/// types that took the most bytes. Pairs with <see cref="CpuSampler"/>: a process that allocates gigabytes a minute while idle has a loop, and the type points at it.</summary>
internal sealed class AllocSampler(Action<string> write) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            do
            {
                using var listener = new Listener();
                await Task.Delay(Window, ct);
                write(listener.Report(Window.TotalSeconds));
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    internal sealed class Listener : EventListener
    {
        private readonly Dictionary<string, long> _bytes = [];
        private long _total;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName is null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.Payload is null)
                return;
            var names = e.PayloadNames;
            var type = names is null ? null : e.Payload[names.IndexOf("TypeName")] as string;
            var amount = names is null ? 0 : Convert.ToInt64(e.Payload[names.IndexOf("AllocationAmount64")], CultureInfo.InvariantCulture);
            lock (_bytes)
            {
                _bytes[type ?? "?"] = _bytes.GetValueOrDefault(type ?? "?") + amount;
                _total += amount;
            }
        }

        public string Report(double seconds)
        {
            lock (_bytes)
                return string.Create(CultureInfo.InvariantCulture, $"alloc-sample window={seconds:0}s total={_total / 1048576}MB top_types=[{string.Join(", ", _bytes.OrderByDescending(p => p.Value).Take(12).Select(p => $"{p.Key}:{p.Value / 1048576}MB"))}]");
        }
    }
}
