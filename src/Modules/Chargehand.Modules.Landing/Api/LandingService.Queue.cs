namespace Chargehand.Modules.Landing.Api;

/// <summary>What waits and what runs.</summary>
public sealed partial class LandingService
{
    private sealed record Pending(LandSubmission Sub, TaskCompletionSource<LandResult> Done)
    {
        public DateTimeOffset At { get; } = DateTimeOffset.UtcNow;
    }

    private sealed record Running(string Repo, CancellationTokenSource Ending, DateTimeOffset Since)
    {
        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CancelledByOwner { get; set; }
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
