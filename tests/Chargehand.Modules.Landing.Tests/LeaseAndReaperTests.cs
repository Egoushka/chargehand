using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.TestEnvironment;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

public sealed class LeaseTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeClock _clock = new();
    private static readonly LeaseHolder A = new("s-a", "host-1", "run-a");
    private static readonly LeaseHolder B = new("s-b", "host-2", "run-b");
    private static readonly LeaseResource Wt = new("worktree", "/w/one", "host-1");

    public void Dispose()
    {
        _store?.Dispose();
        _dir.Dispose();
    }

    private LeaseStore? _store;

    private LeaseStore Store() => _store ??= LeaseStore.Open(Path.Combine(_dir.Path, "leases.db"), _clock);

    [Fact]
    public void Second_holder_is_refused_while_the_lease_is_live_and_gets_it_after_expiry()
    {
        var store = Store();
        Assert.True(store.Acquire(Wt, A, TimeSpan.FromMinutes(15)).Held);
        Assert.False(store.Acquire(Wt, B, TimeSpan.FromMinutes(15)).Held);
        _clock.Advance(TimeSpan.FromMinutes(16));
        Assert.True(store.Acquire(Wt, B, TimeSpan.FromMinutes(15)).Held);
        Assert.Equal("s-b", store.List().Single().Holder.Session);
    }

    [Fact]
    public void Heartbeat_extends_expiry_and_only_for_the_holder()
    {
        var store = Store();
        store.Acquire(Wt, A, TimeSpan.FromMinutes(15));
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(store.Heartbeat(Wt, A, TimeSpan.FromMinutes(15)));
        Assert.False(store.Heartbeat(Wt, B, TimeSpan.FromMinutes(15)));
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(store.IsExpired(Wt));
        _clock.Advance(TimeSpan.FromMinutes(6));
        Assert.True(store.IsExpired(Wt));
    }

    [Fact]
    public void Leases_survive_reopening_the_store()
    {
        Store().Acquire(Wt, A, TimeSpan.FromMinutes(15));
        _store!.Dispose();
        _store = null;
        Assert.Single(Store().List());
    }

    [Fact]
    public void Release_is_for_the_holder_only()
    {
        var store = Store();
        store.Acquire(Wt, A, TimeSpan.FromMinutes(15));
        Assert.False(store.Release(Wt, B));
        Assert.True(store.Release(Wt, A));
        Assert.Empty(store.List());
    }
}

public sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public sealed class ReaperTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _repo;
    private readonly string _wt;
    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "t",
        ["GIT_AUTHOR_EMAIL"] = "t@example.invalid",
        ["GIT_COMMITTER_NAME"] = "t",
        ["GIT_COMMITTER_EMAIL"] = "t@example.invalid",
    };

    public ReaperTests()
    {
        _repo = Path.Combine(_dir.Path, "repo");
        _wt = Path.Combine(_dir.Path, "wt");
        GitTemplate.Copy("reaper-worktree", _dir.Path, root =>
        {
            var repo = GitTemplate.Init(Path.Combine(root, "repo"));
            File.WriteAllText(Path.Combine(repo, "a.txt"), "one\n");
            Git(repo, "add", "-A");
            Git(repo, "commit", "-q", "-m", "base");
            Git(repo, "worktree", "add", "-q", "-b", "work", Path.Combine(root, "wt"));
            return true;
        });
    }

    public void Dispose() => _dir.Dispose();

    private static void Git(string dir, params string[] args)
    {
        var r = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Stderr}");
    }

    private WorktreeCandidate Candidate() => new(_wt, _repo, "run-r", Head());

    private string Head() => GitRunner.RunAsync(_wt, ["rev-parse", "HEAD"], CancellationToken.None).GetAwaiter().GetResult().Stdout.Trim();

    [Fact]
    public async Task Reaper_snapshots_verifies_and_then_removes_a_dirty_worktree()
    {
        File.WriteAllText(Path.Combine(_wt, "a.txt"), "edited\n");
        File.WriteAllText(Path.Combine(_wt, "new.txt"), "untracked\n");

        var result = await new WorktreeReaper(new GitSnapshotter(Identity)).ReapAsync(Candidate(), CancellationToken.None);

        Assert.Equal(ReapOutcome.Removed, result.Outcome);
        Assert.False(Directory.Exists(_wt));
        var shown = await GitRunner.RunAsync(_repo, ["show", result.SnapshotRef + ":new.txt"], CancellationToken.None);
        Assert.Equal("untracked\n", shown.Stdout);
        var edited = await GitRunner.RunAsync(_repo, ["show", result.SnapshotRef + ":a.txt"], CancellationToken.None);
        Assert.Equal("edited\n", edited.Stdout);
    }

    [Fact]
    public async Task Reaper_never_removes_an_unsnapshotted_worktree()
    {
        File.WriteAllText(Path.Combine(_wt, "precious.txt"), "only here\n");

        var result = await new WorktreeReaper(new ThrowingSnapshotter()).ReapAsync(Candidate(), CancellationToken.None);

        Assert.Equal(ReapOutcome.Kept, result.Outcome);
        Assert.True(File.Exists(Path.Combine(_wt, "precious.txt")));
    }

    [Fact]
    public async Task Reaper_keeps_a_worktree_that_changed_after_the_snapshot()
    {
        File.WriteAllText(Path.Combine(_wt, "a.txt"), "edited\n");
        var reaper = new WorktreeReaper(new GitSnapshotter(Identity), afterSnapshot: () => File.WriteAllText(Path.Combine(_wt, "late.txt"), "written after\n"));

        var result = await reaper.ReapAsync(Candidate(), CancellationToken.None);

        Assert.Equal(ReapOutcome.Kept, result.Outcome);
        Assert.True(File.Exists(Path.Combine(_wt, "late.txt")));
    }

    private sealed class ThrowingSnapshotter : ISnapshotter
    {
        public Task<Snapshot> SnapshotAsync(string worktree, string baseCommit, string run, int seq, CancellationToken ct) =>
            throw new InvalidOperationException("disk full");
    }
}
