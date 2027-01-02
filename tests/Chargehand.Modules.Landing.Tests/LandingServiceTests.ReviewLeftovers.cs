using System.Collections;
using System.Reflection;
using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class LandingServiceTests
{
    [Fact]
    public async Task A_chatty_child_left_behind_does_not_keep_the_check_drain_alive()
    {
        var stop = Path.Combine(_dir.Path, "stop-chatty");
        try
        {
            var run = await new ProcessCheckRunner().RunAsync(_dir.Path,
                new LandingCheck("chatty", $"sh -c \"while [ ! -f '{stop}' ]; do echo tick; sleep 0.01; done & echo done\""),
                new Dictionary<string, string>(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(run.Passed);
            Assert.Null(run.Infra);
        }
        finally
        {
            File.WriteAllText(stop, "stop");
        }
    }

    [Fact]
    public async Task A_verdict_recorded_before_the_submit_lock_is_released_is_not_run_again()
    {
        var change = Change("race-verdict", ("c.txt", "c\n"));
        var gate = typeof(LandingService).GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_svc)!;
        var landed = new LandResult(change.Id, LandOutcome.Landed, "landed", ServiceMain(), [], "", [], [], "", 0, "pushed");
        LandResult? result = null;
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try
            {
                result = _svc.SubmitAsync(change).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                error = e;
            }
        })
        {
            IsBackground = true,
        };
        Monitor.Enter(gate);
        try
        {
            worker.Start();
            Assert.True(SpinWait.SpinUntil(() => worker.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(10)));
            _svc.Ledger.Append("verdict", change.Id, change.Repo, LandingRows.Fields(landed));
        }
        finally
        {
            Monitor.Exit(gate);
        }

        Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "the waiting submit returned");
        Assert.Null(error);
        Assert.NotNull(result);
        Assert.Equal((LandOutcome.Landed, "landed"), (result!.Outcome, result.Reason));
        Assert.Equal(0, _runner.Calls);
        Assert.Empty(_svc.Ledger.Rows("submission", change.Id));
        Assert.Single(_svc.Ledger.Rows("verdict", change.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_invalid_repository_name_creates_no_queue_entry(bool forced)
    {
        var result = await _svc.SubmitAsync(Change("bad-repo", ("c.txt", "c\n")) with { Repo = "owner/./app", Incident = forced, Checks = [] });

        Assert.Equal((LandOutcome.Rejected, "invalid"), (result.Outcome, result.Reason));
        var field = forced ? "_forced" : "_queues";
        var lane = (IDictionary)typeof(LandingService).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_svc)!;
        Assert.False(lane.Contains("owner/./app"));
    }
}
