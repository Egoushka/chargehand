using System.Collections.Concurrent;

namespace Chargehand.Modules.Tasks.Api;

/// <summary>One session at a time on a Codex login directory, across every batch of this process (ADR 0109). Two Codex processes that share a directory refresh the one login and overwrite each
/// other's token, so the second session waits until the first one's container has ended. A slot is made when its directory is first named; none is configured. A task holds the slot for one
/// session container, never for the task: the follow-up session of the same task (a continuation, a CI fix) asks again after the earlier container has ended, so it never waits for itself.</summary>
internal static class CodexHomeSlots
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Slots = new(StringComparer.Ordinal);

    /// <summary>Waits for the directory's slot; dispose the result to hand the slot on (more than once is harmless).</summary>
    public static async Task<IDisposable> AcquireAsync(string home, CancellationToken ct)
    {
        var slot = Slots.GetOrAdd(KeyOf(home), static _ => new SemaphoreSlim(1, 1));
        await slot.WaitAsync(ct);
        return new Lease(slot);
    }

    /// <summary>The same directory spelled two ways (a trailing separator, a <c>.</c> segment) is one slot.</summary>
    private static string KeyOf(string home) => Path.GetFullPath(home).TrimEnd('/', '\\');

    private sealed class Lease(SemaphoreSlim slot) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                slot.Release();
        }
    }
}
