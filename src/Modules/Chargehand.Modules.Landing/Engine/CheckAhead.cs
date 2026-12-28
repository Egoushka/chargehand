using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>Merges a waiting change onto a commit in the checkout named by the label; null when it does not merge or its derive commands fail.</summary>
internal delegate Task<Prediction?> Predictor(ServiceRepo repo, LandSubmission sub, string onto, string label, CancellationToken ct);

/// <summary>Checks the waiting changes of a repository while the one in front is still being checked, each merged onto what main should be by its turn, so a
/// queue takes about as long as its slowest check and not the sum of all. Changes still land one at a time and in order. An early result is never a
/// verdict: the landing takes it at its own turn, and only when main then has the tree the result was made on; otherwise it is dropped.</summary>
internal sealed class CheckAhead(LandingOptions options, Predictor predict, ICheckRunner runner, VerdictStore verdicts, LandingLedger ledger,
    Func<string, IReadOnlyList<LandSubmission>> waiting, CancellationTokenSource stop)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Line> _lines = new(StringComparer.OrdinalIgnoreCase);
    private bool _held;

    /// <summary>The landing in front has the commit it wants to land. Returns its own early run when that was made on this very main and tree (the caller ends
    /// it), and plans the changes behind it on top of this commit.</summary>
    public EarlyRun? Front(ServiceRepo repo, LandSubmission sub, string main, string mainTree, string commit, string tree)
    {
        EarlyRun? mine;
        lock (_lock)
        {
            var line = LineOf(sub.Repo);
            line.Repo = repo;
            line.Unplannable.Clear();
            mine = line.Runs.Find(r => r.Id == sub.Id);
            if (mine is not null)
                line.Runs.Remove(mine);
            if (mine is not null && !(mine.IsFor(sub, mainTree) && mine.Tree == tree))
            {
                mine.Cancel();
                mine = null;
            }
            if (line.PlanningId == sub.Id)
                line.PlanningEnd?.Cancel();
            line.Front = new Tip(sub.Id, (main, mainTree), (commit, tree), mine);
            mine?.Promote();    // its turn: from here its check is one at the front, also while it still waits for a lease
        }
        Changed(sub.Repo);
        return mine;
    }

    /// <summary>A landing got its verdict, at its turn or while it waited. Its own early run ends. When the one in front did not land, everything planned on
    /// top of it is wrong and ends too.</summary>
    public void Finished(LandSubmission sub, bool landed)
    {
        lock (_lock)
        {
            var line = LineOf(sub.Repo);
            var failed = !landed && line.Front?.Id == sub.Id;
            var builtOn = failed && line.Front!.Early is not { Red: true };   // known red: the plan already left it out
            if (failed)
                line.Front = null;
            if (builtOn || line.PlanningId == sub.Id)
                line.PlanningEnd?.Cancel();
            foreach (var wrong in line.Runs.Where(r => builtOn || r.Id == sub.Id).ToList())
            {
                wrong.Cancel();
                line.Runs.Remove(wrong);
            }
        }
        Changed(sub.Repo);  // it can end before it had a commit (a cancel, a conflict): the ones behind it were planned on top of its early run
    }

    /// <summary>The queue of a repository changed: plan again.</summary>
    public void Changed(string repo)
    {
        lock (_lock)
        {
            var line = LineOf(repo);
            line.Dirty = true;
            Plan(repo, line);
        }
    }

    /// <summary>No new early run starts while held; the ones that run go on, and their results are recorded. -> how many still run.</summary>
    public int Hold(bool on)
    {
        lock (_lock)
        {
            _held = on;
            foreach (var (repo, line) in _lines)
                Plan(repo, line);
            return _lines.Values.Sum(l => l.Work.Count(t => !t.IsCompleted));
        }
    }

    public bool Runs(LandSubmission sub)
    {
        lock (_lock)
            return LineOf(sub.Repo).Runs.Exists(r => r.Id == sub.Id);
    }

    private void Plan(string repo, Line line)
    {
        if (!line.Dirty || line.Front is null || line.Planning || _held || stop.IsCancellationRequested)
            return;
        line.Planning = true;
        Track(line, Task.Run(() => PlanAsync(repo, line), CancellationToken.None));
    }

    /// <summary>Ends every early run; returns when none of their processes is left.</summary>
    public Task StopAsync()
    {
        lock (_lock)
        {
            stop.Cancel();
            foreach (var run in _lines.Values.SelectMany(l => l.Runs))
                run.Cancel();
            return Task.WhenAll(_lines.Values.SelectMany(l => l.Work));
        }
    }

    private async Task PlanAsync(string repo, Line line)
    {
        for (; ; )
        {
            Tip? front;
            lock (_lock)
            {
                front = line.Front;
                if (!line.Dirty || front is null || _held || stop.IsCancellationRequested)
                {
                    line.Planning = false;
                    return;
                }
                line.Dirty = false;
            }
            try
            {
                await PlanOnceAsync(repo, line, front);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Planning is only a head start: what it could not plan is checked at its own turn.
                if (e is not OperationCanceledException)
                    Failed(repo, front.Id, e);
            }
        }
    }

    private void Failed(string repo, string id, Exception why)
    {
        try
        {
            ledger.Append("stage", id, repo, new Dictionary<string, string[]> { ["what"] = ["check-ahead-failed"], ["detail"] = [why.GetType().Name] });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A full disk must not end the planning for good; the landing's own rows report it.
        }
    }

    private async Task PlanOnceAsync(string repo, Line line, Tip front)
    {
        var (commit, tree) = front.Next;
        var keep = new List<EarlyRun>();
        foreach (var sub in waiting(repo).Where(s => s.Id != front.Id).Take(options.CheckAhead))
        {
            EarlyRun? run;
            lock (_lock)
            {
                if (Moved(line))
                    return;     // the queue moved on: the next pass starts from what it is now
                run = line.Runs.Find(r => r.IsFor(sub, tree));
            }
            run ??= await StartAsync(line, sub, commit, tree);
            if (run is null)
                continue;
            keep.Add(run);
            if (!run.Red)
                (commit, tree) = (run.Commit, run.Tree);
        }
        lock (_lock)
        {
            if (Moved(line))
                return;
            foreach (var stale in line.Runs.Except(keep).ToList())
            {
                stale.Cancel();
                line.Runs.Remove(stale);
            }
        }
    }

    /// <summary>The plan in hand is out of date, or was cut short by a hold: then nothing may be judged stale by it, and it is made again later.</summary>
    private bool Moved(Line line)
    {
        line.Dirty |= _held;
        return line.Dirty;
    }

    private async Task<EarlyRun?> StartAsync(Line line, LandSubmission sub, string onto, string ontoTree)
    {
        var tried = $"{sub.Id}\u001f{sub.Head}\u001f{ontoTree}";
        int slot;
        lock (_lock)
        {
            if (line.Unplannable.Contains(tried))
                return null;
            for (slot = 1; !line.Slots.Add(slot);)
                slot++;
        }
        var started = false;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        try
        {
            lock (_lock)
                (line.PlanningId, line.PlanningEnd) = (sub.Id, end);
            var label = $"ahead-{slot}";
            var predicted = await predict(line.Repo!, sub, onto, label, end.Token);
            lock (_lock)
            {
                end.Token.ThrowIfCancellationRequested();
                if (predicted is null)
                {
                    line.Unplannable.Add(tried);
                    return null;
                }
                // Its turn came while it was being planned (it runs its own checks), or the change in front is out: nothing to start.
                if (_held || stop.IsCancellationRequested || line.Front is null || line.Front.Id == sub.Id)
                    return null;
                foreach (var old in line.Runs.Where(r => r.Id == sub.Id).ToList())
                {
                    old.Cancel();
                    line.Runs.Remove(old);
                }
                var run = new EarlyRun(sub, ontoTree, predicted, new CancellationTokenSource(), Path.Combine(options.Root, "ahead-marks", Guid.NewGuid().ToString("N")));
                line.Runs.Add(run);
                run.Start((check, ct) => CheckAsync(line.Repo!, sub, check, onto, predicted, label, run.Mark, ct), red => Ended(sub.Repo, line, slot, red));
                Track(line, run.Work);
                started = true;
                return run;
            }
        }
        finally
        {
            lock (_lock)
            {
                (line.PlanningId, line.PlanningEnd) = (null, null);
                if (!started)
                    line.Slots.Remove(slot);
            }
        }
    }

    private async Task<CheckRun?> CheckAsync(ServiceRepo repo, LandSubmission sub, LandingCheck check, string onto, Prediction predicted, string label, string mark, CancellationToken ct)
    {
        if (verdicts.Get(sub.Repo, predicted.Tree, check, check.Required) is not null)
            return null;    // the landing reads the recorded verdict itself
        var dir = await repo.CheckoutAsync(options.Root, sub.Repo, predicted.Commit, label, ct);
        var run = await new CheckSet(options, runner, null, verdicts, ledger).RunStableAsync(dir, check, sub, onto, predicted.Commit, predicted.Tree, ct, aheadMark: mark);
        return run.Infra is null ? run : null;
    }

    private void Ended(string repo, Line line, int slot, bool red)
    {
        lock (_lock)
            line.Slots.Remove(slot);
        if (red)
            Changed(repo);  // the ones behind it are planned again without it
    }

    private Line LineOf(string repo) => _lines.TryGetValue(repo, out var line) ? line : _lines[repo] = new Line();

    private static void Track(Line line, Task work)
    {
        line.Work.RemoveAll(t => t.IsCompleted);
        line.Work.Add(work);
    }

    /// <summary>The landing in front. What main should be after it is its own commit, or main as it is once its early run turned out red.</summary>
    private sealed record Tip(string Id, (string Commit, string Tree) Main, (string Commit, string Tree) Own, EarlyRun? Early)
    {
        public (string Commit, string Tree) Next => Early is { Red: true } ? Main : Own;
    }

    private sealed class Line
    {
        public ServiceRepo? Repo { get; set; }

        public Tip? Front { get; set; }

        public bool Dirty { get; set; }

        public bool Planning { get; set; }

        /// <summary>The change being merged ahead right now, and how to end that: its derive commands can take long.</summary>
        public string? PlanningId { get; set; }

        public CancellationTokenSource? PlanningEnd { get; set; }

        public List<EarlyRun> Runs { get; } = [];

        public HashSet<int> Slots { get; } = [];

        public HashSet<string> Unplannable { get; } = new(StringComparer.Ordinal);

        public List<Task> Work { get; } = [];
    }
}
