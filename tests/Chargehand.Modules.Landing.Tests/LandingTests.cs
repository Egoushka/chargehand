using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

public sealed class LandingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _repo;

    public LandingTests()
    {
        _repo = Path.Combine(_dir.Path, "repo");
        Directory.CreateDirectory(_repo);
        Git(_repo, "init", "-q", "-b", "main");
        _dir.Write("repo/a.txt", "one\ntwo\nthree\n");
        _dir.Write("repo/b.txt", "alpha\n");
        _dir.Write("repo/.gitignore", "ignored.log\n");
        Git(_repo, "add", "-A");
        Commit(_repo, "base");
    }

    public void Dispose() => _dir.Dispose();

    private static void Git(string dir, params string[] args)
    {
        var r = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(r.ExitCode == 0, $"git {string.Join(' ', args)}: {r.Stderr}");
    }

    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "t",
        ["GIT_AUTHOR_EMAIL"] = "t@example.invalid",
        ["GIT_COMMITTER_NAME"] = "t",
        ["GIT_COMMITTER_EMAIL"] = "t@example.invalid",
    };

    private static void Commit(string dir, string message) => Git(dir, "commit", "-q", "-m", message);

    private static string Head(string dir) =>
        GitRunner.RunAsync(dir, ["rev-parse", "HEAD"], CancellationToken.None).GetAwaiter().GetResult().Stdout.Trim();

    /// <summary>A commit on top of <paramref name="from"/> that rewrites one file, built without touching the main worktree.</summary>
    private string CommitOn(string from, string file, string content)
    {
        var wt = Path.Combine(_dir.Path, "wt-" + Guid.NewGuid().ToString("N")[..6]);
        Git(_repo, "worktree", "add", "-q", "--detach", wt, from);
        File.WriteAllText(Path.Combine(wt, file), content);
        Git(wt, "add", "-A");
        Commit(wt, "change " + file);
        return Head(wt);
    }

    [Fact]
    public async Task Land_snapshots_an_uncommitted_tree()
    {
        var baseCommit = Head(_repo);
        _dir.Write("repo/a.txt", "one\nTWO\nthree\n");
        _dir.Write("repo/new.txt", "untracked\n");
        _dir.Write("repo/ignored.log", "noise\n");
        var indexBefore = File.ReadAllBytes(Path.Combine(_repo, ".git", "index"));

        var snap = await new GitSnapshotter(Identity).SnapshotAsync(_repo, baseCommit, "run-1", 1, CancellationToken.None);

        Assert.Equal("refs/snapshots/run-1/1", snap.Ref);
        var files = (await GitRunner.RunAsync(_repo, ["ls-tree", "-r", "--name-only", snap.Commit], CancellationToken.None)).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("new.txt", files);
        Assert.DoesNotContain("ignored.log", files);
        var a = (await GitRunner.RunAsync(_repo, ["show", snap.Commit + ":a.txt"], CancellationToken.None)).Stdout;
        Assert.Equal("one\nTWO\nthree\n", a);
        Assert.Equal(baseCommit, (await GitRunner.RunAsync(_repo, ["rev-parse", snap.Commit + "^"], CancellationToken.None)).Stdout.Trim());
        Assert.Equal(snap.Commit, (await GitRunner.RunAsync(_repo, ["rev-parse", snap.Ref], CancellationToken.None)).Stdout.Trim());
        // The agent's own index and HEAD are untouched.
        Assert.Equal(baseCommit, Head(_repo));
        Assert.Equal(indexBefore, File.ReadAllBytes(Path.Combine(_repo, ".git", "index")));
    }

    [Fact]
    public async Task Disjoint_file_conflict_is_found_by_merge_tree()
    {
        // Both sides edit the same line of a.txt: a three-way merge finds it, a file-set comparison of two named lists would too, but only merge-tree knows when two edits of one file do not collide.
        var baseCommit = Head(_repo);
        var main = CommitOn(baseCommit, "a.txt", "one\nMAIN\nthree\n");
        var mine = CommitOn(baseCommit, "a.txt", "one\nMINE\nthree\n");

        var result = await MergePredictor.PredictAsync(_repo, mine, main, CancellationToken.None);

        Assert.False(result.Clean);
        Assert.Equal(["a.txt"], result.Files);
    }

    [Fact]
    public async Task Clean_merge_of_disjoint_edits_predicts_clean()
    {
        var baseCommit = Head(_repo);
        var main = CommitOn(baseCommit, "a.txt", "one\nMAIN\nthree\n");
        var mine = CommitOn(baseCommit, "b.txt", "beta\n");

        var result = await MergePredictor.PredictAsync(_repo, mine, main, CancellationToken.None);

        Assert.True(result.Clean);
        Assert.Empty(result.Files);
    }

    [Fact]
    public async Task Conflict_with_a_conflict_on_main_returns_conflict_and_is_not_queued()
    {
        var baseCommit = Head(_repo);
        var main = CommitOn(baseCommit, "a.txt", "one\nMAIN\nthree\n");
        var mine = CommitOn(baseCommit, "a.txt", "one\nMINE\nthree\n");
        var queue = new LandingQueue(_ => _repo);

        var verdict = await queue.SubmitAsync("o/r", "L1", mine, main, isRevert: false, CancellationToken.None);

        Assert.Equal(LandingOutcome.Conflict, verdict.Outcome);
        Assert.Equal(["a.txt"], verdict.Files);
        Assert.Empty(queue.Pending("o/r"));
    }

    [Fact]
    public async Task Conflict_with_a_queued_landing_queues_behind_it()
    {
        var baseCommit = Head(_repo);
        var first = CommitOn(baseCommit, "a.txt", "one\nFIRST\nthree\n");
        var second = CommitOn(baseCommit, "a.txt", "one\nSECOND\nthree\n");
        var queue = new LandingQueue(_ => _repo);

        var v1 = await queue.SubmitAsync("o/r", "L1", first, baseCommit, false, CancellationToken.None);
        var v2 = await queue.SubmitAsync("o/r", "L2", second, baseCommit, false, CancellationToken.None);

        Assert.Equal(LandingOutcome.Queued, v1.Outcome);
        Assert.Empty(v1.BehindConflicting);
        Assert.Equal(LandingOutcome.Queued, v2.Outcome);
        Assert.Equal(2, v2.Position);
        Assert.Equal(["L1"], v2.BehindConflicting);
    }

    [Fact]
    public async Task One_merge_at_a_time_per_repository()
    {
        var baseCommit = Head(_repo);
        var queue = new LandingQueue(_ => _repo);
        await queue.SubmitAsync("o/r", "L1", CommitOn(baseCommit, "a.txt", "one\nX\nthree\n"), baseCommit, false, CancellationToken.None);
        await queue.SubmitAsync("o/r", "L2", CommitOn(baseCommit, "b.txt", "beta\n"), baseCommit, false, CancellationToken.None);
        await queue.SubmitAsync("o/q", "L3", CommitOn(baseCommit, "b.txt", "gamma\n"), baseCommit, false, CancellationToken.None);

        Assert.Equal("L1", queue.BeginNext("o/r")?.Id);
        Assert.Null(queue.BeginNext("o/r"));
        Assert.Equal("L3", queue.BeginNext("o/q")?.Id);

        queue.Complete("o/r", "L1");
        Assert.Equal("L2", queue.BeginNext("o/r")?.Id);
    }

    [Fact]
    public async Task A_revert_jumps_the_queue()
    {
        var baseCommit = Head(_repo);
        var queue = new LandingQueue(_ => _repo);
        await queue.SubmitAsync("o/r", "L1", CommitOn(baseCommit, "a.txt", "one\nX\nthree\n"), baseCommit, false, CancellationToken.None);
        await queue.SubmitAsync("o/r", "R1", CommitOn(baseCommit, "b.txt", "beta\n"), baseCommit, true, CancellationToken.None);

        Assert.Equal("R1", queue.BeginNext("o/r")?.Id);
    }

    [Fact]
    public void Request_without_a_run_or_with_a_bad_risk_is_refused()
    {
        var ok = new LandingRequest("o/r", "/w", "abc", new LandingSpec(Issue: 5), [new LandingCheck("t", "dotnet test")], ["src/**"], "low", "run-1");
        Assert.Empty(ok.Validate());
        Assert.NotEmpty((ok with { Run = "" }).Validate());
        Assert.NotEmpty((ok with { Risk = "extreme" }).Validate());
        Assert.NotEmpty((ok with { Repo = "not-a-slug" }).Validate());
        Assert.NotEmpty((ok with { Spec = new LandingSpec() }).Validate());
    }
}
