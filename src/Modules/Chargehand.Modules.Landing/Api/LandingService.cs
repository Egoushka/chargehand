using System.Globalization;
using System.Text;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Api;

/// <summary>The landing service (ADR 0102, D-274): the service's own main is the truth and GitHub is where it is saved. An agent submits a change and
/// waits for one verdict. Per repository, landings run one at a time, first in first out (an incident fix or a revert goes first); the service merges the
/// change onto its main itself, so a main that moved is never the submitter's problem, and only a real overlap comes back, naming the files and the other
/// change. The verdict event is written once, to the ledger, with the service's own timestamp.</summary>
public sealed class LandingService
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
            string[] V(string k) => r.TryGetValue(k, out var v) ? v : [];
            var ids = V("check_id");
            var cmds = V("check_cmd");
            var checks = ids.Select((id, i) => new LandingCheck(id, i < cmds.Length ? cmds[i] : "")).ToList();
            _ = SubmitAsync(new LandSubmission(r["repo"][0], r["id"][0], V("head").FirstOrDefault() ?? "", checks, V("incident").FirstOrDefault() == "1", V("revert").FirstOrDefault() == "1"),
                recovered: true, CancellationToken.None);
        }
        return back.Count;
    }

    private Task<LandResult> SubmitAsync(LandSubmission sub, bool recovered, CancellationToken ct)
    {
        if (Recorded(sub.Id) is { Outcome: not LandOutcome.Held } done)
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
            if (sub.Incident || sub.IsRevert)
                q.Items.AddFirst(pending);
            else
                q.Items.AddLast(pending);
            if (!q.Running)
            {
                q.Running = true;
                _ = Task.Run(() => DrainAsync(sub.Repo, q), CancellationToken.None);
            }
        }
        if (!recovered)
            Ledger.Append("submission", sub.Id, sub.Repo, new Dictionary<string, string[]>
            {
                ["head"] = [sub.Head],
                ["incident"] = [sub.Incident ? "1" : "0"],
                ["revert"] = [sub.IsRevert ? "1" : "0"],
                ["check_id"] = [.. sub.Checks.Select(c => c.Id)],
                ["check_cmd"] = [.. sub.Checks.Select(c => c.Command)],
            });
        Ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = [recovered ? "recovered" : "submitted"], ["detail"] = [sub.Head] });
        return pending.Done.Task.WaitAsync(ct);
    }

    /// <summary>The longest this repository's landed landings took from submit to verdict, from the ledger; null with no landed landing yet. A check that
    /// shows no sign of life for longer than the slowest landing ever took is dead, not slow: the bound is the repository's own record, not a number.</summary>
    public TimeSpan? SlowestLanding(string repo)
    {
        var submitted = new Dictionary<string, DateTimeOffset>();
        TimeSpan? slowest = null;
        foreach (var r in Ledger.Rows().Where(r => Field(r, "repo").Equals(repo, StringComparison.OrdinalIgnoreCase)))
        {
            if (!DateTimeOffset.TryParse(Field(r, "at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
                continue;
            var id = Field(r, "id");
            if (Field(r, "kind") == "stage" && Field(r, "what") == "submitted")
                submitted.TryAdd(id, when);   // a resend keeps the first time
            else if (Field(r, "kind") == "verdict" && Field(r, "outcome").Equals("landed", StringComparison.OrdinalIgnoreCase) && submitted.TryGetValue(id, out var from))
                slowest = slowest is { } so && so >= when - from ? so : when - from;
        }
        return slowest;
    }

    private static string Field(Dictionary<string, string[]> row, string key) => row.TryGetValue(key, out var v) && v.Length > 0 ? v[0] : "";

    /// <summary>Ends one landing: a queued one leaves its queue, a running one has its check's whole process group killed; either gets a recorded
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
                run.Ending.Cancel();
                return "cancelling: it is running, its check's process group is being killed";
            }
        }
        if (queued is null)
            return "no such landing in flight";
        var result = Fail(queued.Sub, LandOutcome.Rejected, "cancelled", "removed from the queue by land cancel before its check ran");
        Ledger.Append("verdict", queued.Sub.Id, where!, Fields(result));
        queued.Done.SetResult(result);
        return "cancelled: it was queued and has its verdict";
    }

    /// <summary>Ends every landing now (a service stop): nothing a check started outlives the service. Returns when each has its verdict.</summary>
    public Task CancelAllAsync()
    {
        lock (_lock)
        {
            foreach (var r in _running.Values)
                r.Ending.Cancel();
            return Task.WhenAll(_running.Keys.Select(id => _known.TryGetValue(id, out var t) ? t : Task.CompletedTask));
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
    public LandResult? Recorded(string id) => Ledger.Rows("verdict", id) is { Count: > 0 } rows ? FromRow(id, rows[^1]) : null;

    private static LandResult FromRow(string id, Dictionary<string, string[]> r)
    {
        string One(string k) => r.TryGetValue(k, out var v) ? v[0] : "";
        string[] Many(string k) => r.TryGetValue(k, out var v) ? [.. v.Where(x => x.Length > 0)] : [];
        var commit = One("commit");
        var baseCommit = One("base");
        return new LandResult(id, Enum.Parse<LandOutcome>(One("outcome"), ignoreCase: true), One("reason"), commit.Length > 0 ? commit : null, Many("files"), One("other_change"),
            Many("failed_tests"), Many("excluded"), One("detail"), int.Parse(One("test_runs"), System.Globalization.CultureInfo.InvariantCulture), One("mirror"))
        {
            Base = baseCommit.Length > 0 ? baseCommit : null,
        };
    }

    private async Task DrainAsync(string repo, RepoQueue q)
    {
        for (; ; )
        {
            Pending next;
            lock (_lock)
            {
                if (q.Items.First is null)
                {
                    q.Running = false;
                    return;
                }
                next = q.Items.First.Value;
                q.Items.RemoveFirst();
            }
            LandResult result;
            using var ending = new CancellationTokenSource();
            lock (_lock)
                _running[next.Sub.Id] = new Running(repo, ending, DateTimeOffset.UtcNow);
            try
            {
                result = await LandAsync(repo, next.Sub, ending.Token);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Whatever a landing throws ends that landing, never the queue: an escaped exception used to leave Running set with nobody draining,
                // and every later submitter of the repository waited on a task nobody completed.
                result = Fail(next.Sub, LandOutcome.Held, "error", e.GetType().Name);
            }
            lock (_lock)
            {
                _running.Remove(next.Sub.Id);
                _known.Remove(next.Sub.Id);
            }
            next.Done.SetResult(result);
        }
    }

    private async Task<LandResult> LandAsync(string repo, LandSubmission sub, CancellationToken ct)
    {
        LandResult result;
        try
        {
            sub = sub with { Checks = RequiredChecks.Merge(_options.Root, Named(repo), sub.Checks) };
            result = await _run.RunAsync(OpenRepo(repo), sub, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result = Fail(sub, LandOutcome.Rejected, "cancelled", "ended by land cancel or a service stop: the check's whole process group was killed");
        }
        catch (InvalidSubmissionException e)
        {
            result = Fail(sub, LandOutcome.Rejected, "invalid", e.Message);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            result = Fail(sub, LandOutcome.Held, "error", DiffScan.Redact(e.Message, _options.Literals ?? []).Text);
        }
        if (result is not { Outcome: LandOutcome.Rejected, Reason: "invalid" })     // a refused name has no store to tidy
            await TidyAsync(repo, sub);
        Ledger.Append("verdict", sub.Id, sub.Repo, Fields(result));
        if (sub.BoardItemId is not null && _board is not null)
            await PostBoardStatusAsync(sub, result, ct);
        return result;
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

    private static Dictionary<string, string[]> Fields(LandResult r) => new()
    {
        ["outcome"] = [r.Outcome.ToString().ToLowerInvariant()],
        ["reason"] = [r.Reason],
        ["commit"] = [r.Commit ?? ""],
        ["files"] = [.. r.Files],
        ["other_change"] = [r.OtherChange],
        ["failed_tests"] = [.. r.FailedTests],
        ["excluded"] = [.. r.Excluded],
        ["detail"] = [r.Detail],
        ["test_runs"] = [r.TestRuns.ToString(System.Globalization.CultureInfo.InvariantCulture)],
        ["mirror"] = [r.Mirror],
        ["base"] = [r.Base ?? ""],
    };

    private sealed record Pending(LandSubmission Sub, TaskCompletionSource<LandResult> Done)
    {
        public DateTimeOffset At { get; } = DateTimeOffset.UtcNow;
    }

    private sealed record Running(string Repo, CancellationTokenSource Ending, DateTimeOffset Since);

    private sealed class RepoQueue
    {
        public LinkedList<Pending> Items { get; } = new();

        public bool Running { get; set; }
    }
}
