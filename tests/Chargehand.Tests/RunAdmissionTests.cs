using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>Runs start as the live load allows (no fixed count): several at once on a quiet box, none while it is full, the held ones when it clears.</summary>
public sealed class RunAdmissionTests
{
    private sealed class Dial(double used, double cores) : ILoadProbe
    {
        private double _used = used;

        public string Name => "load";

        public void Set(double value) => Volatile.Write(ref _used, value);

        public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => ValueTask.FromResult<LoadReading?>(new LoadReading(Volatile.Read(ref _used), cores, 1));
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the condition did not come true in time");
            await Task.Yield();
        }
    }

    [Fact]
    public async Task Four_runs_run_at_once_on_a_quiet_box_and_wait_while_it_is_full_then_start_when_it_clears()
    {
        using var dir = new TempDir();
        var runtime = new ScriptedRuntime(Runs.DraftReply) { Hold = new TaskCompletionSource() };
        var load = new Dial(0, 64);
        var governor = new LoadGovernor([load]);
        await using var runs = new RunService(Runs.Orchestrator(runtime, dir.Path, new JsonlRunLog(Path.Combine(dir.Path, "log.jsonl"))),
            Repo.Path("presets"), CancellationToken.None, governor: governor);

        try
        {
            var quiet = Enumerable.Range(0, 4).Select(_ => runs.Start(Runs.DraftRequest())!).ToList();
            await Until(() => governor.Running == 4);
            await Until(() => runtime.Created.Count == 4);

            load.Set(64);
            var held = Enumerable.Range(0, 2).Select(_ => runs.Start(Runs.DraftRequest())!).ToList();
            await Until(() => governor.Holds >= 2);
            Assert.Equal(4, governor.Running);
            Assert.Equal(4, runtime.Created.Count);

            load.Set(8);
            await Until(() => governor.Running == 6);
            runtime.Hold.SetResult();
            await Task.WhenAll(quiet.Concat(held).Select(r => r.Done)).WaitAsync(TimeSpan.FromSeconds(30));
            await Until(() => governor.Running == 0);
        }
        finally
        {
            runtime.Hold.TrySetResult();
            load.Set(0);
        }
    }

    [Fact]
    public async Task An_operator_ceiling_still_holds_runs_below_what_the_load_allows()
    {
        using var dir = new TempDir();
        var runtime = new ScriptedRuntime(Runs.DraftReply) { Hold = new TaskCompletionSource() };
        var governor = new LoadGovernor([new Dial(0, 64)], 2);
        await using var runs = new RunService(Runs.Orchestrator(runtime, dir.Path, new JsonlRunLog(Path.Combine(dir.Path, "log.jsonl"))),
            Repo.Path("presets"), CancellationToken.None, maxConcurrentRuns: 2, governor: governor);
        var all = Enumerable.Range(0, 3).Select(_ => runs.Start(Runs.DraftRequest())!).ToList();
        await Until(() => runtime.Created.Count == 2);
        await Until(() => governor.Holds >= 1);
        Assert.Equal(2, runtime.Created.Count);
        runtime.Hold.SetResult();
        await Task.WhenAll(all.Select(r => r.Done));
    }
}
