namespace Chargehand.Modules.Landing.Api;

/// <summary>What waits and what runs.</summary>
public sealed partial class LandingService
{
    private bool _holding;

    /// <summary>Before a restart: what runs goes on to its verdict, a change whose check runs ahead of its turn included, and no further check starts.
    /// Changes are still taken in and keep their order, and a forced one, which has no check, still lands. A stop loses no work once nothing runs.
    /// -> how many still run.</summary>
    public int Hold(bool on)
    {
        lock (_lock)
        {
            _holding = on;
            if (!on)
                foreach (var (repo, q) in _queues)
                    Wake(repo, q);
        }
        var ahead = _run.Ahead?.Hold(on) ?? 0;
        lock (_lock)
            return _running.Count + ahead;
    }

    /// <summary>On hold it may still take its turn: it has no check, or the check runs already.</summary>
    private bool Begun(LandSubmission sub) => sub.Forced || _run.Ahead?.Runs(sub) == true;

    private sealed record Pending(LandSubmission Sub, TaskCompletionSource<LandResult> Done)
    {
        public DateTimeOffset At { get; } = DateTimeOffset.UtcNow;
    }

    private sealed record Running(string Repo, CancellationTokenSource Ending, DateTimeOffset Since)
    {
        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CancelledByOwner { get; set; }

        public LandResult? Verdict { get; set; }
    }

    private sealed class RepoQueue
    {
        public LinkedList<Pending> Items { get; } = new();

        /// <summary>Puts it behind everything of its own rank or a lower one.</summary>
        public void Add(Pending p)
        {
            var after = Items.Last;
            while (after is not null && after.Value.Sub.Rank > p.Sub.Rank)
                after = after.Previous;
            if (after is null)
                Items.AddFirst(p);
            else
                Items.AddAfter(after, p);
        }

        /// <summary>Puts it first, whatever its rank: it had its turn when the service stopped.</summary>
        public void ToFront(string id)
        {
            if (Items.FirstOrDefault(p => p.Sub.Id == id) is { } p && Items.Remove(p))
                Items.AddFirst(p);
        }

        public bool Running { get; set; }

        /// <summary>The one taken off the queue last: until it has its merged commit it still counts as waiting for the plan ahead.</summary>
        public Pending? Current { get; set; }
    }
}
