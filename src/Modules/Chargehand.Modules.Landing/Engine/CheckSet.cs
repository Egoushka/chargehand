using System.Security.Cryptography;
using System.Text;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>The outcome of a landing's checks: a verdict to return (red or held), or null to go on; what was excluded as already red on main; runs started;
/// whether any check had a test to answer for (null: not known).</summary>
internal sealed record CheckOutcome(LandResult? Verdict, IReadOnlyList<string> Excluded, int Runs, bool? TestsRan);

/// <summary>Runs a landing's checks on a checkout of the merged commit, once per tree: a check that has a verdict for this tree is not run again, a test
/// that is red on main and not touched by the change does not count against it (and is filed once), and an infra error is retried here, never returned.
/// A landing none of whose checks came to a result (each failed naming no test, on main too: a build the box cannot do) is held as <c>could-not-test</c>: nothing says the change works.</summary>
internal sealed class CheckSet(LandingOptions options, ICheckRunner runner, IBaselineReporter? reporter, VerdictStore verdicts, LandingLedger ledger)
{
    /// <summary>The prefix of the checkouts these checks run in; lanes that run at the same time have different ones.</summary>
    public string Lane { get; init; } = "";

    private int _runs;
    private string? _merged;   // the checkout of the merged commit, made for the first check that runs
    private readonly List<string> _excluded = [];
    private readonly List<bool?> _tests = [];

    public async Task<CheckOutcome> RunAsync(ServiceRepo repo, LandSubmission sub, string main, string commit, string tree, CancellationToken ct, EarlyRun? early = null)
    {
        if (sub.Checks.Count == 0)
            return new CheckOutcome(null, [], 0, false);
        var ran = false;
        List<string> untested = [];
        foreach (var check in sub.Checks)
        {
            var known = verdicts.Get(sub.Repo, tree, check, check.Required);
            string tail = "(a verdict for this tree was already recorded)";
            if (known is null)
            {
                (known, tail, var ended) = await AnswerAsync(repo, sub, check, main, commit, tree, early, ct);
                if (ended is not null)
                    return Done(ended);
            }
            else
                CheckRecord.Known(ledger, sub, check, known.Passed);
            _tests.Add(known!.TestsRan);
            if (known.Passed || known.Failed.Count > 0)
                ran = true;
            else
                untested.Add($"check {check.Id} failed without naming a test, on main too\n{tail}");
            if (!known.Passed && await CountsAsync(repo, sub, check, main, commit, tree, known, ct) is { Count: > 0 } real)
                return Done(Verdict(sub, LandOutcome.Rejected, "red", ProcessCheckRunner.Names(real), tail, $"check {check.Id} failed{ProcessCheckRunner.WhyCounted(real)}"));
        }
        if (!ran)
            return Done(Verdict(sub, LandOutcome.Held, "could-not-test", [], "", string.Join('\n', untested)));
        return Done(null);
    }

    /// <summary>Runs a check that has no verdict for this tree and records what it came to; or the result that ends the landing here.</summary>
    private async Task<(StoredVerdict? Known, string Tail, LandResult? Ended)> AnswerAsync(ServiceRepo repo, LandSubmission sub, LandingCheck check, string main, string commit, string tree, EarlyRun? early, CancellationToken ct)
    {
        DateTimeOffset? askedAhead = ledger.Now;
        var run = early is null ? null : await EarlyAsync(early, sub, check, ct);
        if (run is null)
        {
            askedAhead = null;
            _merged ??= await repo.CheckoutAsync(options.Root, sub.Repo, commit, Lane + "merged", ct);
            run = await RunStableAsync(_merged, check, sub, main, commit, tree, ct, mayStop: true);
        }
        CheckRecord.Ran(ledger, sub, check, run, askedAhead, options.Literals ?? []);
        if (run.Output.StoppedEarly && run.Infra is null)
        {
            // Never recorded: a later landing of this tree could excuse its failures, and the tests it left out would never have run.
            var stopped = new StoredVerdict(run.Passed, run.Failed, run.Output.TestsRan, main);
            if (!run.Passed && await CountsAsync(repo, sub, check, main, commit, tree, stopped, ct, note: false) is { Count: > 0 } own)
                return (null, "", Verdict(sub, LandOutcome.Rejected, "red", ProcessCheckRunner.Names(own), run.Tail, $"check {check.Id} failed{ProcessCheckRunner.WhyCounted(own)}"));
            _merged = await repo.CheckoutAsync(options.Root, sub.Repo, commit, Lane + "merged", ct);
            run = await RunStableAsync(_merged, check, sub, main, commit, tree, ct);
            CheckRecord.Ran(ledger, sub, check, run, null, options.Literals ?? []);
            if (run.Output.StoppedEarly)
                return (null, "", Verdict(sub, LandOutcome.Held, "infra", [], run.Tail, $"check {check.Id} stopped early though it was not allowed to"));
        }
        if (run.Infra is not null)
            return (null, "", Verdict(sub, LandOutcome.Held, "infra", [], run.Tail, $"check {check.Id}: {run.Infra} twice in a row"));
        verdicts.Record(sub.Repo, tree, check, run.Passed, run.Failed, run.Output.TestsRan, main);
        return (new StoredVerdict(run.Passed, run.Failed, run.Output.TestsRan, main), run.Tail, null);
    }

