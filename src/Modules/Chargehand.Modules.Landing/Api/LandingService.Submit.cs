using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

public sealed partial class LandingService
{
    /// <summary>Lands the change or says why not. Returns when the landing has its verdict.</summary>
    public Task<LandResult> SubmitAsync(LandSubmission sub, CancellationToken ct = default) => SubmitAsync(sub, recovered: false, ct);

    private Task<LandResult> SubmitAsync(LandSubmission sub, bool recovered, CancellationToken ct)
    {
        LandResult? refused = null;
        Pending? pending = null;
        string repo = "";
        lock (_lock)
        {
            // "pending" is a verdict from before a landing had to reach GitHub to count: it runs again, which pushes it. Read under the lock
            // with _known: a verdict written while this submit waited for the lock must answer here, not start the same id a second time.
            if (Recorded(sub.Id) is { Outcome: not LandOutcome.Held, Mirror: not "pending" } done)
                return Task.FromResult(done);
            // The same id again (a client that lost its connection asks again) is the same landing: it gets the same verdict, no second run.
            // Only while it is in flight: a finished landing answers from the ledger, and a held one must run again when asked again.
            if (_known.TryGetValue(sub.Id, out var existing))
                return existing.WaitAsync(ct);
            try
            {
                repo = Named(sub.Repo);
            }
            catch (InvalidSubmissionException e)
            {
                // Validated before any queue entry exists: a refused spelling has no queue to leave behind.
                RecordSubmitted(sub, recovered);
                Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["started"], ["detail"] = [sub.Head] });
                refused = Fail(sub, LandOutcome.Rejected, "invalid", e.Message);
                Ledger.Append("verdict", sub.Id, sub.Repo, LandingRows.Fields(refused));
            }
            if (refused is null)
            {
                RecordSubmitted(sub, recovered);
                pending = new Pending(sub, new TaskCompletionSource<LandResult>(TaskCreationOptions.RunContinuationsAsynchronously));
                _known[sub.Id] = pending.Done.Task;
                var lane = sub.Forced ? _forced : _queues;
                if (!lane.TryGetValue(repo, out var q))
                    lane[repo] = q = new RepoQueue();
                q.Add(pending);
                Wake(repo, q);
            }
        }
        if (refused is not null)
            return RefuseAsync(sub.Repo, sub, refused);
        _run.Ahead?.Changed(repo);
        return pending!.Done.Task.WaitAsync(ct);
    }

    private void RecordSubmitted(LandSubmission sub, bool recovered)
    {
        // Written before the queue can reach it: its "started" and verdict rows must come after these. And before the id is known: a
        // write that throws must leave nothing behind, or every later send of the id waits on a landing that is in no queue.
        if (!recovered)
            Ledger.Append("submission", sub.Id, sub.Repo, LandingRows.Fields(sub));
        Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = [recovered ? "recovered" : "submitted"], ["detail"] = [sub.Head] });
    }

    /// <summary>A refused repository name has no queue entry or store to tidy; it still settles stores and posts its board status like any landing.</summary>
    private async Task<LandResult> RefuseAsync(string repo, LandSubmission sub, LandResult result)
    {
        await SettleStoresAsync(repo, sub, result);
        if (sub.BoardItemId is not null && _board is not null)
            await PostBoardStatusAsync(sub, result, CancellationToken.None);
        return result;
    }
}
