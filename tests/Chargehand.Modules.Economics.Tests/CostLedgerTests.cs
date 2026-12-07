using Chargehand.Contracts;
using Chargehand.Modules.Economics.Api;
using Chargehand.Modules.Ledger.Api;
using static Chargehand.Modules.Economics.Tests.Fixtures;

namespace Chargehand.Modules.Economics.Tests;

/// <summary>Slice 1 of the modernize-spend spec: every run carries issue, pr, task_class and outcome, or says it is UNKNOWN or not_applicable (A1).</summary>
public class CostLedgerTests
{
    private static readonly CallerInput Issue = new("issue", "issue", "text", "https://github.com/o/r/issues/9");

    private static FakeGitHub Hub() => new() { Pulls = { [1] = (true, false), [2] = (false, true), [4] = (true, false) } };

    private static Task<CostLedgerReport> BuildAsync(RunLogData data, DateTimeOffset? since = null) =>
        CostLedgerBuilder.BuildAsync(data, new ForgePullRequestStates(_ => Hub()), Now, since ?? Now.AddDays(-30), ct: default);

    private static (StartRecord, RunRecord) Edit(string id, decimal usd, int pr = 1, int days = 2) =>
        Run(id, "driven", "o/r", usd, days, [PullRequest(Pull("o/r", pr))], [Issue]);

    private static (StartRecord, RunRecord) Review(string id, decimal usd, int pr = 1) =>
        Run(id, "review", "o/r", usd, 1, inputs: [new CallerInput("pr", "pull-request", "diff", Pull("o/r", pr))]);

    [Fact]
    public async Task A_run_with_every_label_leaves_nothing_unknown_and_an_ask_is_not_applicable()
    {
        var report = await BuildAsync(Log(Edit("a", 4m), Review("r", 1m), Run("q", "default", "o/r", 0.5m, 1)));

        Assert.Empty(report.Unknown);
        var edit = report.Rows.Single(r => r.RunId == "a");
        Assert.Equal(("o/r#9", "o/r#1", "edit", "merged"), (edit.Issue, edit.Pr, edit.TaskClass, edit.Outcome));
        var ask = report.Rows.Single(r => r.RunId == "q");
        Assert.Equal((CostLedgerBuilder.NotApplicable, CostLedgerBuilder.NotApplicable, "ask"), (ask.Issue, ask.Pr, ask.TaskClass));
        Assert.Equal((1, 1), (report.NotApplicable["issue"], report.NotApplicable["pr"]));
    }

    [Fact]
    public async Task An_edit_run_that_names_no_issue_is_unknown_and_the_report_fails()
    {
        var noIssue = Run("a", "driven", "o/r", 4m, 2, [PullRequest(Pull("o/r", 1))]);
        var report = await BuildAsync(Log(noIssue));

        Assert.Equal(1, report.Unknown["issue"]);
        Assert.Equal(CostLedgerBuilder.UnknownValue, report.Rows.Single().Issue);
        Assert.Equal(1, CostLedgerBuilder.ExitCode(report));
        Assert.Equal(0, CostLedgerBuilder.ExitCode(await BuildAsync(Log(Edit("a", 4m)))));
    }

    [Fact]
    public async Task Cost_per_merged_issue_includes_every_review_of_its_pull_request()
    {
        var report = await BuildAsync(Log(Edit("a", 4m), Review("r1", 1m), Review("r2", 2m), Run("b", "driven", "o/r", 9m, 2, [PullRequest(Pull("o/r", 2))], [new CallerInput("issue", "issue", "text", "https://github.com/o/r/issues/10")]), Review("r3", 7m, pr: 2)));

        var issue = Assert.Single(report.Issues);
        Assert.Equal(("o/r#9", 7m), (issue.Issue, issue.Usd));
        Assert.Equal(7m, report.UsdPerMergedIssue);
        Assert.Equal(2m, report.ReviewsPerMergedPr);   // two reviews of the one merged pull request
    }

    [Fact]
    public async Task A_review_of_a_pull_request_no_run_opened_is_not_applicable_for_the_issue()
    {
        var report = await BuildAsync(Log(Review("r", 1m, pr: 1)));

        Assert.Equal(CostLedgerBuilder.NotApplicable, report.Rows.Single().Issue);
        Assert.Empty(report.Unknown);
    }

