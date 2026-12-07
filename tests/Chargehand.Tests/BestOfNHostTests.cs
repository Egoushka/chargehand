using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Evaluation.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Tests;

/// <summary>The host's one config path to best-of-N: the profile's <c>driven.best_of_n</c> (docs/specs/2026-11-30-best-of-n.md). Off by default, and a task's own flag does nothing without it.</summary>
public class BestOfNHostTests
{
    private sealed class Plain : ITaskRunner
    {
        public Task<TaskOutcome> RunAsync(ResolvedTask task, IProgress<TaskUsage> progress, CancellationToken ct) =>
            Task.FromResult(new TaskOutcome(task.Id, TaskState.Completed, "run", null));
    }

    private static DrivenSettings Settings(string driven)
    {
        var file = Path.Combine(Path.GetTempPath(), $"bon-host-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "{\"schema\":\"profile/v1\",\"driven\":{" + driven + "}}");
        try
        {
            return Profile.Load(file).Driven!;
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Without_the_block_the_runner_is_the_plain_one()
    {
        var plain = new Plain();
        Assert.Same(plain, BestOfNHost.Wrap(plain, Settings(""), restrictedData: false, null));
    }

    [Fact]
    public void With_the_block_the_runner_is_the_best_of_n_decorator()
    {
        var settings = Settings("""
            "best_of_n":{"free_models":["free/a"],"private_free":["free/a"],"escalation_model":"paid/x"}
            """);
        Assert.IsType<BestOfNTaskRunner>(BestOfNHost.Wrap(new Plain(), settings, restrictedData: false, null));
    }

    [Fact]
    public async Task A_restricted_batch_never_reaches_a_free_model()
    {
        var seen = new List<ResolvedTask>();
        var inner = new Recording(seen);
        var settings = Settings("""
            "best_of_n":{"free_models":["free/a"],"private_free":["free/a"],"escalation_model":"paid/x"}
            """);
        await BestOfNHost.Wrap(inner, settings, restrictedData: true, null).RunAsync(new ResolvedTask("t1", null, "do it", BestOfN: true), new Progress<TaskUsage>(), default);
        Assert.Single(seen);
        Assert.Null(seen[0].AttemptModel);
    }

    [Fact]
    public void A_free_model_outside_the_private_tier_is_refused_at_load()
    {
        var e = Assert.ThrowsAny<Exception>(() => Settings("""
            "best_of_n":{"free_models":["free/a"],"private_free":[],"escalation_model":"paid/x"}
            """));
        Assert.Contains("driven.best_of_n", e.Message, StringComparison.Ordinal);
    }

    private sealed class Recording(List<ResolvedTask> seen) : ITaskRunner
    {
        public Task<TaskOutcome> RunAsync(ResolvedTask task, IProgress<TaskUsage> progress, CancellationToken ct)
        {
            seen.Add(task);
            return Task.FromResult(new TaskOutcome(task.Id, TaskState.Completed, "run", null));
        }
    }
}
