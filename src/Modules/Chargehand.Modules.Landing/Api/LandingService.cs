using System.Globalization;
using System.Text;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The landing service (ADR 0102, D-274): the service's own main is the truth and GitHub is where it is saved. An agent submits a change and
/// waits for one verdict. Per repository, landings run one at a time, first in first out (an incident fix or a revert goes first, then build and release machinery); the service merges the
/// change onto its main itself, so a main that moved is never the submitter's problem, and only a real overlap comes back, naming the files and the other
/// change. The verdict event is written once, to the ledger, with the service's own timestamp.</summary>
public sealed partial class LandingService
{
    private readonly LandingOptions _options;
    private readonly ILandingMirror? _mirror;
    private readonly ILandingBoardPoster? _board;
    private readonly LandingRun _run;
    // One queue and one init lock per repository whatever the letter case: on a case-blind disk both spellings open one store.
    private readonly Dictionary<string, RepoQueue> _queues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<LandResult>> _known = [];
    private readonly Dictionary<string, Running> _running = [];
    private readonly object _lock = new();
    private bool _stopping;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _initLocks = new(StringComparer.OrdinalIgnoreCase);

    public LandingService(LandingOptions options, ILandingMirror? mirror, ICheckRunner runner, IBaselineReporter? reporter = null, TimeProvider? clock = null, ILandingBoardPoster? boardPoster = null)
        : this(options, mirror, runner, reporter, clock, boardPoster, proofRecords: null)
    {
    }

    internal LandingService(LandingOptions options, ILandingMirror? mirror, ICheckRunner runner, IBaselineReporter? reporter, TimeProvider? clock,
        ILandingBoardPoster? boardPoster, IProofRecords? proofRecords)
    {
        _options = options;
        _mirror = mirror;
        _board = boardPoster;
        Ledger = new LandingLedger(Path.Combine(options.Root, "ledger.jsonl"), clock);
        Verdicts = new VerdictStore(Path.Combine(options.Root, "verdicts.jsonl"));
        _run = new LandingRun(options, mirror, runner, reporter, Verdicts, Ledger, proofRecords);
        if (options.CheckAhead > 0)
            _run.Ahead = new CheckAhead(options, _run.PredictAsync, runner, Verdicts, Ledger, Waiting, new CancellationTokenSource());
    }

    public LandingLedger Ledger { get; }

    public VerdictStore Verdicts { get; }