    [Fact]
    public async Task The_free_first_route_of_each_run_is_counted_and_a_run_with_free_first_off_says_so()
    {
        var (s1, r1) = Review("r1", 1m);
        var (s2, r2) = Review("r2", 1m);
        var (s3, r3) = Review("r3", 1m);
        var failedFree = r1 with { Attempts = [new RunAttempt("free/m", "opencode", true, "failed:rate_limited"), new RunAttempt("p/m", "claude_code", false, "completed")], FreeFirst = "offered review/small: free/m" };
        var freeOk = r2 with { Attempts = [new RunAttempt("free/m", "opencode", true, "completed")], FreeFirst = "offered review/small: free/m" };
        var report = await BuildAsync(Log((s1, failedFree), (s2, freeOk), (s3, r3)));

        Assert.Equal(1, report.FreeRoutes["free-failed"]);
        Assert.Equal(1, report.FreeRoutes["free"]);
        Assert.Equal(1, report.FreeRoutes["free-first-off"]);
        Assert.Equal(1m / 3m, report.FreeShare);
    }

    [Fact]
    public async Task Spend_by_day_and_by_pool_find_the_spike_and_the_billing_route()
    {
        var (s, r) = Review("r", 3m);
        var routed = r with { Route = new RunRoute("pool-a", "tier", "p/m") };
        var report = await BuildAsync(Log((s, routed), Review("r2", 1m)));

        Assert.Equal(4m, report.UsdByDay.Values.Sum());
        Assert.Equal(3m, report.UsdByPool["pool-a"]);
        Assert.Equal(1m, report.UsdByPool[CostLedgerBuilder.UnknownValue]);
    }

    [Fact]
    public async Task Runs_before_since_are_left_out()
    {
        var report = await BuildAsync(Log(Edit("old", 4m, days: 20), Edit("new", 1m, days: 2)), Now.AddDays(-7));

        Assert.Equal(["new"], report.Rows.Select(r => r.RunId));
    }

    [Fact]
    public async Task The_command_prints_json_and_exits_1_on_an_unknown()
    {
        var log = Log(Run("a", "driven", "o/r", 4m, 2, [PullRequest(Pull("o/r", 1))]));
        var output = new StringWriter();
        var code = await CostLedgerCli.RunAsync(["--since", "2026-10-01", "--json"], log, new ForgePullRequestStates(_ => Hub()), output, new StringWriter(), Now,
            report => System.Text.Json.JsonSerializer.Serialize(report, ContractJson.Options), default);

        Assert.Equal(1, code);
        Assert.Contains("\"unknown\"", output.ToString());
        Assert.Equal(2, await CostLedgerCli.RunAsync(["--since", "not a time"], log, new ForgePullRequestStates(_ => Hub()), new StringWriter(), new StringWriter(), Now, _ => "", default));
    }

    [Fact]
    public async Task Reviews_per_merged_pull_request_counts_the_merged_pull_requests_nobody_reviewed()
    {
        var report = await BuildAsync(Log(Edit("a", 4m), Review("r1", 1m), Review("r2", 1m), Edit("d", 1m, pr: 4)), Now.AddDays(-30));

        Assert.Equal(1m, report.ReviewsPerMergedPr);   // two reviews over two merged pull requests, one of them never reviewed
    }

    [Fact]
    public async Task A_review_inside_the_window_finds_the_issue_of_an_edit_run_that_finished_before_it()
    {
        var report = await BuildAsync(Log(Edit("old", 4m, days: 20), Review("r", 1m)), Now.AddDays(-7));

        Assert.Equal("o/r#9", report.Rows.Single().Issue);
    }

    [Fact]
    public async Task A_finished_run_with_no_start_record_counts_with_unknown_labels()
    {
        var (_, run) = Review("lost", 2m);
        var report = await BuildAsync(new RunLogData([], [run], [], []));

        Assert.Equal(1, report.Unknown["issue"]);
        Assert.Equal(2m, report.UsdByDay.Values.Sum());
    }

    [Fact]
    public async Task A_run_that_names_two_issues_has_no_single_issue()
    {
        var two = Run("a", "driven", "o/r", 4m, 2, [PullRequest(Pull("o/r", 1))], [Issue, new CallerInput("i2", "issue", "t", "https://github.com/o/r/issues/10")]);
        var report = await BuildAsync(Log(two));

        Assert.Equal(CostLedgerBuilder.UnknownValue, report.Rows.Single().Issue);
    }
}
