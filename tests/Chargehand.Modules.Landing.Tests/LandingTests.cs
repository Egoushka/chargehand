using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.TestEnvironment;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

public sealed class LandingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _repo;

    public LandingTests()
    {
        _repo = Path.Combine(_dir.Path, "repo");
        GitTemplate.Copy("landing-three-files", _repo, root =>
        {
            GitTemplate.Init(root);
            File.WriteAllText(Path.Combine(root, "a.txt"), "one\ntwo\nthree\n");
            File.WriteAllText(Path.Combine(root, "b.txt"), "alpha\n");
            File.WriteAllText(Path.Combine(root, ".gitignore"), "ignored.log\n");
            Git(root, "add", "-A");
            Commit(root, "base");
            return true;
        });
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
