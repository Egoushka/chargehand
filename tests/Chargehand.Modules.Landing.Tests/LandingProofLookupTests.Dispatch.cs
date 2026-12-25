using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A landing cannot change what a dispatcher holds back for itself, and a unit that lost its script proves nothing.</summary>
public sealed partial class LandingProofLookupTests
{
    private const string Entry = "\n\n[proof.dispatchers]\n\"tools/ops\" = \"one verb per call\"\n";
    private const string CoversOnly = "covers = [\"tests/check-t.sh\"]\n";

    private void SeedUnitWithoutFile(string lines) => PushRemote(wt =>
    {
        Write(wt, "tests/units.toml", Rules + "\n\n[[unit]]\nid = \"t-unit\"\nrun = \"bash tests/check-t.sh\"\n" + lines);
        Write(wt, "tests/check-t.sh", "#!/bin/sh\ncat t.txt\n");
        Write(wt, "t.txt", "tee\n");
    });

    [Theory]
    [InlineData("\"one verb per call\"", "\"another reason\"")]
    [InlineData("\"tools/ops\"", "\"tools/other\"")]
    public async Task A_change_to_a_dispatcher_entry_runs_the_checks(string from, string to)
    {
        PushRemote(wt => Write(wt, "tests/units.toml", Rules + Entry));

        await AssertRunsChecks("entry", Change("entry", ("tests/units.toml", Rules + Entry.Replace(from, to, StringComparison.Ordinal))));

        Assert.Equal(0, _proof.LookupCalls);
        Assert.Contains("edits tests/units.toml", ProofStages("entry")[0]["detail"][0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_landing_cannot_add_a_dispatcher_entry_for_itself()
    {
        await AssertRunsChecks("self", Change("self", ("tests/units.toml", Rules + Entry), ("a.txt", "changed\n")));

        Assert.Equal(0, _proof.LookupCalls);
        Assert.Contains("edits tests/units.toml", ProofStages("self")[0]["detail"][0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CoversOnly)]
    [InlineData(CoversOnly + "harness = [\"t.txt\"]\n")]
    [InlineData("harness = [\"tests/check-t.sh\"]\n")]
    public async Task A_unit_left_with_only_its_harness_because_its_script_is_gone_runs_the_checks(string lines)
    {
        SeedUnitWithoutFile(lines);

        await AssertRunsChecks("no-script", ChangeBy("no-script", wt => Git(wt, "rm", "-q", "tests/check-t.sh")));

        Assert.Contains("t-unit", ProofStages("no-script")[0]["detail"][0], StringComparison.Ordinal);
        Assert.Equal(0, _proof.LookupCalls);
    }

    [Theory]
    [InlineData(CoversOnly + "harness = [\"t.txt\"]\n")]
    [InlineData("harness = [\"t.txt\"]\n")]
    public async Task A_change_to_the_harness_of_such_a_unit_is_still_answered_by_the_record(string lines)
    {
        SeedUnitWithoutFile(lines);

        var result = await _svc.SubmitAsync(Change("harness", ("t.txt", "changed\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, _runner.Calls);
        Assert.Equal(1, _proof.LookupCalls);
    }
}
