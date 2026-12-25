using System.Collections.Concurrent;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>What the two lanes of a repository share (a forced landing runs beside the one being checked): one turn at main, held to follow the saved copy and
/// to push, so there is never more than one push at a time, and which moves of main were forced landings, under which a checked landing keeps its checks.</summary>
internal sealed class MainTurn
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.OrdinalIgnoreCase);
    // The commit a forced landing put on main, and the main it was put on. In memory only: after a restart every landing without a verdict starts over.
    private readonly ConcurrentDictionary<string, string> _forced = new(StringComparer.Ordinal);

    public async Task<IDisposable> TakeAsync(ServiceRepo repo, CancellationToken ct)
    {
        var turn = _turns.GetOrAdd(repo.Dir, _ => new SemaphoreSlim(1, 1));
        await turn.WaitAsync(ct);
        return new Taken(turn);
    }

    public void Forced(string commit, string onto) => _forced[commit] = onto;

    /// <summary>Whether main got from <paramref name="from"/> to <paramref name="to"/> by forced landings of this service and nothing else.</summary>
    public bool OnlyForced(string from, string to)
    {
        for (var at = to; at != from;)
        {
            if (!_forced.TryGetValue(at, out var onto))
                return false;
            at = onto;
        }
        return true;
    }

    private sealed class Taken(SemaphoreSlim turn) : IDisposable
    {
        public void Dispose() => turn.Release();
    }
}
