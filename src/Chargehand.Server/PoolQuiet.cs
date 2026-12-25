using Chargehand.Contracts;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Oversight.Api;

namespace Chargehand.Server;

/// <summary>How long a working session stays silent, measured on this server's own records: each value is a silence that ended with the session going on.</summary>
internal sealed record PoolQuietLine(long QuietSeconds, long StuckSeconds, int Samples);

/// <summary>
/// The line between a worker that is thinking and one that is stuck, from the silences past sessions came back from: past the 90th percentile a worker is quiet, past the 99th it is stuck.
/// The records are read in the background and at most once per <see cref="RefreshEvery"/>, so a poll never waits for them; until the first read ends, and below <see cref="MinSamples"/>
/// silences, there is no line and the screen says so.
/// </summary>
internal sealed class PoolQuiet(string root, Func<string, IReadOnlyList<RunStatus>?> read, TimeProvider clock)
{
    // derive: the 99th percentile by nearest rank is the largest value itself below 100 samples, so a smaller sample has no such line.
    public const int MinSamples = 100;

    /// <summary>The newest batches read; a session's rhythm follows the models and tools in use now, not those of months ago.</summary>
    // derive: enough batches to reach MinSamples when each gives only one silence.
    public const int MaxBatches = MinSamples;

    // derive: a batch takes minutes, so an hour adds a few to the hundred read; reading them costs one pass over their event files.
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private DateTimeOffset? _startedAt;
    private PoolQuietLine? _line;

    /// <summary>The read in progress or the last one that ended; for tests.</summary>
    internal Task Refreshing { get; private set; } = Task.CompletedTask;

    public PoolQuietLine? Line
    {
        get
        {
            lock (_gate)
            {
                var now = clock.GetUtcNow();
                if (Refreshing.IsCompleted && (_startedAt is not { } at || now - at >= RefreshEvery))
                {
                    _startedAt = now;
                    Refreshing = Task.Run(Refresh);
                }
                return _line;
            }
        }
    }

    private void Refresh()
    {
        try
        {
            var line = Of(new DirectoryInfo(root) is { Exists: true } dir
                ? dir.EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(MaxBatches).Select(d => read(d.Name)).OfType<IReadOnlyList<RunStatus>>() : []);
            lock (_gate)
                _line = line;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"chargehand serve: the pool's quiet line was not measured: {e.GetType().Name}");
        }
    }

    internal static PoolQuietLine? Of(IEnumerable<IReadOnlyList<RunStatus>> batches)
    {
        var silences = batches.SelectMany(Silences).Select(s => (decimal)s.TotalSeconds).ToList();
        return silences.Count < MinSamples ? null
            : new PoolQuietLine((long)LearningStats.Percentile(silences, 90)!.Value, (long)LearningStats.Percentile(silences, 99)!.Value, silences.Count);
    }

    /// <summary>The time between two changes of a session's numbers. A milestone between them (a new container, the start of verification) ends the count: that time was not the session's.</summary>
    private static IEnumerable<TimeSpan> Silences(IReadOnlyList<RunStatus> events)
    {
        foreach (var task in events.Where(e => e.TaskId is not null).GroupBy(e => e.TaskId, StringComparer.Ordinal))
        {
            DateTimeOffset? last = null;
            foreach (var e in task)
            {
                if (e.Event is not RunEventKind.SessionProgress)
                    last = null;
                else if (e is { Tokens: not null, At: { } at })
                {
                    if (last is { } before && at > before)
                        yield return at - before;
                    last = at;
                }
            }
        }
    }
}
