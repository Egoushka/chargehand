using Chargehand.Modules.Landing.Engine;
namespace Chargehand.Modules.Landing.Api;

public sealed partial class LandingService
{
    /// <summary>The queue lives in memory, so a restart used to lose every waiting landing and its client had to send it again (chargehand#1274: ghosts for
    /// hours). The ledger holds each submission; a start puts back every one with no verdict since, in its old place: the order they were submitted in, by
    /// rank, and the one that had its turn runs first again, whatever arrived behind it. A client that asks again with the same id gets the same landing.
    /// Returns how many were put back.</summary>
    public int Recover()
    {
        new CheckSandbox(_options).Start();
        var back = Unfinished(Ledger.Rows());
        lock (_lock)    // no queue starts before all are back: the first one added would else take the turn
        {
            foreach (var u in back)
                _ = SubmitAsync(LandingRows.Submission(u.Row), recovered: true, CancellationToken.None);
            var turns = back.Where(u => u.Turn >= 0).OrderBy(u => u.Turn).Select(u => LandingRows.Submission(u.Row));
            foreach (var sub in turns)    // the latest turn of a lane ends in front
                if ((sub.Forced ? _forced : _queues).TryGetValue(sub.Repo, out var q))    // none when every row of the repository was already answered
                    q.ToFront(sub.Id);
        }
        return back.Count;
    }

    /// <summary>A landing with no verdict after its submission: that row, its place among the submissions, and where its turn began (-1: it waited).</summary>
    private sealed record Open(Dictionary<string, string[]> Row, int Submitted, int Turn);

    private static List<Open> Unfinished(IReadOnlyList<Dictionary<string, string[]>> rows)
    {
        var open = new Dictionary<string, Open>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var (kind, id) = (Field(rows[i], "kind"), Field(rows[i], "id"));
            if (kind == "verdict")
                open.Remove(id);    // a later submission of the same id (after a held verdict) opens it again
            else if (kind == "submission")
                open[id] = new Open(rows[i], i, -1);
            else if (kind == "stage" && Field(rows[i], "what") == "started" && open.TryGetValue(id, out var o))
                open[id] = o with { Turn = i };
        }
        return [.. open.Values.OrderBy(o => o.Submitted)];
    }
}
