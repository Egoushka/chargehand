using Chargehand.Automation;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Modules.Economics.Api;
using Chargehand.Modules.Handover.Api;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Tests;

/// <summary>A run the intake starts for a GitHub issue names that issue as a request input, so the cost report can label it (<c>CostLedgerBuilder</c> reads input source URLs).</summary>
public class IntakeIssueInputTests
{
    private const string IssueUrl = "https://github.com/octo/repo/issues/7";
    private const string Branch = "chargehand/task-run";

    private static AutomationGitHub Settings() =>
        new(new Dictionary<string, AutomationRepository> { [IntakeRig.Repo] = new("/srv/repos/repo") }, [IntakeRig.Author], MaxConcurrent: 2, MaxReviewBacklog: 0);

    private static CallerInput Issue(RunRequest request) => Assert.Single(request.Inputs ?? [], i => i.Kind == "issue");

    private sealed class Merged : IPullRequestStates
    {
        public Task<PullRequestState> StateOfAsync(PullRequestKey pull, CancellationToken ct) => Task.FromResult(PullRequestState.Merged);
    }

    [Fact]
    public async Task A_run_started_from_a_labelled_issue_carries_that_issue_as_its_only_input()
    {
        using var rig = new IntakeRig(Settings());
        rig.Labeled(7, "alice", 41);
        await rig.Poll();

        var request = Assert.Single(rig.Starter.Started);
        var input = Assert.Single(request.Inputs ?? []);
        Assert.Equal("issue", input.Kind);
        Assert.Equal(IssueUrl, input.SourceUrl);
    }

    [Fact]
    public async Task A_run_that_continues_after_an_answer_carries_the_same_issue()
    {
        using var rig = new IntakeRig(Settings());
        rig.Labeled(7, "alice", 41);
        await rig.Poll();
        rig.Comment(7, "alice", "maybe use a library?");
        rig.Log.Asked("task-run", "Which retry policy do you want?");
        rig.Log.End("run-1", new TaskOutcome("issue-7", TaskState.NeedsInput, "task-run", "the session asked"));
        await rig.Poll();
        rig.Comment(7, "alice", "Use exponential backoff.");
        await rig.Poll();

        Assert.Equal(2, rig.Starter.Started.Count);
        Assert.Equal(IssueUrl, Issue(rig.Starter.Started[1]).SourceUrl);
    }

    [Fact]
    public async Task A_review_round_carries_the_issue_of_its_parent_run_and_not_the_pull_requests_number()
    {
        using var rig = new IntakeRig(new AutomationGitHub(new Dictionary<string, AutomationRepository> { [IntakeRig.Repo] = new("/srv/repos/repo") }, [IntakeRig.Author], MaxConcurrent: 2, MaxReviewRounds: 3));
        await rig.Poll();
        rig.Labeled(7, "alice", 41);
        await rig.Poll();
        rig.Log.TaskRun("task-run", "run-1", Branch);
        rig.Log.End("run-1", IntakeRig.Pr());
        rig.Pull(9);
        await rig.Poll();
        rig.Review(9, "alice", "Use a constant here.", "src/Retry.cs", 12);
        await rig.Poll();

        Assert.Equal(2, rig.Starter.Started.Count);
        Assert.Equal(IssueUrl, Issue(rig.Starter.Started[1]).SourceUrl);
    }

    [Fact]
    public async Task The_cost_report_labels_a_run_the_intake_started_with_its_issue()
    {
        using var rig = new IntakeRig(Settings());
        rig.Labeled(7, "alice", 41);
        await rig.Poll();
        var request = Assert.Single(rig.Starter.Started);

        var now = DateTimeOffset.UtcNow;
        var start = new StartRecord("run-1", now.AddMinutes(-5), new string('0', 32), request, 1, null);
        var result = new ResultContract("result/v1", "run-1", "n", new string('0', 32), new PromptChain([], new AsSent("2", "build", "p/m", "2026-10-01")), ResultStatus.Completed,
            "done", [], [], [], [], 0.9, new Usage(100, 10, 0, 0, 1m));
        var run = new RunRecord("run-1", now.AddMinutes(-5), now.AddMinutes(-1), "driven", null, null, result);

        var report = await CostLedgerBuilder.BuildAsync(new RunLogData([start], [run], [], []), new Merged(), now, now.AddDays(-1), ct: default);

        Assert.Equal("octo/repo#7", report.Rows.Single().Issue);
    }
}
