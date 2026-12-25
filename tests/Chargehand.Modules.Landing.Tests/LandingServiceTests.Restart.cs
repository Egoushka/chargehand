using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class LandingServiceTests
{
    [Fact]
    public async Task The_landing_that_had_its_turn_at_a_stop_runs_first_again_and_the_others_keep_their_order()
    {
        var gate = new GateRunner("front");
        var options = new LandingOptions(Path.Combine(_dir.Path, "svc"));
        var svc = new LandingService(options, new GitMirror(), gate);
        _ = svc.SubmitAsync(Named("front", "front.txt"));
        await gate.StartedAsync("front");
        _ = svc.SubmitAsync(Named("early", "early.txt"));
        _ = svc.SubmitAsync(Named("urgent", "urgent.txt") with { Incident = true });     // goes ahead of what waits, not of what runs
        await svc.StopAsync().WaitAsync(TimeSpan.FromSeconds(60));

        var after = new GateRunner();
        var restarted = new LandingService(options, new GitMirror(), after);
        Assert.Equal(3, restarted.Recover());
        foreach (var id in new[] { "front", "urgent", "early" })
            await restarted.SubmitAsync(new LandSubmission(Repo, id, "unused", [])).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(["front", "urgent", "early"], after.Order);
    }

    [Fact]
    public async Task A_change_sent_again_after_it_was_held_is_put_back_after_a_stop()
    {
        var gate = new GateRunner("again") { InfraTimes = 2 };
        var options = new LandingOptions(Path.Combine(_dir.Path, "svc"));
        var svc = new LandingService(options, new GitMirror(), gate);
        var change = Named("again", "again.txt");
        Assert.Equal(LandOutcome.Held, (await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
        _ = svc.SubmitAsync(change);
        await gate.StartedAsync("again");
        await svc.StopAsync().WaitAsync(TimeSpan.FromSeconds(60));

        var restarted = new LandingService(options, new GitMirror(), new GateRunner());

        Assert.Equal(1, restarted.Recover());
        await restarted.StopAsync().WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task A_landing_whose_submission_could_not_be_written_is_answered_when_it_is_sent_again()
    {
        var change = Named("unwritten", "unwritten.txt");
        var ledger = Path.Combine(_dir.Path, "svc", "ledger.jsonl");
        Directory.CreateDirectory(ledger);      // no line can be appended to a directory
        await Assert.ThrowsAnyAsync<Exception>(() => _svc.SubmitAsync(change));
        Directory.Delete(ledger);

        var result = await _svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
    }

    [Fact]
    public async Task A_start_survives_a_submission_row_for_a_landing_that_already_has_its_verdict()
    {
        var change = Named("done", "done.txt");
        Assert.Equal(LandOutcome.Landed, (await _svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
        var ledger = new LandingLedger(Path.Combine(_dir.Path, "svc", "ledger.jsonl"));
        ledger.Append("submission", change.Id, change.Repo, LandingRows.Fields(change));
        ledger.Append("stage", change.Id, change.Repo, new Dictionary<string, string[]> { ["what"] = ["started"], ["detail"] = [change.Head] });

        var restarted = NewService(new GitMirror());

        Assert.Equal(1, restarted.Recover());
        Assert.Equal(LandOutcome.Landed, (await restarted.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
    }

    private LandSubmission Named(string id, string file) => Change(id, (file, id + "\n")) with { Checks = [new(id, "run-tests")] };

    /// <summary>A check per change, named after it: the ones in <paramref name="held"/> run until released or stopped. The first <see cref="InfraTimes"/> runs end in an infra error.</summary>
    private sealed class GateRunner(params string[] held) : ICheckRunner
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> _started = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> _released = new();

        public System.Collections.Concurrent.ConcurrentQueue<string> Order { get; } = new();

        public int InfraTimes { get; set; }

        public Task StartedAsync(string id) => Signal(_started, id).Task.WaitAsync(TimeSpan.FromSeconds(60));

        public void Release(string id) => Signal(_released, id).TrySetResult();

        public async Task<CheckRun> RunAsync(string dir, LandingCheck check, IReadOnlyDictionary<string, string> env, CancellationToken ct)
        {
            if (InfraTimes-- > 0)
                return new CheckRun(false, [], "no tool", "tool missing", TimeSpan.Zero);
            Order.Enqueue(check.Id);
            Signal(_started, check.Id).TrySetResult();
            if (held.Contains(check.Id))
                await Signal(_released, check.Id).Task.WaitAsync(ct);
            return new CheckRun(true, [], "ok", null, TimeSpan.Zero);
        }

        private static TaskCompletionSource Signal(System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> set, string id) =>
            set.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