    /// <summary>What the check came to when it ran before this change's turn, on this same main and tree; null when it has to run now.</summary>
    private async Task<CheckRun?> EarlyAsync(EarlyRun early, LandSubmission sub, LandingCheck check, CancellationToken ct)
    {
        var run = await early.ResultAsync(check, ct);
        if (run is null)
            return null;
        _runs++;
        ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["checked-ahead"], ["detail"] = [check.Id] });
        return run;
    }

    private CheckOutcome Done(LandResult? verdict) => new(verdict, [.. _excluded], _runs, _tests.Contains(true) ? true : _tests.Count == 0 || _tests.Contains(null) ? null : false);

    /// <summary>The failing tests that are this change's own: those not already red on main, plus any test whose path the change touches.</summary>
    private async Task<IReadOnlyList<string>> CountsAsync(ServiceRepo repo, LandSubmission sub, LandingCheck check, string main, string commit, string tree, StoredVerdict mine, CancellationToken ct, bool note = true)
    {
        var failed = mine.Failed.Count > 0 ? mine.Failed : [check.Id];
        var baseline = await BaselineAsync(repo, sub, check, main, commit, tree, mine.Failed, ct);
        var changed = await repo.ChangedAsync(main, commit, ct);
        // A check that is no test is judged by its findings: one main has as well is main's, one it has not (or a check that shows none) is the change's.
        var excluded = failed.Where(f => baseline.Contains(f) && (f.StartsWith(ProcessCheckRunner.NoTest, StringComparison.Ordinal)
            ? f.Contains(ProcessCheckRunner.Finding, StringComparison.Ordinal)
            : !changed.Any(p => f.Contains(p, StringComparison.Ordinal) || p.EndsWith("/" + f, StringComparison.Ordinal)))).ToList();
        if (!note)
            return [.. failed.Except(excluded)];
        if (excluded.Count > 0)
            await FileAsync(sub, check, ProcessCheckRunner.Names(excluded), main, ct);
        _excluded.AddRange(ProcessCheckRunner.Names(excluded));
        return [.. failed.Except(excluded)];
    }

    /// <summary>The check run on main with the change's own scope: LAND_HEAD names the change's commit, so a check that picks its tests from the diff between
    /// LAND_BASE and LAND_HEAD runs on main the tests the change selects (with LAND_HEAD = main it would select none and pass, and a test red on main would
    /// count against the change). The verdict is kept under main's tree and the change's tree together, since another change selects other tests. The run is told in
    /// LAND_FAILED which names failed and may run only those; when its output says it did, its verdict is kept under these names too, as it says nothing about others.</summary>
    private async Task<IReadOnlyList<string>> BaselineAsync(ServiceRepo repo, LandSubmission sub, LandingCheck check, string main, string commit, string tree, IReadOnlyList<string> failed, CancellationToken ct)
    {
        var mainTree = await repo.TreeAsync(main, ct);
        var only = OnlyFailed(failed);
        var scoped = $"{mainTree}+{tree}";
        var named = only is null ? scoped : scoped + "+" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(only)));
        var known = verdicts.Get(sub.Repo, scoped, check, check.Required) ?? verdicts.Get(sub.Repo, named, check, check.Required);
        if (known is null)
        {
            var dir = await repo.CheckoutAsync(options.Root, sub.Repo, main, Lane + "main", ct);
            var run = await RunStableAsync(dir, check, sub, main, commit, mainTree, ct, onlyFailed: only);
            if (run.Infra is not null)
                return [];
            verdicts.Record(sub.Repo, run.Output.OnlyFailedRan ? named : scoped, check, run.Passed, run.Failed);
            known = new StoredVerdict(run.Passed, run.Failed);
        }
        return known.Passed ? [] : known.Failed.Count > 0 ? known.Failed : [check.Id];
    }

    /// <summary>The failed names for LAND_FAILED, one per line; null when there are none or they cannot be passed whole (then all of it runs).</summary>
    internal static string? OnlyFailed(IReadOnlyList<string> failed)
    {
        var names = ProcessCheckRunner.Names(failed).Order(StringComparer.Ordinal).ToList();
        var text = string.Join('\n', names);
        return names.Count == 0 || names.Any(n => n.AsSpan().ContainsAny('\0', '\n')) || Encoding.UTF8.GetByteCount(text) > MaxNamesBytes ? null : text;
    }

    /// <summary>Linux refuses to start a process with one variable of 128 KiB or more (MAX_ARG_STRLEN), its name included.</summary>
    private const int MaxNamesBytes = 127 * 1024;

    private async Task FileAsync(LandSubmission sub, LandingCheck check, IReadOnlyList<string> failed, string main, CancellationToken ct)
    {
        var key = $"{sub.Repo}\u001f{check.Id}\u001f{string.Join('\u001e', failed.Order(StringComparer.Ordinal))}";
        if (reporter is null || ledger.Has("baseline", key))
            return;
        try
        {
            await reporter.FileAsync(sub.Repo, check.Id, failed, main, ct);
            ledger.Append("baseline", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["key"] = [key], ["check"] = [check.Id], ["failed"] = [.. failed] });
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["baseline-report-failed"], ["detail"] = [e.GetType().Name] });
        }
    }

    /// <summary>Runs a check; an infra error is run again after waiting as long as the failed attempt took, until it passes or fails for the same infra reason
    /// twice in a row (then it is held, not red). The wait and the stop are read from the runs, not set.</summary>
    internal async Task<CheckRun> RunStableAsync(string dir, LandingCheck check, LandSubmission sub, string main, string commit, string tree, CancellationToken ct, bool mayStop = false, string? onlyFailed = null, string? aheadMark = null)
    {
        var env = new Dictionary<string, string> { ["LAND_REPO"] = sub.Repo, ["LAND_BASE"] = main, ["LAND_HEAD"] = commit, ["LAND_TREE"] = tree };
        if (mayStop)   // the runner reads from the kept outputs which tests are likeliest to fail, and may end at one that stands
            env["LAND_STOP_EARLY"] = options.Root;
        if (onlyFailed is not null)
            env["LAND_FAILED"] = onlyFailed;
        if (aheadMark is not null)   // while this file is there the check runs before its change's turn, and the lease door serves the checks at the front first
            env["LAND_AHEAD"] = aheadMark;
        string? last = null;
        for (; ; )
        {
            _runs++;
            var began = ledger.Now;
            var sandbox = new CheckSandbox(options);
            var (confined, stage) = sandbox.Enter(check, sub.Id, tree, env, dir);
            CheckRun? run = null;
            try
            {
                run = (await runner.RunAsync(dir, confined, env, ct)) with { Began = began };
            }
            finally
            {
                if (stage is not null)
                    CheckStores.Close(stage, run is { Passed: true, Infra: null });
            }
            if (run.Infra is null || run.Infra == last)
                return run;
            ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = ["infra-retry"], ["detail"] = [check.Id + ": " + run.Infra], ["tail"] = [run.Tail] });   // the output is the only way to tell why
            last = run.Infra;
            await Task.Delay(run.Elapsed, ct);
        }
    }

    private static LandResult Verdict(LandSubmission sub, LandOutcome outcome, string reason, IReadOnlyList<string> failed, string tail, string detail) =>
        new(sub.Id, outcome, reason, null, [], "", failed, [], detail + (tail.Length > 0 ? "\n" + tail : ""), 0, "none");
}
