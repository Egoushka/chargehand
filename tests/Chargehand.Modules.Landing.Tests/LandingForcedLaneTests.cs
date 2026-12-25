using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A forced landing (an incident with no checks of its own) has its own lane: it does not wait behind a landing whose checks run, and that one still
/// lands, on top of it. There is never more than one push at a time.</summary>
public sealed class LandingForcedLaneTests : IDisposable
{
    private const string Repo = "owner/app";
    private static readonly LandingCheck Unit = new("unit", "run-tests");
    private static readonly LandingCheck Required = new("fast-tier", "checks passed in the landing service");
    private static readonly TimeSpan Hang = TimeSpan.FromSeconds(60);
    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "agent",
        ["GIT_AUTHOR_EMAIL"] = "agent@example.invalid",
        ["GIT_COMMITTER_NAME"] = "agent",
        ["GIT_COMMITTER_EMAIL"] = "agent@example.invalid",
    };

    private readonly TempDir _dir = new();
    private readonly string _remote;
    private readonly GatedRunner _runner = new();
    private readonly GatedMirror _mirror = new(new GitMirror());
    private readonly RecordingStatuses _statuses = new();
    private readonly LandingService _svc;
    private int _clones;

    public LandingForcedLaneTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        Git(_dir.Path, "init", "-q", "--bare", "-b", "main", _remote);
        var seed = Clone();
        File.WriteAllText(Path.Combine(seed, "a.txt"), "one\ntwo\nthree\n");
        File.WriteAllText(Path.Combine(seed, "b.txt"), "alpha\nbeta\ngamma\n");
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "base");
        Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
        _svc = NewService();
        _svc.InitRepoAsync(Repo, _remote).GetAwaiter().GetResult();
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task A_forced_change_lands_while_another_is_checked_and_that_one_lands_on_top_without_checking_again()
    {
        var checkedOne = _svc.SubmitAsync(Change("slow", "a.txt", "ONE\ntwo\nthree\n"));
        await _runner.Checking.Task.WaitAsync(Hang);

        var forced = await _svc.SubmitAsync(Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n")).WaitAsync(Hang);

        Assert.Equal(LandOutcome.Landed, forced.Outcome);
        Assert.False(checkedOne.IsCompleted);
        Assert.Equal(forced.Commit, RemoteMain());

        _runner.PassChecks.SetResult();
        var after = await checkedOne.WaitAsync(Hang);

        Assert.Equal((LandOutcome.Landed, forced.Commit), (after.Outcome, after.Base));
        Assert.Equal(after.Commit, RemoteMain());
        Assert.Equal(RemoteMain(), ServiceMain());
        Assert.StartsWith("ONE", Show("a.txt"), StringComparison.Ordinal);
        Assert.EndsWith("GAMMA", Show("b.txt"), StringComparison.Ordinal);
        Assert.Equal(1, _runner.Checks);
        Assert.Contains(_svc.Ledger.Rows("stage", "slow"), r => r["what"][0] == "checks-carried");
    }

    [Fact]
    public async Task A_forced_change_is_not_listed_as_something_a_checked_one_waited_behind()
    {
        var slow = _svc.SubmitAsync(Change("slow", "a.txt", "ONE\ntwo\nthree\n"));
        await _runner.Checking.Task.WaitAsync(Hang);
        var next = _svc.SubmitAsync(Change("next", "c.txt", "new\n"));
        await _svc.SubmitAsync(Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n")).WaitAsync(Hang);

        _runner.PassChecks.SetResult();
        await slow.WaitAsync(Hang);
        await next.WaitAsync(Hang);

        var row = Assert.Single(_svc.Ledger.Rows("stage", "next"), r => r["what"][0] == "check");
        Assert.Equal(["slow"], row["behind"]);
    }

    [Fact]
    public async Task A_forced_change_that_arrives_during_a_push_waits_for_that_push()
    {
        _mirror.HoldFirstPush = true;
        var first = _svc.SubmitAsync(Change("pushing", "a.txt", "ONE\ntwo\nthree\n") with { Checks = [] });
        await _mirror.Pushing.Task.WaitAsync(Hang);

        var forced = _svc.SubmitAsync(Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n"));
        await Assert.ThrowsAsync<TimeoutException>(() => forced.WaitAsync(TimeSpan.FromSeconds(3)));
        _mirror.FinishPush.SetResult();

        var one = await first.WaitAsync(Hang);
        var two = await forced.WaitAsync(Hang);
        Assert.Equal((LandOutcome.Landed, LandOutcome.Landed), (one.Outcome, two.Outcome));
        Assert.Equal(one.Commit, two.Base);
        Assert.Equal(two.Commit, RemoteMain());
        Assert.Equal(1, _mirror.MostAtOnce);
    }

    [Fact]
    public async Task A_stop_while_both_are_in_flight_loses_neither_and_lands_each_once()
    {
        var slow = Change("slow", "a.txt", "ONE\ntwo\nthree\n");
        var forced = Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n") with { Derive = [new LandingCheck("gen", "derive")] };
        var one = _svc.SubmitAsync(slow);
        await _runner.Checking.Task.WaitAsync(Hang);
        var two = _svc.SubmitAsync(forced);
        await _runner.Deriving.Task.WaitAsync(Hang);

        await _svc.StopAsync().WaitAsync(Hang);

        Assert.False(one.IsCompleted);
        Assert.False(two.IsCompleted);
        Assert.Empty(_svc.Ledger.Rows("verdict"));

        _runner.PassChecks.SetResult();
        _runner.PassDerive.SetResult();
        var restarted = NewService();
        Assert.Equal(2, restarted.Recover());
        foreach (var sub in new[] { slow, forced })
            Assert.Equal(LandOutcome.Landed, (await restarted.SubmitAsync(sub).WaitAsync(Hang)).Outcome);
        Assert.Equal(2, restarted.Ledger.Rows("verdict").Count);
        Assert.Equal("3", Git(_remote, "rev-list", "--count", "refs/heads/main"));
    }

    [Fact]
    public async Task A_stop_after_the_forced_change_landed_checks_the_other_again_on_top_of_it()
    {
        var slow = Change("slow", "a.txt", "ONE\ntwo\nthree\n");
        _ = _svc.SubmitAsync(slow);
        await _runner.Checking.Task.WaitAsync(Hang);
        var forced = await _svc.SubmitAsync(Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n")).WaitAsync(Hang);
        await _svc.StopAsync().WaitAsync(Hang);

        _runner.PassChecks.SetResult();
        var restarted = NewService();
        Assert.Equal(1, restarted.Recover());
        var after = await restarted.SubmitAsync(slow).WaitAsync(Hang);

        Assert.Equal((LandOutcome.Landed, forced.Commit), (after.Outcome, after.Base));
        Assert.Equal(2, _runner.Checks);
    }

    [Fact]
    public async Task A_change_whose_repository_requires_statuses_is_checked_again_on_top_of_the_forced_one()
    {
        var checkedOne = _svc.SubmitAsync(Change("slow", "a.txt", "ONE\ntwo\nthree\n") with { Statuses = [Required] });
        await _runner.Checking.Task.WaitAsync(Hang);
        await _svc.SubmitAsync(Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n")).WaitAsync(Hang);

        _runner.PassChecks.SetResult();
        var after = await checkedOne.WaitAsync(Hang);

        Assert.Equal(LandOutcome.Landed, after.Outcome);
        Assert.Equal(2, _runner.Checks);
        Assert.Equal([after.Commit!], _statuses.Commits);
    }

    [Fact]
    public async Task A_move_of_main_that_was_not_a_forced_landing_is_checked_again()
    {
        var checkedOne = _svc.SubmitAsync(Change("slow", "a.txt", "ONE\ntwo\nthree\n"));
        await _runner.Checking.Task.WaitAsync(Hang);
        var other = Clone();
        File.WriteAllText(Path.Combine(other, "other.txt"), "from somewhere else\n");
        Git(other, "add", "-A");
        Git(other, "commit", "-q", "-m", "someone else");
        Git(other, "push", "-q", "origin", "HEAD:refs/heads/main");
        await _svc.SubmitAsync(Forced("forced", "b.txt", "alpha\nbeta\nGAMMA\n")).WaitAsync(Hang);

        _runner.PassChecks.SetResult();

        Assert.Equal(LandOutcome.Landed, (await checkedOne.WaitAsync(Hang)).Outcome);
        Assert.Equal(2, _runner.Checks);
    }

    [Fact]
    public async Task A_checked_change_that_overlaps_the_forced_one_is_rejected_naming_the_files()
    {
        var checkedOne = _svc.SubmitAsync(Change("slow", "a.txt", "ONE\ntwo\nthree\n"));
        await _runner.Checking.Task.WaitAsync(Hang);
        var forced = await _svc.SubmitAsync(Forced("forced", "a.txt", "uno\ntwo\nthree\n")).WaitAsync(Hang);

        _runner.PassChecks.SetResult();
        var after = await checkedOne.WaitAsync(Hang);

        Assert.Equal((LandOutcome.Rejected, "conflict"), (after.Outcome, after.Reason));
        Assert.Equal(["a.txt"], after.Files);
        Assert.Equal(forced.Commit, RemoteMain());
    }

    [Fact]
    public async Task Forced_changes_wait_for_each_other_and_a_waiting_one_can_be_cancelled()
    {
        var first = _svc.SubmitAsync(Forced("forced-1", "a.txt", "ONE\ntwo\nthree\n") with { Derive = [new LandingCheck("gen", "derive")] });
        await _runner.Deriving.Task.WaitAsync(Hang);
        var second = _svc.SubmitAsync(Forced("forced-2", "b.txt", "alpha\nbeta\nGAMMA\n"));

        Assert.Contains(_svc.Queue(), l => l.StartsWith($"waiting {Repo} forced-2", StringComparison.Ordinal));
        Assert.StartsWith("cancelled", _svc.Cancel("forced-2"), StringComparison.Ordinal);
        Assert.Equal("cancelled", (await second.WaitAsync(Hang)).Reason);
        _runner.PassDerive.SetResult();
        Assert.Equal(LandOutcome.Landed, (await first.WaitAsync(Hang)).Outcome);
        Assert.Empty(_svc.Queue());
    }

    private LandingService NewService() =>
        new(new LandingOptions(Path.Combine(_dir.Path, "svc")) { Statuses = _statuses }, _mirror, _runner);

    private static string Git(string dir, params string[] args)
    {
        var r = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Stderr}");
        return r.Stdout.Trim();
    }

    private string Clone()
    {
        var path = Path.Combine(_dir.Path, "agent-" + _clones++);
        Git(_dir.Path, "clone", "-q", _remote, path);
        return path;
    }

    private LandSubmission Change(string id, string file, string content)
    {
        var wt = Clone();
        File.WriteAllText(Path.Combine(wt, file), content);
        Git(wt, "add", "-A");
        Git(wt, "commit", "-q", "-m", "change " + id);
        Git(wt, "push", "-q", _svc.DirOf(Repo), $"HEAD:refs/landing/{id}");
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [Unit]);
    }

    private LandSubmission Forced(string id, string file, string content) => Change(id, file, content) with { Checks = [], Incident = true };

    private string RemoteMain() => Git(_remote, "rev-parse", "refs/heads/main");

    private string ServiceMain() => Git(_svc.DirOf(Repo), "rev-parse", "refs/heads/main");

    private string Show(string file) => Git(_remote, "show", "refs/heads/main:" + file);

    /// <summary>A check and a derive command each wait until the test lets them pass.</summary>
    private sealed class GatedRunner : ICheckRunner
    {
        private int _checks;

        public int Checks => _checks;

        public TaskCompletionSource Checking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource PassChecks { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Deriving { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource PassDerive { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
        {
            var derive = check.Command == "derive";
            if (!derive)
                Interlocked.Increment(ref _checks);
            (derive ? Deriving : Checking).TrySetResult();
            await (derive ? PassDerive : PassChecks).Task.WaitAsync(ct);
            return new CheckRun(true, [], "ok", null, TimeSpan.Zero);
        }
    }

    /// <summary>Holds the first push when asked to, and counts how many pushes ran at once.</summary>
    private sealed class GatedMirror(ILandingMirror inner) : ILandingMirror
    {
        private int _now;
        private int _pushes;

        public bool HoldFirstPush { get; set; }

        public int MostAtOnce { get; private set; }

        public TaskCompletionSource Pushing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FinishPush { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string?> FetchAsync(string repoDir, string branch, CancellationToken ct) => inner.FetchAsync(repoDir, branch, ct);

        public async Task<PushResult> PushAsync(string repoDir, string commit, string branch, CancellationToken ct)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _now));
            try
            {
                if (Interlocked.Increment(ref _pushes) == 1 && HoldFirstPush)
                {
                    Pushing.TrySetResult();
                    await FinishPush.Task.WaitAsync(Hang, ct);
                }
                return await inner.PushAsync(repoDir, commit, branch, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _now);
            }
        }
    }

    private sealed class RecordingStatuses : ILandingStatuses
    {
        public List<string> Commits { get; } = [];

        public Task PostAsync(string repo, string commit, IReadOnlyList<LandingCheck> statuses, CancellationToken ct)
        {
            Commits.Add(commit);
            return Task.CompletedTask;
        }
    }
}
