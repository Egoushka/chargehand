using System.Runtime.CompilerServices;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>The latest start and the latest run record of each run in a <see cref="RunLogData"/>, and the starts newest first. Built once per data set, which the log keeps until a start or run line is added, so a
/// poll that finds nothing new does not group and sort every run again.</summary>
public sealed class RunLogLookup
{
    private static readonly ConditionalWeakTable<RunLogData, RunLogLookup> Built = new();

    private RunLogLookup(RunLogData data)
    {
        Starts = data.Starts.GroupBy(s => s.RunId).ToDictionary(g => g.Key, g => g.Last());
        Finished = data.Runs.GroupBy(r => r.RunId).ToDictionary(g => g.Key, g => g.Last());
        NewestFirst = [.. Starts.Values.OrderByDescending(s => s.Started)];
    }

    public IReadOnlyDictionary<string, StartRecord> Starts { get; }

    public IReadOnlyDictionary<string, RunRecord> Finished { get; }

    public IReadOnlyList<StartRecord> NewestFirst { get; }

    public static RunLogLookup Of(RunLogData data) => Built.GetValue(data, static d => new RunLogLookup(d));
}
