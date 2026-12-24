using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

public sealed partial class LandingService
{
    /// <summary>The landings of a repository in the order they land, with the checks each one needs: the one taken off the queue last, then the queue.</summary>
    private List<LandSubmission> Waiting(string repo)
    {
        List<LandSubmission> subs;
        lock (_lock)
        {
            if (!_queues.TryGetValue(repo, out var q))
                return [];
            subs = [.. q.Items.Select(p => p.Sub)];
            if (q.Current is { } current)
                subs.Insert(0, current.Sub);
        }
        return [.. subs.Select(s => s with { Checks = RequiredChecks.Merge(_options.Root, Named(repo), s.Checks) })];
    }
}
