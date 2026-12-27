using System.Net;
using System.Text;
using Chargehand.Contracts;
using Chargehand.Modules.Forge.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public sealed class PoolWaitParseTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static PoolWait Wait(string kind, string key, string repo = "owner/repo") =>
        new(new PoolItem("item-1", "test", repo, "docs", "T", "B", 0, null, DateTimeOffset.UnixEpoch, PoolStatus.Waiting, null, null, null, null),
            new WaitCondition(kind, key), "w1", DateTimeOffset.UnixEpoch);

    private static PrSnapshot Pr(bool merged = false, bool closed = false, IReadOnlyList<CheckStatus>? checks = null) =>
        new("PR_node", 7, "aaaaaaa1", "main", true, merged, closed, "CLEAN", false, checks ?? [], []);

    [Fact]
    public void The_grammar_parses_every_canonical_kind_and_the_two_legacy_spellings()
    {
        Assert.Equal(new WaitSpec(WaitKind.Pr, Number: 7, Repo: "owner/repo", Want: PrWant.Merged), WaitGrammar.Parse("pr", "owner/repo#7 merged"));
        Assert.Equal(new WaitSpec(WaitKind.Pr, Number: 7, Repo: "owner/repo", Want: PrWant.Green), WaitGrammar.Parse("PR", "owner/repo#7 GREEN"));
        Assert.Equal(new WaitSpec(WaitKind.Pr, Number: 7, Want: PrWant.Red), WaitGrammar.Parse("pr", "7 red"));
        Assert.Equal(new WaitSpec(WaitKind.Pr, Number: 7, Want: PrWant.Merged), WaitGrammar.Parse("pr", "7"));
        Assert.Equal(new WaitSpec(WaitKind.Pr, Number: 7, Repo: "owner/repo", Want: PrWant.Merged), WaitGrammar.Parse("merge", "owner/repo#7"));
        Assert.Equal(new WaitSpec(WaitKind.Run, Id: "123"), WaitGrammar.Parse("run", "123 done"));
        Assert.Equal(new WaitSpec(WaitKind.Run, Repo: "owner/repo", Id: "123"), WaitGrammar.Parse("run", "owner/repo#123"));
        Assert.Equal(new WaitSpec(WaitKind.Train, Number: 1401), WaitGrammar.Parse("train", "1401 merged"));
        Assert.Equal(new WaitSpec(WaitKind.Deploy, Id: "abc1234"), WaitGrammar.Parse("deploy", "abc1234 live"));
        Assert.Equal(new WaitSpec(WaitKind.Deploy, Id: "deploy/2026-12-27"), WaitGrammar.Parse("deploy", "deploy/2026-12-27"));
        Assert.Equal(new WaitSpec(WaitKind.Child, Id: "run-9"), WaitGrammar.Parse("child", "run-9 done"));
        Assert.Equal(new WaitSpec(WaitKind.Session, Id: "ses_1"), WaitGrammar.Parse("session", "ses_1"));
        Assert.Equal(new WaitSpec(WaitKind.Http, Url: "https://example.test/health"), WaitGrammar.Parse("http", "https://example.test/health"));
        Assert.Equal(new WaitSpec(WaitKind.Http, Url: "https://example.test/health", Status: 404), WaitGrammar.Parse("http", "https://example.test/health 404"));
        Assert.Equal(new WaitSpec(WaitKind.File, Path: "/tmp/ready", By: 1234), WaitGrammar.Parse("file", "/tmp/ready by:1234"));
        Assert.Equal(new WaitSpec(WaitKind.File, Path: "/tmp/ready"), WaitGrammar.Parse("file", "/tmp/ready"));
        Assert.Equal(WaitGrammar.Parse("pr", "owner/repo#7 merged"), WaitGrammar.Parse(new WaitCondition("pr", "owner/repo#7 merged")));
    }

    [Theory]
    [InlineData("merge", "--repo=x#1")]
    [InlineData("merge", "owner/repo")]
    [InlineData("merge", "owner/repo#1 --web")]
    [InlineData("deploy", "x")]
    [InlineData("deploy", "abc")]
    [InlineData("deploy", "not-a-tag/foo")]
    [InlineData("run", "abc")]
    [InlineData("run", "123 maybe")]
    [InlineData("train", "x")]
    [InlineData("child", "a/b")]
    [InlineData("session", "a b")]
    [InlineData("http", "ftp://x/y")]
    [InlineData("http", "https://x/y 99")]
    [InlineData("pr", "owner/repo#7 yellow")]
    [InlineData("file", "tmp/x")]
    [InlineData("file", "/tmp/../etc")]
    [InlineData("", "x")]
    [InlineData("unknown", "x")]
    public void A_condition_outside_the_grammar_is_null(string kind, string key) =>
        Assert.Null(WaitGrammar.Parse(kind, key));

    [Fact]
    public void A_condition_with_a_null_kind_or_key_is_null() =>
        Assert.Null(WaitGrammar.Parse(new WaitCondition("pr", null!)));

    [Fact]
    public void The_probe_reports_the_canonical_refusal_for_anything_the_grammar_rejects()
    {
        using var probe = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(1));

        Assert.Null(probe.Problem(new WaitCondition("pr", "owner/repo#7 merged")));
        Assert.Equal(WaitGrammar.Invalid, probe.Problem(new WaitCondition("deploy", "x")));
        Assert.Equal(WaitGrammar.Invalid, probe.Problem(new WaitCondition("merge", "owner/repo#7 --web")));
    }

    [Theory]
    [InlineData("merge", "--repo=x#1")]
    [InlineData("merge", "owner/repo")]
    [InlineData("merge", "owner/repo#1 --web")]
    public async Task An_invalid_condition_throws_before_any_host_is_asked(string kind, string key)
    {
        var asked = 0;
        using var probe = new PoolWaitProbe(_ => { asked++; return new FakeIntegrationHost(); }, new FakeRunLog(), TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => probe.OutcomeAsync(Wait(kind, key), None));

        Assert.Contains(WaitGrammar.Invalid, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void A_pull_request_ends_a_wait_when_it_is_merged_closed_or_its_checks_are_watched()
    {
        var open = Pr();
        var merged = Pr(merged: true);
        var closed = Pr(closed: true);
        var passed = Pr(checks: [new("ci", true, CheckOutcome.Passed, 1)]);
        var pending = Pr(checks: [new("ci", true, CheckOutcome.Pending, 1)]);
        var failed = Pr(checks: [new("ci", true, CheckOutcome.Failed, 1)]);

        Assert.Equal("merged", PoolWaitProbe.PrOutcome(merged, PrWant.Merged));
        Assert.Equal("closed without a merge", PoolWaitProbe.PrOutcome(closed, PrWant.Merged));
        Assert.Null(PoolWaitProbe.PrOutcome(open, PrWant.Merged));
        Assert.Equal("merged", PoolWaitProbe.PrOutcome(merged, PrWant.Green));
        Assert.Equal("checks passed", PoolWaitProbe.PrOutcome(passed, PrWant.Green));
        Assert.Null(PoolWaitProbe.PrOutcome(pending, PrWant.Green));
        Assert.Equal("checks failed", PoolWaitProbe.PrOutcome(failed, PrWant.Green));
        Assert.Equal("checks failed", PoolWaitProbe.PrOutcome(Pr(checks: [new("ci", true, CheckOutcome.Other, 1)]), PrWant.Green));
        Assert.Equal("checks failed", PoolWaitProbe.PrOutcome(failed, PrWant.Red));
        Assert.Null(PoolWaitProbe.PrOutcome(passed, PrWant.Red));
        Assert.Equal("merged", PoolWaitProbe.PrOutcome(merged, PrWant.Red));
        Assert.Equal("closed without a merge", PoolWaitProbe.PrOutcome(closed, PrWant.Red));
        Assert.Equal("none", PoolWaitProbe.ChecksOf([]));
        Assert.Equal("pending", PoolWaitProbe.ChecksOf([new("ci", true, CheckOutcome.Pending, 1), new("ci2", true, CheckOutcome.Passed, 2)]));
        Assert.Equal("fail", PoolWaitProbe.ChecksOf([new("ci", true, CheckOutcome.Failed, 1), new("ci2", true, CheckOutcome.Pending, 2)]));
        Assert.Equal("pass", PoolWaitProbe.ChecksOf([new("ci", true, CheckOutcome.Passed, 1)]));
    }

    [Theory]
    [InlineData("in_progress", null, null)]
    [InlineData("queued", "", null)]
    [InlineData("completed", "success", "completed, success")]
    [InlineData("completed", "failure", "completed, failure")]
    [InlineData("completed", "cancelled", "completed, cancelled")]
    [InlineData("completed", null, "completed, no conclusion")]
    [InlineData("completed", "", "completed, no conclusion")]
    public void A_run_ends_a_wait_when_it_completes(string status, string? conclusion, string? expected) =>
        Assert.Equal(expected, PoolWaitProbe.RunOutcome(new WorkflowRunFact(status, conclusion)));

    [Fact]
    public async Task A_pull_request_or_train_wait_reads_the_host_for_the_items_repository()
    {
        var host = new FakeIntegrationHost { Current = Pr(merged: true) };
        RemoteRepository? seen = null;
        using var probe = new PoolWaitProbe(repo => { seen = repo; return host; }, new FakeRunLog(), TimeSpan.FromSeconds(5));

        Assert.Equal("merged", await probe.OutcomeAsync(Wait("pr", "owner/repo#7 merged"), None));
        Assert.Equal(("owner", "repo"), (seen?.Owner, seen?.Name));
        Assert.Contains("get", host.Calls);
        Assert.Equal("merged", await probe.OutcomeAsync(Wait("train", "7 merged"), None));
        Assert.Equal("merged", await probe.OutcomeAsync(Wait("merge", "owner/repo#7"), None));
        host.Current = Pr(closed: true);
        Assert.Equal("closed without a merge", await probe.OutcomeAsync(Wait("pr", "7"), None));
        host.Current = Pr(checks: [new("ci", true, CheckOutcome.Passed, 1)]);
        Assert.Equal("checks passed", await probe.OutcomeAsync(Wait("pr", "7 green"), None));
        Assert.Null(await probe.OutcomeAsync(Wait("pr", "7 red"), None));
    }

    [Fact]
    public async Task A_run_wait_reads_the_workflow_run_and_honors_the_legacy_repository_override()
    {
        var host = new FakeIntegrationHost { NextRun = new WorkflowRunFact("completed", "success") };
        RemoteRepository? seen = null;
        using var probe = new PoolWaitProbe(repo => { seen = repo; return host; }, new FakeRunLog(), TimeSpan.FromSeconds(5));

        Assert.Equal("completed, success", await probe.OutcomeAsync(Wait("run", "123 done"), None));
        Assert.Equal("123", host.LastRunId);
        Assert.Equal(("owner", "repo"), (seen?.Owner, seen?.Name));
        host.NextRun = new WorkflowRunFact("completed", "failure");
        Assert.Equal("completed, failure", await probe.OutcomeAsync(Wait("run", "owner/other#456"), None));
        Assert.Equal("456", host.LastRunId);
        Assert.Equal(("owner", "other"), (seen?.Owner, seen?.Name));
        host.NextRun = new WorkflowRunFact("in_progress", null);
        Assert.Null(await probe.OutcomeAsync(Wait("run", "123"), None));
    }

    [Fact]
    public async Task A_deploy_wait_ends_when_the_commit_is_deployed_or_skipped_and_stays_open_otherwise()
    {
        using var dir = new TempDir();
        var repo = Path.Combine(dir.Path, "repo");
        Directory.CreateDirectory(repo);
        Chargehand.TestEnvironment.GitTemplate.Init(repo);
        File.WriteAllText(Path.Combine(repo, "a.txt"), "one\n");
        TestGit.Run(repo, "add", "a.txt");
        TestGit.Run(repo, "commit", "-q", "-m", "one");
        var one = TestGit.Run(repo, "rev-parse", "HEAD").Trim();
        File.WriteAllText(Path.Combine(repo, "b.txt"), "two\n");
        TestGit.Run(repo, "add", "b.txt");
        TestGit.Run(repo, "commit", "-q", "-m", "two");
        var two = TestGit.Run(repo, "rev-parse", "HEAD").Trim();
        TestGit.Run(repo, "checkout", "-q", "-b", "side", one);
        File.WriteAllText(Path.Combine(repo, "c.txt"), "three\n");
        TestGit.Run(repo, "add", "c.txt");
        TestGit.Run(repo, "commit", "-q", "-m", "three");
        var three = TestGit.Run(repo, "rev-parse", "HEAD").Trim();
        TestGit.Run(repo, "tag", "deploy/2026-12-27", two);
        var state = Path.Combine(dir.Path, "state");
        var proc = Path.Combine(dir.Path, "proc");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(proc);
        File.WriteAllText(Path.Combine(state, "deployed"), two + "\n");
        File.WriteAllText(Path.Combine(state, "skipped"), three + "\n");
        var options = new PoolWaitProbeOptions(DeployState: state, DeployRepository: repo, Proc: proc);
        using var probe = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5), options);

        Assert.Equal("deployed", await probe.OutcomeAsync(Wait("deploy", one + " live"), None));
        Assert.Equal("deployed", await probe.OutcomeAsync(Wait("deploy", two + " live"), None));
        Assert.Equal("deployed", await probe.OutcomeAsync(Wait("deploy", "deploy/2026-12-27 live"), None));
        Assert.Equal("skipped", await probe.OutcomeAsync(Wait("deploy", three + " live"), None));
        Assert.Null(await probe.OutcomeAsync(Wait("deploy", "abcd1234 live"), None));

        using var missing = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5),
            new PoolWaitProbeOptions(DeployState: Path.Combine(dir.Path, "no-such-state"), DeployRepository: repo, Proc: proc));
        Assert.Null(await missing.OutcomeAsync(Wait("deploy", one + " live"), None));
    }

    [Fact]
    public async Task A_child_or_session_wait_ends_when_the_run_log_has_the_run_record()
    {
        var log = new FakeRunLog();
        log.TaskRun("child-1", "batch-1", "branch");
        log.Finish("sess-1", ResultStatus.Completed, "ok");
        using var probe = new PoolWaitProbe(_ => null, log, TimeSpan.FromSeconds(5));

        Assert.Equal("done", await probe.OutcomeAsync(Wait("child", "child-1 done"), None));
        Assert.Null(await probe.OutcomeAsync(Wait("child", "child-2"), None));
        Assert.Equal("done", await probe.OutcomeAsync(Wait("session", "sess-1"), None));
        Assert.Null(await probe.OutcomeAsync(Wait("session", "sess-2 done"), None));
    }

    [Fact]
    public async Task An_http_wait_asks_once_and_ends_on_the_status_it_was_given()
    {
        var stub = new HttpStub((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var probe = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5), handler: stub);

        Assert.Equal("status 200", await probe.OutcomeAsync(Wait("http", "https://example.test/health"), None));
        var request = Assert.Single(stub.Seen);
        Assert.Equal("GET", request.Method);
        Assert.Equal("https://example.test/health", request.Url);
        Assert.Null(await probe.OutcomeAsync(Wait("http", "https://example.test/health 204"), None));
    }

    [Fact]
    public async Task An_http_wait_honors_another_expected_status_and_fails_open()
    {
        var expected = new HttpStub((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        using var probe = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5), handler: expected);
        Assert.Equal("status 204", await probe.OutcomeAsync(Wait("http", "https://example.test/health 204"), None));

        var serverError = new HttpStub((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var failing = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5), handler: serverError);
        Assert.Null(await failing.OutcomeAsync(Wait("http", "https://example.test/health 200"), None));

        var down = new HttpStub((_, _) => throw new HttpRequestException("down"));
        using var unreachable = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5), handler: down);
        Assert.Null(await unreachable.OutcomeAsync(Wait("http", "https://example.test/health 200"), None));
    }

    [Fact]
    public async Task A_look_that_runs_out_returns_null_and_a_caller_cancel_propagates()
    {
        using var probe = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromMilliseconds(50), handler: new DelayHandler());

        Assert.Null(await probe.OutcomeAsync(Wait("http", "https://example.test/slow"), None));

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.OutcomeAsync(Wait("http", "https://example.test/slow"), cancel.Token));
    }

    [Fact]
    public async Task A_file_wait_ends_when_the_path_exists_or_its_pid_or_producer_is_gone()
    {
        using var dir = new TempDir();
        var file = dir.Write("ready.txt", "ok");
        var proc = Path.Combine(dir.Path, "proc");
        Directory.CreateDirectory(proc);
        using var probe = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5), new PoolWaitProbeOptions(Proc: proc));

        Assert.Equal("exists", await probe.OutcomeAsync(Wait("file", file), None));

        var missing = Path.Combine(dir.Path, "by-marker");
        var byPid = Wait("file", $"{missing} by:99999");
        Assert.Equal("producer exited", await probe.OutcomeAsync(byPid, None));
        Directory.CreateDirectory(Path.Combine(proc, "99999"));
        Assert.Null(await probe.OutcomeAsync(byPid, None));
        Directory.Delete(Path.Combine(proc, "99999"));
        Assert.Equal("producer exited", await probe.OutcomeAsync(byPid, None));

        var scanned = Path.Combine(dir.Path, "scan-marker");
        var cmdline = Path.Combine(proc, "424242");
        Directory.CreateDirectory(cmdline);
        File.WriteAllBytes(Path.Combine(cmdline, "cmdline"), Encoding.UTF8.GetBytes($"python3\0{scanned}\0"));
        Assert.Null(await probe.OutcomeAsync(Wait("file", scanned), None));
        Directory.Delete(cmdline, recursive: true);
        Assert.Equal("producer exited", await probe.OutcomeAsync(Wait("file", scanned), None));

        var waitingOn = Path.Combine(dir.Path, "wait-on-marker");
        var waiter = Path.Combine(proc, "55555");
        Directory.CreateDirectory(waiter);
        File.WriteAllBytes(Path.Combine(waiter, "cmdline"), Encoding.UTF8.GetBytes($"bash\0wait-on\0{waitingOn}\0"));
        Assert.Null(await probe.OutcomeAsync(Wait("file", waitingOn), None));
        Assert.Null(await probe.OutcomeAsync(Wait("file", waitingOn), None));

        using var noProc = new PoolWaitProbe(_ => null, new FakeRunLog(), TimeSpan.FromSeconds(5),
            new PoolWaitProbeOptions(Proc: Path.Combine(dir.Path, "no-such-proc")));
        Assert.Null(await noProc.OutcomeAsync(Wait("file", Path.Combine(dir.Path, "never-there")), None));
    }

    [Fact]
    public void The_planner_action_becomes_the_advice_and_anything_else_is_none()
    {
        Assert.Equal(new WakeAdvice(true, "warm cache"), WsWakePlanner.Parse("""{"action":"resume","why":"warm cache","resume_usd":0.1}"""));
        Assert.Equal(new WakeAdvice(false, "cold"), WsWakePlanner.Parse("""{"action":"fresh","why":"cold"}"""));
        Assert.Null(WsWakePlanner.Parse("""{"action":"sleep"}"""));
        Assert.Null(WsWakePlanner.Parse("{}"));
    }

    private sealed class HttpStub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(string Method, string? Url)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method.Method, request.RequestUri?.ToString()));
            return answer(request, ct);
        }
    }

    private sealed class DelayHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
