using Chargehand.Modules.Evaluation.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Tests;

/// <summary>The decorator that wires best-of-N into the task runner (docs/specs/2026-11-30-best-of-n.md, wiring slice W7 to W10).</summary>
public class BestOfNTaskRunnerTests
{
    private sealed class FakeRunner(Func<ResolvedTask, bool> passes) : ITaskRunner
    {
        public readonly List<ResolvedTask> Seen = [];

        public Task<TaskOutcome> RunAsync(ResolvedTask task, IProgress<TaskUsage> progress, CancellationToken ct)
        {
            lock (Seen)
                Seen.Add(task);
            var ok = passes(task);
            var kept = task.VerifyOnly && ok ? new KeptWork($"chargehand/{task.Id}", $"run-{task.Id}", 1, "base") : null;
            return Task.FromResult(new TaskOutcome(task.Id, ok ? TaskState.Completed : TaskState.Failed, $"run-{task.Id}", ok ? null : "tests failed", Tokens: 10, Kept: kept));
        }
    }

    private static readonly BestOfNOptions Options = new(["free/a", "free/b"], new HashSet<string> { "free/a", "free/b" }, "paid/x");

    private static ResolvedTask Task_(bool optIn = true) => new("t1", null, "do it", BestOfN: optIn);

    private static BestOfNTaskRunner Decorate(FakeRunner inner, bool employer = false) => new(inner, Options, _ => employer);

    [Fact]
    public async Task A_task_that_did_not_opt_in_goes_straight_through()
    {
        var inner = new FakeRunner(_ => true);
        var outcome = await Decorate(inner).RunAsync(Task_(optIn: false), new Progress<TaskUsage>(), default);
        Assert.Equal("t1", outcome.Id);
        Assert.Single(inner.Seen);
        Assert.False(inner.Seen[0].VerifyOnly);
    }

    [Fact]
    public async Task Attempts_are_verify_only_siblings_each_on_its_own_free_model_and_the_winner_is_handed_over_from_its_kept_work()
    {
        var inner = new FakeRunner(t => t.AttemptModel != "free/a" || !t.VerifyOnly);
        var outcome = await Decorate(inner).RunAsync(Task_(), new Progress<TaskUsage>(), default);

        var attempts = inner.Seen.Where(t => t.VerifyOnly).ToList();
        Assert.Equal(["free/a", "free/b"], attempts.Select(t => t.AttemptModel).Order().ToList());
        Assert.All(attempts, t => Assert.StartsWith("t1.bon", t.Id, StringComparison.Ordinal));
        var final = inner.Seen[^1];
        Assert.Equal("t1", final.Id);
        Assert.False(final.VerifyOnly);
        Assert.Equal("free/b", final.AttemptModel);
        Assert.Equal("chargehand/t1.bon1", final.From!.Kept!.Branch);
        Assert.Equal(TaskState.Completed, outcome.State);
    }

    [Fact]
    public async Task When_no_attempt_passes_the_task_runs_once_on_the_escalation_model()
    {
        var inner = new FakeRunner(t => !t.VerifyOnly);
        var outcome = await Decorate(inner).RunAsync(Task_(), new Progress<TaskUsage>(), default);
        var final = inner.Seen[^1];
        Assert.Equal(("t1", "paid/x", false), (final.Id, final.AttemptModel, final.VerifyOnly));
        Assert.Equal("t1", outcome.Id);
    }

    [Fact]
    public async Task Employer_data_never_reaches_a_free_model()
    {
        var inner = new FakeRunner(_ => true);
        await Decorate(inner, employer: true).RunAsync(Task_(), new Progress<TaskUsage>(), default);
        Assert.Single(inner.Seen);
        Assert.Null(inner.Seen[0].AttemptModel);
    }
}
