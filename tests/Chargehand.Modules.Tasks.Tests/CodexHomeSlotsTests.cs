using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Gateway.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;
using static Chargehand.Tests.DrivenFakes;

namespace Chargehand.Modules.Tasks.Tests;

/// <summary>ADR 0109: one session at a time on a Codex login directory, across batches, without a task waiting for its own earlier session.</summary>
public class CodexHomeSlotsTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    private static readonly RunRoute Pool = new("pool-a", "strong", "provider/model-a", "public");

    private static readonly IReadOnlyDictionary<string, string> Key = new Dictionary<string, string> { ["CODEX_API_KEY"] = "value-of-codex-api-key" };

    private static string NewHome() => $"/srv/codex/{Guid.NewGuid():N}";

    private static TaskRunnerRig Codex(string home, FakeVolumes? volumes = null, ISessionRouter? router = null) =>
        new(volumes, agent: "codex", codexHome: home, modelEnvironment: Key, router: router);

    /// <summary>Completes when the rig's engine starts its first container; set before the run begins.</summary>
    private static Task<bool> FirstStart(TaskRunnerRig rig)
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Engine.OnStart = _ =>
        {
            started.TrySetResult(true);
            return null;
        };
        return started.Task;
    }

    private static async Task<bool> StartsWithin(Task<bool> started, TimeSpan wait)
    {
        try
        {
            return await started.WaitAsync(wait);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private sealed class OnePool : ISessionRouter
    {
        public int Pools => 1;

        public Task<SessionRoute> RouteAsync(CancellationToken ct) => Task.FromResult(new SessionRoute(Pool.Model, Pool));

        public void Refused(RunRoute route, bool budget)
        {
        }
    }

    [Fact]
    public async Task A_second_session_on_a_home_waits_until_the_first_one_has_ended()
    {
        var home = NewHome();
        using var first = Codex(home);
        using var second = Codex(home);
        first.Engine.HoldNth = 1;
        var firstStarted = FirstStart(first);
        var secondStarted = FirstStart(second);

        var running = first.RunAsync("Add a retry");
        Assert.True(await StartsWithin(firstStarted, TimeSpan.FromSeconds(30)));
        var waiting = second.RunAsync("Add a retry");

        Assert.False(await StartsWithin(secondStarted, Settle));
        first.Engine.Release();
        Assert.Equal(TaskState.Completed, (await running).State);
        Assert.Equal(TaskState.Completed, (await waiting).State);
        Assert.Single(second.Engine.Started);
    }

    [Fact]
    public async Task Sessions_on_different_homes_run_side_by_side()
    {
        using var first = Codex(NewHome());
        using var second = Codex(NewHome());
        first.Engine.HoldNth = 1;
        var firstStarted = FirstStart(first);

        var running = first.RunAsync("Add a retry");
        Assert.True(await StartsWithin(firstStarted, TimeSpan.FromSeconds(30)));
        var other = second.RunAsync("Add a retry");

        Assert.Equal(TaskState.Completed, (await other).State);
        Assert.Single(second.Engine.Started);
        first.Engine.Release();
        await running;
    }

    [Fact]
    public async Task A_continuation_of_a_task_does_not_wait_for_the_slot_its_own_first_session_held()
    {
        var script = new FakeVolumes(_ => SessionStatus.Completed, (_, goal) => goal.Contains("Continuation", StringComparison.Ordinal)
            ? new SessionOutcome(SessionStatus.Completed, "", 30, 1000, 200, 4000, null, 0, [], true, Commits: 3)
            : new SessionOutcome(SessionStatus.RateLimited, GatewayRefusal.BudgetReason, 12, 1000, 200, 4000, null, 0, [], true, Commits: 2));
        using var rig = Codex(NewHome(), script, new OnePool());

        var outcome = await rig.RunAsync("Add a retry").WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(TaskState.Completed, outcome.State);
        Assert.Equal(2, rig.Engine.Started.Count);
    }

    [Fact]
    public async Task A_start_that_fails_hands_the_home_on()
    {
        var home = NewHome();
        using var failing = Codex(home);
        using var next = Codex(home);
        failing.Engine.OnStart = _ => new InvalidOperationException("no container");

        await Assert.ThrowsAnyAsync<Exception>(() => failing.RunAsync("Add a retry"));

        Assert.Equal(TaskState.Completed, (await next.RunAsync("Add a retry").WaitAsync(TimeSpan.FromSeconds(60))).State);
    }

    [Fact]
    public async Task A_claude_session_takes_no_slot()
    {
        using var first = new TaskRunnerRig(codexHome: "/srv/codex/ignored");
        using var second = new TaskRunnerRig(codexHome: "/srv/codex/ignored");
        first.Engine.HoldNth = 1;
        var firstStarted = FirstStart(first);

        var running = first.RunAsync("Add a retry");
        Assert.True(await StartsWithin(firstStarted, TimeSpan.FromSeconds(30)));

        Assert.Equal(TaskState.Completed, (await second.RunAsync("Add a retry").WaitAsync(TimeSpan.FromSeconds(60))).State);
        first.Engine.Release();
        await running;
    }
}
