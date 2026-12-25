using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Engine;

/// <summary>A submission that cannot be landed as given (its commit is missing or unrelated); a rejection, not a fault.</summary>
internal sealed class InvalidSubmissionException(string message) : Exception(message);

/// <summary>What the service's main looked like against the saved copy before a landing.</summary>
/// <summary>What the sync with the saved copy decided. <paramref name="Verdict"/> is set when the saved copy refused the catch-up push: nothing lands on top of it.</summary>
internal sealed record SyncResult(bool Diverged, IReadOnlyList<string> Files, string? Remote, LandResult? Verdict = null);

/// <summary>The merge of a submission onto the service's main: the commit to land, its tree, a conflict, or "already there".</summary>
internal sealed record Integration(string? Commit, string? Tree, IReadOnlyList<string> Conflict, bool AlreadyIn);

/// <summary>One landing, start to verdict (ADR 0102): sync with the saved copy, merge onto the service's own main, scan, check once per tree, push the
/// saved copy, advance main. Nothing here asks the submitter to rebase. A forced landing runs beside a checked one; <see cref="MainTurn"/> keeps them apart.</summary>
internal sealed class LandingRun(LandingOptions options, ILandingMirror? mirror, ICheckRunner runner, IBaselineReporter? reporter, VerdictStore verdicts, LandingLedger ledger,
    IProofRecords? proofRecords)
{
    private readonly ProofLookup _proofLookup = new(proofRecords ?? new HttpProofRecords(options.ProofStore, options.ProofProver, options.ProofPinFile));
    private readonly MainTurn _turn = new();

    /// <summary>Checks the changes that wait behind the one this run lands; null when the service checks one at a time.</summary>
    public CheckAhead? Ahead { get; set; }

    /// <param name="forced">The landing runs in the forced lane, beside whatever is being checked: it has its own checkouts.</param>
    public async Task<LandResult> RunAsync(ServiceRepo repo, LandSubmission sub, bool forced, CancellationToken ct)
    {
        string? lastRemote = null;
        for (; ; )
        {
            var start = await StartAsync(repo, sub, ct);
            if (start.Result is not null)
                return start.Result;
            var step = await LandOneAsync(repo, sub, forced, start, lastRemote, ct);
            if (step.Result is not null)
                return step.Result;
            lastRemote = step.Remote;
        }
    }

    private sealed record Step(LandResult? Result, string? Remote);

    /// <summary>Where a landing starts from: main and the submission merged onto it, or the verdict there is already.</summary>
    private sealed record Start(LandResult? Result, string Main = "", Integration? Merged = null, string? Remote = null);

    private async Task<Start> StartAsync(ServiceRepo repo, LandSubmission sub, CancellationToken ct)
    {
        using var turn = await _turn.TakeAsync(repo, ct);
        var sync = await SyncAsync(repo, sub, ct);
        if (sync.Verdict is not null)
            return new Start(sync.Verdict);
        if (sync.Diverged)
            return new Start(Held(sub, "diverged", $"the saved copy and the service main diverged and replay conflicts in {string.Join(", ", sync.Files)}", sync.Files));
        var main = await repo.MainAsync(ct);
        var merged = await IntegrateAsync(repo, main, sub, ct);
        if (merged.Conflict.Count > 0 && !sub.IsRevert)
            return new Start(await ConflictAsync(repo, main, sub, merged.Conflict, ct));
        if (!merged.AlreadyIn)
            return new Start(null, main, merged, sync.Remote);
        // "already in main" is also a claim about GitHub: push main (nothing to do when it is there) before saying so
        if (mirror is null)
            return new Start(Result(sub, LandOutcome.Landed, "already-landed", main, "none"));
        return new Start(await NotOnGitHubAsync(repo, sub, main, ct) ?? Result(sub, LandOutcome.Landed, "already-landed", main, "pushed"));
    }

    private async Task<Step> LandOneAsync(ServiceRepo repo, LandSubmission sub, bool forced, Start start, string? lastRemote, CancellationToken ct)
    {
        var (verdict, merged) = await PrepareAsync(repo, sub, forced, start.Main, start.Merged!, ct);
        if (verdict is not null)
            return new Step(verdict, null);
        var early = forced ? null : Ahead?.Front(repo, sub, start.Main, await repo.TreeAsync(start.Main, ct), merged.Commit!, merged.Tree!);
        try
        {
            return await CheckAndPushAsync(repo, sub, forced, start with { Merged = merged }, lastRemote, early, ct);
        }
        finally
        {
            if (early is not null)
                await early.EndAsync();     // a cancelled landing gets its verdict when its check's processes are gone, early or not
        }
    }

    /// <summary>The derive commands and the content scan of the merged commit: what lands, or the verdict.</summary>
    private async Task<(LandResult? Verdict, Integration Merged)> PrepareAsync(ServiceRepo repo, LandSubmission sub, bool forced, string main, Integration merged,
        CancellationToken ct)
    {
        var derived = await new DeriveStep(options, runner, ledger).RunAsync(repo, sub, main, merged, ct, Lane(forced) + "merged");
        if (derived.Verdict is not null)
            return (derived.Verdict, merged);
        merged = derived.Merged;
        var scan = await ScanAsync(repo, main, merged.Commit!, ct);
        return scan is null
            ? (null, merged)
            : (Result(sub, LandOutcome.Rejected, "scan", null, "none", files: scan.Value.Paths, detail: "found: " + string.Join(", ", scan.Value.Kinds)), merged);
    }

    /// <summary>The prefix of a lane's checkouts: the two lanes of a repository run at the same time and must not share a directory.</summary>
    private static string Lane(bool forced) => forced ? "forced-" : "";

    /// <summary>What a waiting change would land on top of <paramref name="onto"/>; null when it does not merge there or its derive commands fail.</summary>
    public async Task<Prediction?> PredictAsync(ServiceRepo repo, LandSubmission sub, string onto, string label, CancellationToken ct)
    {
        try
        {
            var merged = await IntegrateAsync(repo, onto, sub, ct);
            if (merged.Commit is null)
                return null;
            var derived = await new DeriveStep(options, runner, ledger).RunAsync(repo, sub, onto, merged, ct, label);
            if (derived.Verdict is not null)
                return null;
            var (commit, tree) = (derived.Merged.Commit!, derived.Merged.Tree!);
            var proof = await _proofLookup.LookupAsync(repo, sub, onto, commit, await repo.ChangedAsync(onto, commit, ct), ct);
            return new Prediction(commit, tree, proof.SkipChecks);
        }
        catch (InvalidSubmissionException)
        {
            return null;    // its own turn rejects it with the reason
        }
    }

    private async Task<Step> CheckAndPushAsync(ServiceRepo repo, LandSubmission sub, bool forced, Start start, string? lastRemote, EarlyRun? early, CancellationToken ct)
    {
        var (main, merged, remote) = (start.Main, start.Merged!, start.Remote);
        var runs = 0;
        bool? testsRan = null;
        IReadOnlyList<string> excluded = [];
        var changed = await repo.ChangedAsync(main, merged.Commit!, ct);
        var proof = await _proofLookup.LookupAsync(repo, sub, main, merged.Commit!, changed, ct);
        if (proof.SkipChecks)
        {
            Stage(sub, "proof-lookup", "skipped checks: " + proof.Detail);
        }
        else
        {
            if (proof.Stage)
                Stage(sub, "proof-lookup", proof.Detail);
            var checks = await new CheckSet(options, runner, reporter, verdicts, ledger) { Lane = Lane(forced) }
                .RunAsync(repo, sub, main, merged.Commit!, merged.Tree!, ct, early);
            if (checks.Verdict is not null)
                return new Step(checks.Verdict with { TestRuns = checks.Runs, TestsRan = checks.TestsRan }, null);
            runs = checks.Runs;
            excluded = checks.Excluded;
            testsRan = checks.TestsRan;
        }
        for (; ; )
        {
            string now;
            using (await _turn.TakeAsync(repo, ct))
            {
                now = await repo.MainAsync(ct);
                if (now == main)
                    return await PushAsync(repo, sub, forced, new Checked(main, merged.Commit!, runs, excluded, testsRan), remote, lastRemote, ct);
            }
            // A forced landing went under this one while it was checked: the checks stand. Statuses may only be posted for a commit whose checks ran, and
            // any other move of main is one the checks have not seen on purpose: then everything runs again on the new main.
            if (forced || sub.Statuses.Count > 0 || !_turn.OnlyForced(main, now))
                return new Step(null, lastRemote);
            var onto = await IntegrateAsync(repo, now, sub, ct);
            if (onto.Conflict.Count > 0)
                return new Step(await ConflictAsync(repo, now, sub, onto.Conflict, ct) with { TestRuns = runs }, null);
            if (onto.AlreadyIn)
                return new Step(null, lastRemote);
            (var verdict, merged) = await PrepareAsync(repo, sub, forced, now, onto, ct);
            if (verdict is not null)
                return new Step(verdict with { TestRuns = runs }, null);
            Stage(sub, "checks-carried", $"a forced landing moved main from {main} to {now}: merged, derived and scanned again on it, the finished checks are kept");
            main = now;
            Ahead?.Front(repo, sub, main, await repo.TreeAsync(main, ct), merged.Commit!, merged.Tree!);   // the ones behind are planned on what lands now
        }
    }

    /// <summary>A commit ready to go out: the main it goes onto and what its checks came to.</summary>
    private sealed record Checked(string Main, string Commit, int Runs, IReadOnlyList<string> Excluded, bool? TestsRan);

    /// <summary>Saves the commit and advances main. The caller holds the turn and has seen that main is still the one the commit goes onto.</summary>
    private async Task<Step> PushAsync(ServiceRepo repo, LandSubmission sub, bool forced, Checked ready, string? remote, string? lastRemote, CancellationToken ct)
    {
        // From here the change goes out: a stop or a cancel comes before the push or not at all, so a pushed change always gets its landed verdict.
        // They still end the waits between retries of a push that never got through.
        var stop = ct;
        ct.ThrowIfCancellationRequested();
        ct = CancellationToken.None;
        var mirrorState = "none";
        if (mirror is not null)
        {
            // GitHub first, main second: main never runs ahead of the saved copy. A refused or unreachable push holds the landing
            // with its reason and leaves main where it was, so the next landing starts from the same base.
            var push = sub.Statuses.Count > 0 && ready.Excluded.Count == 0
                ? await PushWithStatusesAsync(repo, sub, ready.Commit, ct, stop)
                : await PushMirrorAsync(repo, ready.Commit, ct, stop);
            if (push.State == PushState.Raced && remote is not null && (lastRemote is null || remote != lastRemote))
                return new Step(null, remote);
            if (push.State != PushState.Pushed)
                return new Step(Unpushed(sub, push, ready.Runs), null);
            mirrorState = "pushed";
        }
        if (!await repo.AdvanceAsync(ready.Commit, ready.Main, ct))
            return new Step(null, remote);
        if (forced)
            _turn.Forced(ready.Commit, ready.Main);
        return new Step(Result(sub, LandOutcome.Landed, "landed", ready.Commit, mirrorState, excluded: ready.Excluded, runs: ready.Runs, baseRef: ready.Main) with { TestsRan = ready.TestsRan }, null);
    }

    private async Task<SyncResult> SyncAsync(ServiceRepo repo, LandSubmission sub, CancellationToken ct)
    {
        if (mirror is null)
            return new SyncResult(false, [], null);
        var remote = await mirror.FetchAsync(repo.Dir, repo.Branch, ct);
        var local = await repo.MainAsync(ct);
        if (remote is null || remote == local)
            return new SyncResult(false, [], remote);
        if (await repo.IsAncestorAsync(local, remote, ct))
        {
            await repo.AdvanceAsync(remote, local, ct);
            Stage(sub, "main-followed-saved-copy", remote);
            return new SyncResult(false, [], remote);
        }
        if (await repo.IsAncestorAsync(remote, local, ct))
        {
            // main is already ahead (a landing from before this rule): push it first, and land nothing on top of it until it is there
            return new SyncResult(false, [], remote, await NotOnGitHubAsync(repo, sub, local, ct));
        }
        return await ReplayAsync(repo, sub, local, remote, ct);
    }

    /// <summary>The service holds landings the saved copy never got and the saved copy moved on: replay ours on top of theirs by real merges.</summary>
    private async Task<SyncResult> ReplayAsync(ServiceRepo repo, LandSubmission sub, string local, string remote, CancellationToken ct)
    {
        var ours = (await repo.GitAsync(ct, "rev-list", "--reverse", "--no-merges", $"{remote}..{local}")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var tip = remote;
        foreach (var c in ours)
        {
            var m = await repo.MergeAsync(tip, c, ct);
            if (!m.Clean)
                return new SyncResult(true, m.Files, remote);
            tip = await repo.CommitTreeAsync(m.Tree, tip, await repo.MessageAsync(c, ct), await EnvAsync(repo, c, ct), ct);
        }
        await repo.AdvanceAsync(tip, local, ct);
        Stage(sub, "replayed", $"{ours.Length} landing(s) onto the saved copy");
        return new SyncResult(false, [], remote);
    }

    private async Task<Integration> IntegrateAsync(ServiceRepo repo, string main, LandSubmission sub, CancellationToken ct)
    {
        if (!await repo.HasCommitAsync(sub.Head, ct))
            throw new InvalidSubmissionException("the submitted commit is not in the service's store");
        if (await repo.IsAncestorAsync(sub.Head, main, ct))
            return new Integration(null, null, [], true);
        var mergeBase = await repo.MergeBaseAsync(main, sub.Head, ct);
        if (mergeBase == main && await repo.CountAsync($"{main}..{sub.Head}", ct) == 1)
            return new Integration(sub.Head, await repo.TreeAsync(sub.Head, ct), [], false);
        var m = await repo.MergeAsync(main, sub.Head, ct);
        if (!m.Clean)
            return new Integration(null, null, m.Files, false);
        if (m.Tree == await repo.TreeAsync(main, ct))
            return new Integration(null, null, [], true);
        var commit = await repo.CommitTreeAsync(m.Tree, main, await repo.MessageAsync(sub.Head, ct), await EnvAsync(repo, sub.Head, ct), ct);
        return new Integration(commit, m.Tree, [], false);
    }

    private async Task<Dictionary<string, string>> EnvAsync(ServiceRepo repo, string authorOf, CancellationToken ct)
    {
        var env = await repo.AuthorEnvAsync(authorOf, ct);
        env["GIT_COMMITTER_NAME"] = options.CommitterName;
        env["GIT_COMMITTER_EMAIL"] = options.CommitterEmail;
        return env;
    }

    private async Task<(IReadOnlyList<string> Paths, IReadOnlyList<string> Kinds)?> ScanAsync(ServiceRepo repo, string main, string commit, CancellationToken ct)
    {
        var paths = await repo.ChangedAsync(main, commit, ct);
        var found = new List<ScanFinding>();
        foreach (var f in ContentGuard.Scan(await repo.DiffAsync(main, commit, ct), paths, options.Literals ?? [], options.Terms ?? []))
            if (!await IsSealedEnvAsync(repo, commit, f, ct))
                found.Add(f);
        if (found.Count == 0)
            return null;
        return ([.. found.Select(f => f.Path ?? "").Where(p => p.Length > 0).Distinct().Order(StringComparer.Ordinal)], [.. found.Select(f => f.Kind).Distinct().Order(StringComparer.Ordinal)]);
    }

    /// <summary>The one refusal by file name that the content lifts: a changed <c>.env.enc</c> that sops sealed whole. What else the scan found in it stands.</summary>
    private static async Task<bool> IsSealedEnvAsync(ServiceRepo repo, string commit, ScanFinding finding, CancellationToken ct) =>
        finding is { Kind: "secret-file", Path: { } path } && path.EndsWith(".env.enc", StringComparison.Ordinal)
        && await repo.ContentAsync(commit, path, ct) is { } content && SopsDotenv.IsSealed(content);

    private static async Task<LandResult> ConflictAsync(ServiceRepo repo, string main, LandSubmission sub, IReadOnlyList<string> files, CancellationToken ct)
    {
        var other = await repo.OtherChangeAsync(await repo.MergeBaseAsync(main, sub.Head, ct), main, files, ct);
        return Result(sub, LandOutcome.Rejected, "conflict", null, "none", files: files, other: other,
            detail: $"a real overlap with {(other.Length > 0 ? other : "a change already on main")} in {string.Join(", ", files)}");
    }

    // derive: about a minute in all, enough for a short GitHub blip while the repository queue waits; a longer outage is held and shipped again
    private static readonly TimeSpan[] DefaultMirrorRetries = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45)];

    /// <summary>Pushes <paramref name="commit"/> and returns null once GitHub has it, otherwise the held verdict that says why not.</summary>
    private async Task<LandResult?> NotOnGitHubAsync(ServiceRepo repo, LandSubmission sub, string commit, CancellationToken ct)
    {
        var push = await PushMirrorAsync(repo, commit, ct, ct);
        return push.State == PushState.Pushed ? null : Unpushed(sub, push);
    }

    private LandResult Unpushed(LandSubmission sub, PushResult push, int runs = 0)
    {
        Stage(sub, "mirror-" + MirrorReason(push.State), DiffScan.Redact(push.Message, options.Literals ?? []).Text);
        return MirrorVerdict(sub, push, options.Literals ?? [], runs);
    }

    /// <summary>For a repository whose rules on GitHub ask for passing statuses: GitHub takes a status only for a commit it has, so the commit goes to a side
    /// branch, gets the statuses its checks earned, and then main moves to it. GitHub's rule still decides.</summary>
    private async Task<PushResult> PushWithStatusesAsync(ServiceRepo repo, LandSubmission sub, string commit, CancellationToken ct, CancellationToken stop)
    {
        if (options.Statuses is not { } statuses)
            return new PushResult(PushState.Failed, "this service cannot post the statuses the submission asks for");
        var side = "landing/" + sub.Id;
        var saved = await mirror!.PushAsync(repo.Dir, commit, side, ct);
        if (saved.State == PushState.Raced)   // left behind by an earlier try that ended in the middle
        {
            await mirror.DeleteAsync(repo.Dir, side, ct);
            saved = await mirror.PushAsync(repo.Dir, commit, side, ct);
        }
        if (saved.State != PushState.Pushed)
            return saved;
        try
        {
            await statuses.PostAsync(sub.Repo, commit, sub.Statuses, ct);
            return await PushMirrorAsync(repo, commit, ct, stop);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new PushResult(PushState.Failed, "a required status was not posted: " + e.Message);
        }
        finally
        {
            await mirror.DeleteAsync(repo.Dir, side, CancellationToken.None);
        }
    }

    private async Task<PushResult> PushMirrorAsync(ServiceRepo repo, string commit, CancellationToken ct, CancellationToken stop)
    {
        var delays = options.MirrorRetryDelays ?? DefaultMirrorRetries;
        for (var attempt = 0; ; attempt++)
        {
            var push = await mirror!.PushAsync(repo.Dir, commit, repo.Branch, ct);
            if (push.State != PushState.Unreachable || attempt >= delays.Count)
                return push;
            try
            {
                await Task.Delay(delays[attempt], stop);
            }
            catch (OperationCanceledException)
            {
                return push;
            }
        }
    }

    private static string MirrorReason(PushState state) => state switch
    {
        PushState.Refused => "refused",
        PushState.Unreachable => "unreachable",
        PushState.Raced => "raced",
        _ => "failed",
    };

    private static LandResult MirrorVerdict(LandSubmission sub, PushResult push, IReadOnlyList<string> literals, int runs)
    {
        var said = DiffScan.Redact(push.Message, literals).Text;
        var why = push.State == PushState.Refused ? "GitHub refused the push" : "the push to GitHub did not go through";
        // held, never rejected: a rejected verdict is remembered for its id, and this change is fine once GitHub accepts it
        return Result(sub, LandOutcome.Held, "mirror-" + MirrorReason(push.State), null, "not-pushed", detail: why + ", so it does not count as landed: " + said, runs: runs);
    }

    private void Stage(LandSubmission sub, string what, string detail) =>
        ledger.Append("stage", sub.Id, sub.Repo, new Dictionary<string, string[]> { ["what"] = [what], ["detail"] = [detail] });

    private static LandResult Held(LandSubmission sub, string reason, string detail, IReadOnlyList<string> files) =>
        Result(sub, LandOutcome.Held, reason, null, "none", files: files, detail: detail);

    private static LandResult Result(LandSubmission sub, LandOutcome outcome, string reason, string? commit, string mirror, IReadOnlyList<string>? files = null,
        string other = "", IReadOnlyList<string>? excluded = null, string detail = "", int runs = 0, string? baseRef = null) =>
        new(sub.Id, outcome, reason, commit, files ?? [], other, [], excluded ?? [], detail, runs, mirror) { Base = baseRef };
}
