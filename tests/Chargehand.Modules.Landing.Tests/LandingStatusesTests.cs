using System.Text.Json;
using Chargehand.Kernel;
using Chargehand.Modules.Landing.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A repository whose main on GitHub only takes commits that carry passing statuses. The bare remote's hook stands for that rule, and a status is only
/// taken for a commit the remote already has.</summary>
public sealed class LandingStatusesTests : IDisposable
{
    private const string Repo = "owner/app";
    private static readonly LandingCheck FastTier = new("fast-tier", "checks passed in the landing service");
    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "agent",
        ["GIT_AUTHOR_EMAIL"] = "agent@example.invalid",
        ["GIT_COMMITTER_NAME"] = "agent",
        ["GIT_COMMITTER_EMAIL"] = "agent@example.invalid",
    };

    private readonly TempDir _dir = new();
    private readonly string _remote;
    private readonly RemoteStatuses _statuses;
    private int _clones;

    public LandingStatusesTests()
    {
        _remote = Path.Combine(_dir.Path, "remote.git");
        Git(_dir.Path, "init", "-q", "--bare", "-b", "main", _remote);
        var seed = Clone();
        File.WriteAllText(Path.Combine(seed, "a.txt"), "one\n");
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "base");
        Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
        var hook = Path.Combine(_remote, "hooks", "update");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\n[ \"$1\" != refs/heads/main ] || [ -f \"$GIT_DIR/statuses/$3\" ] || { echo 'GH013: Required status check is expected' >&2; exit 1; }\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _statuses = new RemoteStatuses(_remote);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task A_change_with_passing_checks_lands_through_the_rule_and_leaves_no_side_branch()
    {
        var (service, change) = await ReadyAsync(passes: true, _statuses);

        var result = await service.SubmitAsync(change with { Statuses = [FastTier] });

        Assert.Equal((LandOutcome.Landed, "pushed"), (result.Outcome, result.Mirror));
        Assert.Equal(result.Commit, Git(_remote, "rev-parse", "refs/heads/main"));
        Assert.Equal([$"{Repo} {result.Commit} fast-tier"], _statuses.Posted);
        Assert.Equal("refs/heads/main", Branches());
    }

    [Fact]
    public async Task A_side_branch_left_by_an_earlier_try_does_not_stop_the_landing()
    {
        var (service, change) = await ReadyAsync(passes: true, _statuses);
        var stray = Clone();
        Git(stray, "commit", "-q", "--allow-empty", "-m", "earlier try");
        Git(stray, "push", "-q", "origin", "HEAD:refs/heads/landing/c1");

        var result = await service.SubmitAsync(change with { Statuses = [FastTier] });

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal("refs/heads/main", Branches());
    }

    [Fact]
    public async Task Red_checks_post_nothing_and_push_nothing()
    {
        var before = Git(_remote, "rev-parse", "refs/heads/main");
        var (service, change) = await ReadyAsync(passes: false, _statuses);

        var result = await service.SubmitAsync(change with { Statuses = [FastTier] });

        Assert.NotEqual(LandOutcome.Landed, result.Outcome);
        Assert.Empty(_statuses.Posted);
        Assert.Equal(before, Git(_remote, "rev-parse", "refs/heads/main"));
    }

    [Fact]
    public async Task Without_declared_statuses_the_rule_still_refuses()
    {
        var (service, change) = await ReadyAsync(passes: true, _statuses);

        var result = await service.SubmitAsync(change);

        Assert.Equal((LandOutcome.Held, "mirror-refused"), (result.Outcome, result.Reason));
        Assert.Equal(1, result.TestRuns);   // the check ran: a refused push does not say it did not
        Assert.Empty(_statuses.Posted);
    }

    [Fact]
    public async Task A_landing_put_back_after_a_restart_still_posts_its_statuses()
    {
        var (service, change) = await ReadyAsync(passes: true, _statuses);
        // What the ended server left: the row it wrote for this submission and no verdict.
        new LandingLedger(Path.Combine(_dir.Path, "svc", "ledger.jsonl")).Append("submission", change.Id, change.Repo, LandingRows.Fields(change with { Statuses = [FastTier] }));

        Assert.Equal(1, service.Recover());
        // Asked again without them, so what lands is what the row kept.
        var result = await service.SubmitAsync(change);

        Assert.Equal((LandOutcome.Landed, "pushed"), (result.Outcome, result.Mirror));
        Assert.Equal([$"{Repo} {result.Commit} fast-tier"], _statuses.Posted);
    }

    [Fact]
    public void Everything_a_submission_says_is_read_back_from_its_ledger_row()
    {
        var sent = new LandSubmission(Repo, "id1", new string('a', 40), [new("unit", "run")], Incident: true, IsRevert: true, BoardItemId: "b-1", Derive: [new("gen", "make")])
        {
            Statuses = [FastTier],
        };
        // A property added to the record has to be set above, so its row is tested too (Machinery has its own test: it turns Incident off in the row).
        Assert.All(typeof(LandSubmission).GetProperties().Where(p => p.Name != nameof(LandSubmission.Machinery)), p =>
            Assert.NotEqual(p.PropertyType == typeof(bool) ? false : null, p.GetValue(sent)));

        var ledger = new LandingLedger(Path.Combine(_dir.Path, "ledger.jsonl"));
        ledger.Append("submission", sent.Id, sent.Repo, LandingRows.Fields(sent));

        Assert.Equal(LandingWire.Submit(sent), LandingWire.Submit(LandingRows.Submission(Assert.Single(ledger.Rows("submission")))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_status_that_was_not_posted_holds_the_landing_and_cleans_up(bool hasPoster)
    {
        _statuses.Fail = true;
        var before = Git(_remote, "rev-parse", "refs/heads/main");
        var (service, change) = await ReadyAsync(passes: true, hasPoster ? _statuses : null);

        var result = await service.SubmitAsync(change with { Statuses = [FastTier] });

        Assert.Equal((LandOutcome.Held, "mirror-failed"), (result.Outcome, result.Reason));
        Assert.Equal(before, Git(_remote, "rev-parse", "refs/heads/main"));
        Assert.Equal("refs/heads/main", Branches());
    }

    [Fact]
    public void The_statuses_survive_the_wire()
    {
        var sent = new LandSubmission(Repo, "id1", new string('a', 40), [new("unit", "run")]) { Statuses = [FastTier] };
        using var json = JsonDocument.Parse(LandingWire.Submit(sent));

        Assert.Equal([FastTier], LandingWire.ParseSubmit(json.RootElement, out _)!.Statuses);
    }

    private async Task<(LandingService Service, LandSubmission Change)> ReadyAsync(bool passes, ILandingStatuses? statuses)
    {
        var options = new LandingOptions(Path.Combine(_dir.Path, "svc")) { Statuses = statuses, MirrorRetryDelays = [] };
        var service = new LandingService(options, new GitMirror(), new FixedRunner(passes), new SilentReporter());
        await service.InitRepoAsync(Repo, _remote);
        var work = Clone();
        File.WriteAllText(Path.Combine(work, "b.txt"), "two\n");
        Git(work, "add", "-A");
        Git(work, "commit", "-q", "-m", "change");
        Git(work, "push", "-q", service.DirOf(Repo), "HEAD:refs/landing/c1");
        return (service, new LandSubmission(Repo, "c1", Git(work, "rev-parse", "HEAD"), [new("unit", "run")]));
    }

    private string Branches() => Git(_remote, "for-each-ref", "--format=%(refname)", "refs/heads");

    private string Clone()
    {
        var path = Path.Combine(_dir.Path, "clone-" + _clones++);
        Git(_dir.Path, "clone", "-q", _remote, path);
        return path;
    }

    private static string Git(string dir, params string[] args)
    {
        var run = GitRunner.RunAsync(dir, args, CancellationToken.None, environment: Identity).GetAwaiter().GetResult();
        Assert.True(run.ExitCode == 0, $"git {string.Join(' ', args)}: {run.Stderr}");
        return run.Stdout.Trim();
    }

    private sealed class FixedRunner(bool passes) : ICheckRunner
    {
        public Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct) =>
            Task.FromResult(new CheckRun(passes, passes ? [] : ["Suite.Case"], passes ? "ok" : "red", null, TimeSpan.Zero));
    }

    private sealed class SilentReporter : IBaselineReporter
    {
        public Task FileAsync(string repo, string check, IReadOnlyList<string> failed, string mainCommit, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RemoteStatuses(string remote) : ILandingStatuses
    {
        public List<string> Posted { get; } = [];

        public bool Fail { get; set; }

        public Task PostAsync(string repo, string commit, IReadOnlyList<LandingCheck> statuses, CancellationToken ct)
        {
            if (Fail)
                throw new InvalidOperationException("HTTP 502");
            Git(remote, "cat-file", "-e", commit);
            Directory.CreateDirectory(Path.Combine(remote, "statuses"));
            File.WriteAllText(Path.Combine(remote, "statuses", commit), "");
            Posted.AddRange(statuses.Select(s => $"{repo} {commit} {s.Id}"));
            return Task.CompletedTask;
        }
    }
}
