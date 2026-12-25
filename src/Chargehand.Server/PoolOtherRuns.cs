using System.Text.RegularExpressions;
using Chargehand.Contracts;
using Chargehand.Modules.Batches.Api;

namespace Chargehand.Server;

/// <summary>Running work that no live pool worker carries.</summary>
/// <param name="Kind"><c>batch</c> or <c>single</c>.</param>
/// <param name="Title">What it works on: the title of its first unfinished task; null for a single run, whose text stays in its own record.</param>
/// <param name="RetryOf">The batch and task a person or a script retried, <c>batch/task</c>; null: not a retry.</param>
/// <param name="TaskId">The first unfinished task, the one a row opens; null for a single run.</param>
/// <param name="ParentRunId">The run it was started under, such as the batch a review belongs to.</param>
internal sealed record PoolOtherRun(string RunId, string Kind, string? Repository, string? Title, int Tasks, string? RetryOf, string? ParentRunId, DateTimeOffset? StartedAt, PoolRunReading? Reading, string? TaskId = null);

/// <summary>
/// The rest of the running work, for the pool screen. A batch retried after a deploy carries its old worker's task, but the pool has released that worker, so the pool alone would show one worker while seven batches run.
/// </summary>
internal sealed partial class PoolOtherRuns(Func<IReadOnlyList<OpenBatch>> batches, IReadOnlyCollection<string> repositories)
{
    public IReadOnlyList<PoolOtherRun> Read(IReadOnlyList<RunHandle> held, IReadOnlySet<string> workers) => Of(batches(), held, workers, repositories);

    internal static IReadOnlyList<PoolOtherRun> Of(IReadOnlyList<OpenBatch> batches, IReadOnlyList<RunHandle> held, IReadOnlySet<string> workers, IReadOnlyCollection<string> repositories)
    {
        var readings = PoolLive.Readings(held);
        var parents = held.ToDictionary(r => r.Id, r => r.ParentRunId, StringComparer.Ordinal);
        var others = batches.Where(b => !b.Tasks.Any(t => workers.Contains(t.Id))).Select(b =>
        {
            var left = b.Tasks.Where(t => t.Outcome is null).ToList();
            var reading = left.Select(t => readings.GetValueOrDefault(t.Id)).Where(r => r?.RunId == b.RunId).MaxBy(r => r!.LastAt);
            var titles = b.Request.Driven?.Tasks.ToDictionary(t => t.Id, t => t.Title, StringComparer.Ordinal);
            var first = left.Count > 0 ? left[0] : null;
            var title = first is null ? null : titles?.GetValueOrDefault(first.Id) ?? first.Ref ?? first.Goal.Split('\n', 2)[0];
            return new PoolOtherRun(b.RunId, "batch", NameOf(b.Request.Context.Repository?.Path, repositories), title, left.Count, RetryOf(b.Request.Text), parents.GetValueOrDefault(b.RunId), b.Started, reading, first?.Id);
        });
        var singles = held.Where(r => !r.IsBatch && !r.Done.IsCompleted)
            .Select(r => new PoolOtherRun(r.Id, "single", null, null, 1, null, r.ParentRunId, r.History.Count > 0 ? r.History[0].At : null, null));
        return [.. others.Concat(singles).OrderBy(r => r.StartedAt)];
    }

    /// <summary>The retry route names what it retries in the new batch's text (<c>ConsoleActions.RetryOnceAsync</c>).</summary>
    internal static string? RetryOf(string text) => RetryText().Match(text) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^Retry of (\S+/\S+)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex RetryText();

    /// <summary>The configured <c>owner/name</c> a checkout belongs to: its folder carries the name, a managed checkout's folder the name and a hash. Null when none matches; the path itself is never shown.</summary>
    internal static string? NameOf(string? path, IReadOnlyCollection<string> repositories)
    {
        if (path is null)
            return null;
        var folders = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var checkouts = Array.IndexOf(folders, ".checkouts");
        var folder = checkouts >= 0 && checkouts + 1 < folders.Length ? folders[checkouts + 1] : folders.LastOrDefault();
        return repositories.Where(r => Named(r[(r.LastIndexOf('/') + 1)..])).MaxBy(r => r.Length);

        bool Named(string name) => string.Equals(folder, name, StringComparison.OrdinalIgnoreCase)
            || (checkouts >= 0 && folder?.LastIndexOf('-') is > 0 and var dash && string.Equals(folder[..dash], name, StringComparison.OrdinalIgnoreCase));
    }
}
