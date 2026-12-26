using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.TestEnvironment;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>Waiting changes are checked while the one in front still is, and an early result only ever counts for the main it was made on. A check here is
/// named by the change files its checkout holds ("c1 c2"), and it runs until the test ends it.</summary>
public sealed partial class CheckAheadTests : IDisposable
{
    private const string Repo = "owner/app";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);
    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "agent",
        ["GIT_AUTHOR_EMAIL"] = "agent@example.invalid",
        ["GIT_COMMITTER_NAME"] = "agent",
        ["GIT_COMMITTER_EMAIL"] = "agent@example.invalid",
    };

    private readonly TempDir _dir = new();
    private readonly HeldRunner _runner = new();
    private readonly string _remote;
    private readonly string _work;

    public CheckAheadTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        _work = Path.Combine(_dir.Path, "work");
        GitTemplate.Copy("check-ahead", _dir.Path, root =>
        {
            var remote = GitTemplate.Init(Path.Combine(root, "remote.git"), bare: true);
            var work = Path.Combine(root, "work");
            Git(root, "clone", "-q", remote, work);
            Git(work, "commit", "-q", "--allow-empty", "-m", "base");
            return Git(work, "push", "-q", "origin", "HEAD:refs/heads/main");
        });
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Waiting_changes_are_checked_at_the_same_time_and_land_in_order_with_one_run_each()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"), Change(service, "c3"));

        // all three run before any of them ends
        await _runner.StartedAsync("c1");
        await _runner.StartedAsync("c1 c2");
        await _runner.StartedAsync("c1 c2 c3");
        _runner.End("c1 c2 c3", passes: true);
        _runner.End("c1 c2", passes: true);
        Assert.All(landings, l => Assert.False(l.IsCompleted));     // nothing lands before the one in front
        _runner.End("c1", passes: true);
        var results = await Task.WhenAll(landings).WaitAsync(Soon);

        Assert.All(results, r => Assert.Equal(LandOutcome.Landed, r.Outcome));
        Assert.Equal(["c1", "c1 c2", "c1 c2 c3"], _runner.Names.Order(StringComparer.Ordinal));
        Assert.Equal(results[2].Commit, Git(_remote, "rev-parse", "refs/heads/main"));
        Assert.Equal([results[0].Commit!, results[1].Commit!, results[2].Commit!],
            Git(_remote, "log", "--reverse", "--format=%H", "-3", "refs/heads/main").Split('\n'));
    }

    [Fact]
    public async Task When_the_change_in_front_is_red_the_next_one_is_checked_again_on_the_real_main()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1 c2");
        _runner.End("c1 c2", passes: true);

        _runner.End("c1", passes: false);
        _runner.End("", passes: true);      // the same check on main, to tell whose failure it is
        Assert.Equal((LandOutcome.Rejected, "red"), Short(await landings[0].WaitAsync(Soon)));
        await _runner.StartedAsync("c2");
        _runner.End("c2", passes: true);

        Assert.Equal(LandOutcome.Landed, (await landings[1].WaitAsync(Soon)).Outcome);
        Assert.Equal("c2.txt", Git(_remote, "ls-tree", "--name-only", "refs/heads/main"));
    }

    [Fact]
    public async Task A_change_stacked_on_a_red_one_is_not_landed_by_its_early_result()
    {
        var service = await ServiceAsync();
        var first = Change(service, "c1");
        var stacked = Change(service, "c2", onto: first.Head);      // the same tree with or without the first one landed
        var landings = Submit(service, first, stacked);
        await _runner.StartedAsync("c1 c2");
        _runner.End("c1 c2", passes: true);     // passes for the difference from c1, which leaves c1's own tests out

        _runner.End("c1", passes: false);
        _runner.End("", passes: true);
        Assert.Equal(LandOutcome.Rejected, (await landings[0].WaitAsync(Soon)).Outcome);
        await _runner.StartedAsync("c1 c2", times: 2);
        var again = _runner.BaseOf("c1 c2");
        _runner.End("c1 c2", passes: false);
        _runner.End("", passes: true);

        Assert.Equal(LandOutcome.Rejected, (await landings[1].WaitAsync(Soon)).Outcome);
        Assert.Equal(Git(_remote, "rev-parse", "refs/heads/main"), again);
    }

    [Fact]
    public async Task A_change_behind_one_that_failed_early_is_predicted_without_it()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"), Change(service, "c3"));
        await _runner.StartedAsync("c1 c2 c3");

        _runner.End("c1 c2", passes: false);
        await _runner.StartedAsync("c1 c3");
        await _runner.CancelledAsync("c1 c2 c3");
        _runner.End("c1 c3", passes: true);
        _runner.End("c1", passes: true);
        Assert.Equal(LandOutcome.Landed, (await landings[0].WaitAsync(Soon)).Outcome);
        _runner.End("c1", passes: true);    // main holds c1 now: the same check there, to tell whose failure c2's is

        Assert.Equal((LandOutcome.Rejected, "red"), Short(await landings[1].WaitAsync(Soon)));
        Assert.Equal(LandOutcome.Landed, (await landings[2].WaitAsync(Soon)).Outcome);
        Assert.Single(_runner.Names, "c1 c3");
    }

    /// <summary>2026-12-24: a change was checked ahead on a box that could not compile it, main did not compile either, and it landed with its only check excluded.</summary>
    [Fact]
    public async Task An_early_check_without_a_result_holds_the_change_and_is_not_kept_as_its_verdict()
    {
        var service = await ServiceAsync();
        var second = Change(service, "c2");
        var landings = Submit(service, Change(service, "c1"), second);
        await _runner.StartedAsync("c1 c2");
        _runner.EndWithoutResult("c1 c2");

        _runner.End("c1", passes: true);
        var first = await landings[0].WaitAsync(Soon);
        _runner.EndWithoutResult("c1");     // main does not compile either
        var held = await landings[1].WaitAsync(Soon);

        Assert.Equal((LandOutcome.Held, "could-not-test"), Short(held));
        Assert.Empty(held.Excluded);
        Assert.Contains("linker not found", held.Detail);
        Assert.Equal(first.Commit, Git(_remote, "rev-parse", "refs/heads/main"));
        Assert.Single(_runner.Names, "c1 c2");      // the early run is what was judged
        Assert.Contains(service.Ledger.Rows("stage", "c2"), row => row["what"].Contains("checked-ahead"));

        // Once the box is repaired the same change is tested for real.
        Git(service.DirOf(Repo), "update-ref", "refs/landing/c2", second.Head);
        _runner.End("c1 c2", passes: true);
        Assert.Equal(LandOutcome.Landed, (await service.SubmitAsync(second).WaitAsync(Soon)).Outcome);
        Assert.Equal(2, _runner.Names.Count(n => n == "c1 c2"));
    }

    /// <summary>A change that could not be tested does not land, so the ones behind it are predicted without it, like behind a red one.</summary>
    [Fact]
    public async Task A_change_behind_one_whose_early_check_had_no_result_is_predicted_without_it()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"), Change(service, "c3"));
        await _runner.StartedAsync("c1 c2 c3");

        _runner.EndWithoutResult("c1 c2");
        await _runner.StartedAsync("c1 c3");
        await _runner.CancelledAsync("c1 c2 c3");
        _runner.End("c1 c3", passes: true);
        _runner.End("c1", passes: true);
        Assert.Equal(LandOutcome.Landed, (await landings[0].WaitAsync(Soon)).Outcome);
        _runner.EndWithoutResult("c1");

        Assert.Equal((LandOutcome.Held, "could-not-test"), Short(await landings[1].WaitAsync(Soon)));
        Assert.Equal(LandOutcome.Landed, (await landings[2].WaitAsync(Soon)).Outcome);
        Assert.Single(_runner.Names, "c1 c3");      // its early result still counts: main is what it was predicted to be
    }

    [Fact]
    public async Task Cancelling_a_waiting_change_ends_its_early_check()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1 c2");

        service.Cancel("c2");

        await _runner.CancelledAsync("c1 c2");
        Assert.Equal((LandOutcome.Rejected, "cancelled"), Short(await landings[1].WaitAsync(Soon)));
        _runner.End("c1", passes: true);
        Assert.Equal(LandOutcome.Landed, (await landings[0].WaitAsync(Soon)).Outcome);
    }

    [Fact]
    public async Task Cancelling_a_change_at_its_turn_ends_the_early_check_it_waits_for()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1 c2");
        _runner.End("c1", passes: true);
        await landings[0].WaitAsync(Soon);

        service.Cancel("c2");

        Assert.Equal((LandOutcome.Rejected, "cancelled"), Short(await landings[1].WaitAsync(Soon)));
        await _runner.CancelledAsync("c1 c2");
    }

    [Fact]
    public async Task Cancelling_a_waiting_change_ends_the_derive_command_run_ahead_for_it()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2") with { Derive = [new("map", "make map")] });
        await _runner.StartedAsync("c1 c2");

        service.Cancel("c2");

        await _runner.CancelledAsync("c1 c2");
        _runner.End("c1", passes: true);
        Assert.Equal(LandOutcome.Landed, (await landings[0].WaitAsync(Soon)).Outcome);
    }

    [Theory]
    [InlineData("index.lock")]
    [InlineData("index.lock", "locked")]    // killed inside `worktree add`: git keeps its entry locked until the files are out
    public async Task A_checkout_left_locked_by_a_killed_git_is_made_again_not_checked_as_it_is(params string[] left)
    {
        var service = await ServiceAsync(ahead: 0);    // every check then runs in the one checkout the lock is in
        _runner.End("c1", passes: true);
        Assert.Equal(LandOutcome.Landed, (await service.SubmitAsync(Change(service, "c1")).WaitAsync(Soon)).Outcome);
        foreach (var file in left)
            File.WriteAllText(Path.Combine(service.DirOf(Repo), "worktrees", "merged", file), "");

        _runner.End("c1 c2", passes: true);
        Assert.Equal(LandOutcome.Landed, (await service.SubmitAsync(Change(service, "c2")).WaitAsync(Soon)).Outcome);
        Assert.Equal(["c1", "c1 c2"], _runner.Names);
    }

    [Fact]
    public async Task A_service_stop_ends_every_early_check()
    {
        var service = await ServiceAsync();
        _ = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1 c2");

        await service.StopAsync().WaitAsync(Soon);

        Assert.True(_runner.Cancelled("c1"));
        Assert.True(_runner.Cancelled("c1 c2"));
    }

    [Fact]
    public async Task Without_the_setting_only_the_change_in_front_is_checked()
    {
        var service = await ServiceAsync(ahead: 0);
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1");
        Assert.Equal(["c1"], _runner.Names);
        _runner.End("c1", passes: true);
        _runner.End("c1 c2", passes: true);

        Assert.All(await Task.WhenAll(landings).WaitAsync(Soon), r => Assert.Equal(LandOutcome.Landed, r.Outcome));
    }

    [Fact]
    public async Task A_check_run_ahead_is_marked_until_its_change_is_at_the_front()
    {
        var service = await ServiceAsync();
        var landings = Submit(service, Change(service, "c1"), Change(service, "c2"));
        await _runner.StartedAsync("c1");
        await _runner.StartedAsync("c1 c2");
        var mark = _runner.MarkOf("c1 c2");
        Assert.Null(_runner.MarkOf("c1"));
        Assert.True(File.Exists(mark));

        _runner.End("c1", passes: true);
        Assert.Equal(LandOutcome.Landed, (await landings[0].WaitAsync(Soon)).Outcome);
        // the check of the second change still runs, or still waits for a lease: it is now the one in front
        await UntilAsync(() => !File.Exists(mark));
        Assert.False(landings[1].IsCompleted);
        _runner.End("c1 c2", passes: true);
        Assert.Equal(LandOutcome.Landed, (await landings[1].WaitAsync(Soon)).Outcome);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        using var stop = new CancellationTokenSource(Soon);
        using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        while (!done())
            await tick.WaitForNextTickAsync(stop.Token);
    }

    private static (LandOutcome, string) Short(LandResult r) => (r.Outcome, r.Reason);

    private static Task<LandResult>[] Submit(LandingService service, params LandSubmission[] changes) => [.. changes.Select(c => service.SubmitAsync(c))];

    private async Task<LandingService> ServiceAsync(int ahead = 3)
    {
        var options = new LandingOptions(Path.Combine(_dir.Path, "svc")) { MirrorRetryDelays = [], CheckAhead = ahead };
        var service = new LandingService(options, new GitMirror(), _runner);
        await service.InitRepoAsync(Repo, _remote);
        return service;
    }

    /// <summary>A change that adds one file, from main or on top of another change.</summary>
    private LandSubmission Change(LandingService service, string name, string onto = "origin/main")
    {
        Git(_work, "checkout", "-q", "--detach", onto);
        File.WriteAllText(Path.Combine(_work, name + ".txt"), name);
        Git(_work, "add", "-A");
        Git(_work, "commit", "-q", "-m", name);
        Git(_work, "push", "-q", service.DirOf(Repo), $"HEAD:refs/landing/{name}");
        return new LandSubmission(Repo, name, Git(_work, "rev-parse", "HEAD"), [new("unit", "run")]);
    }

    private static string Git(string dir, params string[] args)
    {
        var run = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(run.ExitCode == 0, $"git {string.Join(' ', args)}: {run.Stderr}");
        return run.Stdout.Trim();
    }

    /// <summary>Every check waits for <see cref="End"/> with its name; an end given before the start is kept for it.</summary>
    private sealed class HeldRunner : ICheckRunner
    {
        private readonly object _lock = new();
        private readonly List<(string Name, string Base)> _started = [];
        private readonly List<string> _cancelled = [];
        private readonly Dictionary<string, string> _marks = [];
        private readonly Dictionary<string, Queue<TaskCompletionSource<CheckRun>>> _running = [];
        private readonly Dictionary<string, Queue<CheckRun>> _ends = [];
        private TaskCompletionSource _moved = NewSignal();

        public IReadOnlyList<string> Names
        {
            get
            {
                lock (_lock)
                    return [.. _started.Select(s => s.Name)];
            }
        }

        public string BaseOf(string name)
        {
            lock (_lock)
                return _started.Last(s => s.Name == name).Base;
        }

        public string? MarkOf(string name)
        {
            lock (_lock)
                return _marks.GetValueOrDefault(name);
        }

        public bool Cancelled(string name)
        {
            lock (_lock)
                return _cancelled.Contains(name);
        }

        public Task StartedAsync(string name, int times = 1) => UntilAsync(() => _started.Count(s => s.Name == name) >= times, $"'{name}' did not start {times} time(s)");

        public Task CancelledAsync(string name) => UntilAsync(() => _cancelled.Contains(name), $"'{name}' was not cancelled");

        public void End(string name, bool passes) => End(name, new CheckRun(passes, passes ? [] : ["Suite.Case"], passes ? "ok" : "red", null, TimeSpan.Zero));

        /// <summary>The check fails without naming a test, as a build that does not compile.</summary>
        public void EndWithoutResult(string name) => End(name, new CheckRun(false, [], "error: linker not found", null, TimeSpan.Zero));

        private void End(string name, CheckRun result)
        {
            lock (_lock)
            {
                if (_running.TryGetValue(name, out var waiting) && waiting.TryDequeue(out var run))
                    run.TrySetResult(result);
                else
                    Of(_ends, name).Enqueue(result);
            }
        }

        public async Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
        {
            var name = string.Join(' ', Directory.GetFiles(dir, "c*.txt").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal));
            var run = new TaskCompletionSource<CheckRun>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (Of(_ends, name).TryDequeue(out var known))
                    run.SetResult(known);
                else
                    Of(_running, name).Enqueue(run);
                _started.Add((name, env["LAND_BASE"]));
                if (env.TryGetValue("LAND_AHEAD", out var mark))
                    _marks[name] = mark;
                Moved();
            }
            try
            {
                return await run.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                lock (_lock)
                {
                    _cancelled.Add(name);
                    Moved();
                }
                throw;
            }
        }

        private async Task UntilAsync(Func<bool> holds, string otherwise)
        {
            for (; ; )
            {
                Task moved;
                lock (_lock)
                {
                    if (holds())
                        return;
                    moved = _moved.Task;
                }
                try
                {
                    await moved.WaitAsync(Soon);
                }
                catch (TimeoutException)
                {
                    Assert.Fail($"{otherwise}; started: {string.Join(" | ", Names)}");
                }
            }
        }

        private void Moved()
        {
            _moved.SetResult();
            _moved = NewSignal();
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static Queue<T> Of<T>(Dictionary<string, Queue<T>> all, string name) => all.TryGetValue(name, out var q) ? q : all[name] = new Queue<T>();
    }
}
