using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A forced landing may move main under a landing that a record let skip its checks. The skip is kept, as finished checks are, and the
/// merge, the derive commands and the content scan are done again on the new main.</summary>
public sealed partial class LandingProofLookupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_skipped_landing_is_merged_derived_and_scanned_again_after_a_forced_one(bool secondDeriveLeaks)
    {
        _runner.OnDerive = dir =>
        {
            if (!secondDeriveLeaks || File.ReadAllText(Path.Combine(dir, "b.txt")) == "alpha\n")
                return;
            Write(dir, "a.txt", "data:AKIA" + "IOSFODNN7EXAMPLE\n");
            Git(dir, "commit", "-q", "-a", "-m", "chore: derived");
        };
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _proof.Hold = hold;
        var skipped = _svc.SubmitAsync(Change("skipped", ("a.txt", "ONE\ntwo\n")) with { Derive = [new LandingCheck("gen", "derive")] });
        await _proof.Looking.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var forced = await _svc.SubmitAsync(Change("forced", ("b.txt", "ALPHA\n")) with { Checks = [], Incident = true }).WaitAsync(TimeSpan.FromSeconds(60));
        hold.SetResult();
        var result = await skipped.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(LandOutcome.Landed, forced.Outcome);
        Assert.Equal(2, _runner.Derives);
        Assert.Equal(0, _runner.Calls);
        if (secondDeriveLeaks)
        {
            Assert.Equal((LandOutcome.Rejected, "scan"), (result.Outcome, result.Reason));
        }
        else
        {
            Assert.Equal((LandOutcome.Landed, forced.Commit), (result.Outcome, result.Base));
            Assert.Contains(_svc.Ledger.Rows("stage", "skipped"), r => r["what"][0] == "checks-carried");
        }
    }
}