    /// <summary>The store of one repository, created from its remote the first time (the saved copy), with the service's main at the remote's branch.</summary>
    public async Task InitRepoAsync(string repo, string? remoteUrl, string branch = "main", CancellationToken ct = default)
    {
        // One init per repository at a time, and "the directory exists" is not "ready": two submitters racing on a new repository used to get an ok from
        // the second while the first was still running `git init`, and then pushed into a directory that was not yet a repository.
        var gate = _initLocks.GetOrAdd(repo, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var dir = DirOf(repo);
            if (await IsReadyAsync(dir, branch, remoteUrl is not null, ct))
                return;
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
            var git = new ServiceRepo(dir, branch);
            await git.GitAsync(ct, "init", "--bare", "-q", "-b", branch);
            if (remoteUrl is not null)
            {
                await git.GitAsync(ct, "remote", "add", "origin", remoteUrl);
                var saved = await _mirror!.FetchAsync(dir, branch, ct) ?? throw new InvalidOperationException($"no branch {branch} at the remote of {repo}");
                await git.SetRefAsync(git.MainRef, saved, ct);
            }
            await git.GitAsync(ct, "config", "landing.branch", branch);   // last: its presence is what says the store is complete
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<bool> IsReadyAsync(string dir, string branch, bool needsMain, CancellationToken ct)
    {
        if (!Directory.Exists(dir))
            return false;
        var configured = await GitRunner.RunAsync(dir, ["config", "landing.branch"], ct);
        if (configured.ExitCode != 0 || configured.Stdout.Trim() != branch)
            return false;
        return !needsMain || (await GitRunner.RunAsync(dir, ["rev-parse", "--verify", "-q", $"refs/heads/{branch}"], ct)).ExitCode == 0;
    }

    public string DirOf(string repo) => Path.Combine(_options.Root, "repos", Named(repo) + ".git");

    /// <summary>A repository has one spelling, <c>owner/name</c>: <c>owner/./name</c> or <c>owner//name</c> opens the same store on disk while every
    /// lookup by name (the required checks, the queue) sees another repository, so anything else is refused before it is used.</summary>
    internal static string Named(string repo)
    {
        var parts = (repo ?? "").Split('/');
        if (parts.Length != 2 || parts.Any(p => p.Length == 0 || p.Trim('.').Length == 0 || !p.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            throw new InvalidSubmissionException("repo must be owner/name");
        return repo!;
    }

    /// <summary>Lands the change or says why not. Returns when the landing has its verdict.</summary>
    public Task<LandResult> SubmitAsync(LandSubmission sub, CancellationToken ct = default) => SubmitAsync(sub, recovered: false, ct);

    /// <summary>The queue lives in memory, so a restart used to lose every waiting landing and its client had to send it again (chargehand#1274: ghosts for
    /// hours). Each submission is written to the ledger; a start puts back every one that has no verdict, in the order they came. A client that asks again
    /// with the same id gets the same landing. Returns how many were put back.</summary>
    public int Recover()
    {
        var done = Ledger.Rows("verdict").Select(r => r["id"][0]).ToHashSet(StringComparer.Ordinal);
        var back = Ledger.Rows("submission").Where(r => !done.Contains(r["id"][0])).GroupBy(r => r["id"][0]).Select(g => g.Last()).ToList();
        foreach (var r in back)
        {
            _ = SubmitAsync(LandingRows.Submission(r), recovered: true, CancellationToken.None);
        }
        return back.Count;
    }

    private Task<LandResult> SubmitAsync(LandSubmission sub, bool recovered, CancellationToken ct)
    {
        // "pending" is a verdict from before a landing had to reach GitHub to count: it runs again, which pushes it
        if (Recorded(sub.Id) is { Outcome: not LandOutcome.Held, Mirror: not "pending" } done)
            return Task.FromResult(done);
        var pending = new Pending(sub, new TaskCompletionSource<LandResult>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_lock)
        {
            // The same id again (a client that lost its connection asks again) is the same landing: it gets the same verdict, no second run.
            // Only while it is in flight: a finished landing answers from the ledger, and a held one must run again when asked again.
            if (_known.TryGetValue(sub.Id, out var existing))
                return existing.WaitAsync(ct);
            _known[sub.Id] = pending.Done.Task;
            if (!_queues.TryGetValue(sub.Repo, out var q))
                _queues[sub.Repo] = q = new RepoQueue();
            q.Add(pending);
            if (!q.Running && !_stopping)
            {
                q.Running = true;
                _ = Task.Run(() => DrainAsync(sub.Repo, q), CancellationToken.None);
            }
        }
        if (!recovered)
            Ledger.Append("submission", sub.Id, sub.Repo, LandingRows.Fields(sub));
        Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = [recovered ? "recovered" : "submitted"], ["detail"] = [sub.Head] });
        _run.Ahead?.Changed(sub.Repo);
        return pending.Done.Task.WaitAsync(ct);
    }

    /// <summary>How long a landing of this repository normally takes at most, submit to verdict, from its own landed landings that ran a check; null with none
    /// yet. The upper fence of their times (Q3 + 1.5 x IQR, as in <c>ws land flow</c>), or the longest below four of them. A check that shows no sign of life for
    /// longer is dead, not slow. The slowest landing ever was the bound before: one 67-minute landing gave every later hang 67 minutes (2026-12-24).</summary>
    public TimeSpan? NormalLimit(string repo)
    {
        var submitted = new Dictionary<string, DateTimeOffset>();
        var took = new List<double>();
        foreach (var r in Ledger.Rows().Where(r => Field(r, "repo").Equals(repo, StringComparison.OrdinalIgnoreCase)))
        {
            if (!DateTimeOffset.TryParse(Field(r, "at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
                continue;
            var id = Field(r, "id");
            if (Field(r, "kind") == "stage" && Field(r, "what") == "submitted")
                submitted.TryAdd(id, when);   // a resend keeps the first time
            else if (Field(r, "kind") == "verdict" && Field(r, "outcome").Equals("landed", StringComparison.OrdinalIgnoreCase) && Field(r, "test_runs") != "0" && submitted.TryGetValue(id, out var from))
                took.Add((when - from).TotalSeconds);
        }
        return UpperFence(took) is { } s ? TimeSpan.FromSeconds(s) : null;
    }

    /// <summary>Tukey's upper fence with Python's exclusive quartiles, which <c>ws land flow</c> uses; the longest value below four of them.</summary>
    public static double? UpperFence(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        if (v.Length < 4)
            return v.Length == 0 ? null : v[^1];
        double Quartile(int q)
        {
            var at = q * (v.Length + 1);
            var j = Math.Clamp(at / 4, 1, v.Length - 1);
            var delta = at - j * 4;
            return (v[j - 1] * (4 - delta) + v[j] * delta) / 4;
        }
        var (q1, q3) = (Quartile(1), Quartile(3));
        return q3 + 1.5 * (q3 - q1);
    }

    private static string Field(Dictionary<string, string[]> row, string key) => row.TryGetValue(key, out var v) && v.Length > 0 ? v[0] : "";

    /// <summary>Ends one landing: a queued one leaves its queue, a running one has everything its check started killed; either gets a recorded
    /// verdict (rejected, reason <c>cancelled</c>), so its submitter wakes. -> what was done.</summary>
    public string Cancel(string id)
    {
        Pending? queued = null;
        string? where = null;
        lock (_lock)
        {
            foreach (var (repo, q) in _queues)
                for (var n = q.Items.First; n is not null; n = n.Next)
                    if (n.Value.Sub.Id == id)
                    {
                        queued = n.Value;
                        where = repo;
                        q.Items.Remove(n);
                        _known.Remove(id);
                        break;
                    }
            if (queued is null && _running.TryGetValue(id, out var run))
            {
                run.CancelledByOwner = true;
                run.Ending.Cancel();
                return "cancelling: it is running, everything its check started is being killed";
            }
        }
        if (queued is null)
            return "no such landing in flight";
        var result = Fail(queued.Sub, LandOutcome.Rejected, "cancelled", "removed from the queue by land cancel before its check ran");
        Ledger.Append("verdict", queued.Sub.Id, where!, LandingRows.Fields(result));
        queued.Done.SetResult(result);
        _run.Ahead?.Finished(queued.Sub, landed: false);
        return "cancelled: it was queued and has its verdict";
    }

    /// <summary>A service stop: every running check is ended (nothing it started outlives the service) and nothing new starts. A landing ended this way
    /// gets no verdict, because a stop says nothing about the change: <see cref="Recover"/> runs it again on the next start. Returns when nothing runs.</summary>
    public Task StopAsync()
    {
        lock (_lock)
        {
            _stopping = true;
            foreach (var r in _running.Values)
                r.Ending.Cancel();
            return Task.WhenAll([.. _running.Values.Select(r => r.Ended.Task), _run.Ahead?.StopAsync() ?? Task.CompletedTask]);
        }
    }

    /// <summary>What runs and what waits, per repository, oldest first: one line each.</summary>
    public IReadOnlyList<string> Queue()
    {
        var now = DateTimeOffset.UtcNow;
        var lines = new List<string>();
        lock (_lock)
        {
            foreach (var (id, r) in _running.OrderBy(x => x.Value.Since))
                lines.Add($"running {r.Repo} {id} for {(long)(now - r.Since).TotalSeconds}s");
            foreach (var (repo, q) in _queues.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                foreach (var p in q.Items)
                    lines.Add($"waiting {repo} {p.Sub.Id} for {(long)(now - p.At).TotalSeconds}s");
        }
        return lines;
    }

    public string? Report(string id) => Ledger.Report(id);

    /// <summary>The verdict a landing already has in the ledger (also from before a restart), or null.</summary>
    public LandResult? Recorded(string id) => Ledger.Rows("verdict", id) is { Count: > 0 } rows ? LandingRows.Result(id, rows[^1]) : null;

    private async Task DrainAsync(string repo, RepoQueue q)
    {
        for (; ; )
        {
            Pending next;
            lock (_lock)
            {
                if (_stopping || q.Items.First is null)
                {
                    q.Running = false;
                    return;
                }
                next = q.Items.First.Value;
                q.Items.RemoveFirst();
                q.Current = next;
            }
            LandResult? result;
            using var ending = new CancellationTokenSource();
            var running = new Running(repo, ending, DateTimeOffset.UtcNow);
            lock (_lock)
            {
                _running[next.Sub.Id] = running;
                if (_stopping)      // the stop came between taking this one and listing it
                    ending.Cancel();
            }
            try
            {
                result = await LandAsync(repo, next.Sub, running);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Whatever a landing throws ends that landing, never the queue: an escaped exception used to leave Running set with nobody draining,
                // and every later submitter of the repository waited on a task nobody completed.
                result = Fail(next.Sub, LandOutcome.Held, "error", e.GetType().Name);
            }
            lock (_lock)
                q.Current = null;
            _run.Ahead?.Finished(next.Sub, result?.Outcome == LandOutcome.Landed);
            lock (_lock)
            {
                _running.Remove(next.Sub.Id);
                if (result is not null)
                    _known.Remove(next.Sub.Id);
            }
            if (result is not null)
                next.Done.SetResult(result);
            running.Ended.SetResult();
        }
    }

    /// <summary>One landing to its recorded verdict; null when a service stop ended it first, so it has none and runs again on the next start.</summary>
    private async Task<LandResult?> LandAsync(string repo, LandSubmission sub, Running running)
    {
        var ct = running.Ending.Token;
        LandResult result;
        try
        {
            sub = sub with { Checks = RequiredChecks.Merge(_options.Root, Named(repo), sub.Checks) };
            result = await _run.RunAsync(OpenRepo(repo), sub, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result = Fail(sub, LandOutcome.Rejected, "cancelled", "ended by land cancel: everything the check started was killed");
        }
        catch (InvalidSubmissionException e)
        {
            result = Fail(sub, LandOutcome.Rejected, "invalid", e.Message);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            result = Fail(sub, LandOutcome.Held, "error", DiffScan.Redact(e.Message, _options.Literals ?? []).Text);
        }
        if (result.Outcome != LandOutcome.Landed && EndedByStop(running))
        {
            // Whatever a landing reports while the service goes down (a killed check, a killed git) is about the stop, not the change.
            Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["service-stopped"], ["detail"] = ["runs again when the service starts"] });
            return null;
        }
        if (result is not { Outcome: LandOutcome.Rejected, Reason: "invalid" })     // a refused name has no store to tidy
            await TidyAsync(repo, sub);
        Ledger.Append("verdict", sub.Id, sub.Repo, LandingRows.Fields(result));
        if (sub.BoardItemId is not null && _board is not null)
            await PostBoardStatusAsync(sub, result, CancellationToken.None);
        return result;
    }

    private bool EndedByStop(Running running)
    {
        lock (_lock)
            return _stopping && !running.CancelledByOwner;
    }

    private async Task PostBoardStatusAsync(LandSubmission sub, LandResult result, CancellationToken ct)
    {
        try
        {
            var status = result.Outcome == LandOutcome.Landed ? "landed" : "failed";
            var message = new StringBuilder()
                .Append(CultureInfo.InvariantCulture, $"Landing {sub.Id} ").Append(status);
            if (result.Commit is not null)
                message.Append(CultureInfo.InvariantCulture, $" at commit {result.Commit}");
            if (result.Reason.Length > 0)
                message.Append(CultureInfo.InvariantCulture, $": {result.Reason}");
            if (result.Detail.Length > 0)
                message.Append(CultureInfo.InvariantCulture, $" - {result.Detail}");
            await _board!.PostAsync(sub.BoardItemId!, message.ToString(), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A board post failure does not fail the landing: the ledger has the verdict.
        }
    }

    private ServiceRepo OpenRepo(string repo)
    {
        var dir = DirOf(repo);
        if (!Directory.Exists(dir))
            throw new InvalidSubmissionException($"{repo} is not a repository of the landing service");
        var branch = GitRunner.RunAsync(dir, ["config", "landing.branch"], CancellationToken.None).GetAwaiter().GetResult().Stdout.Trim();
        return new ServiceRepo(dir, branch.Length > 0 ? branch : "main");
    }

    private async Task TidyAsync(string repo, LandSubmission sub)
    {
        if (Directory.Exists(DirOf(repo)))
            await GitRunner.RunAsync(DirOf(repo), ["update-ref", "-d", $"refs/landing/{sub.Id}"], CancellationToken.None);
    }

    private static LandResult Fail(LandSubmission sub, LandOutcome outcome, string reason, string detail) =>
        new(sub.Id, outcome, reason, null, [], "", [], [], detail, 0, "none");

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

        public bool Running { get; set; }

        /// <summary>The one taken off the queue last: until it has its merged commit it still counts as waiting for the plan ahead.</summary>
        public Pending? Current { get; set; }
    }
}
