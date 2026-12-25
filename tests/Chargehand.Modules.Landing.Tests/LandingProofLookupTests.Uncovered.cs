using Chargehand.Modules.Landing.Api;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A path no unit covers is a path no record speaks for. Only the repository can say that such a path needs no check, with
/// <c>[proof] unchecked</c> in main's <c>tests/units.toml</c>.</summary>
public sealed partial class LandingProofLookupTests
{
    private static readonly string Declared = Rules.Replace("gate = true", "gate = true\nunchecked = [\"docs\", \"**/*.md\", \"LICENSE\"]");

    private void SeedDeclared() => PushRemote(wt =>
    {
        Write(wt, "tests/units.toml", Declared);
        Write(wt, "docs/guide.txt", "guide\n");
        Write(wt, "LICENSE", "terms\n");
    });

    [Theory]
    [InlineData("hooks/edit.ts", false)]
    [InlineData("hooks/edit.ts", true)]
    public async Task A_changed_or_added_file_no_unit_covers_runs_the_checks(string file, bool exists)
    {
        if (exists)
            PushRemote(wt => Write(wt, file, "one\n"));

        await AssertRunsChecks("loose-" + exists, Change("loose-" + exists, (file, "two\n")));

        Assert.Equal(0, _proof.LookupCalls);
    }

    [Theory]
    [InlineData("docs/guide.txt")]
    [InlineData("docs/new/page.txt")]
    [InlineData("deep/in/notes.md")]
    [InlineData("LICENSE")]
    public async Task A_path_the_repository_declares_unchecked_needs_no_check(string file)
    {
        SeedDeclared();

        var result = await _svc.SubmitAsync(Change("declared", (file, "changed\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, _runner.Calls);
        Assert.Equal(0, _proof.LookupCalls);
        Assert.Contains("0 affected units", Assert.Single(ProofStages("declared"))["detail"][0]);
    }

    [Fact]
    public async Task Removing_a_declared_path_needs_no_check()
    {
        SeedDeclared();

        var result = await _svc.SubmitAsync(ChangeBy("gone-declared", wt => Git(wt, "rm", "-q", "LICENSE")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, _runner.Calls);
    }

    [Fact]
    public async Task One_undeclared_path_beside_declared_ones_runs_the_checks()
    {
        SeedDeclared();

        await AssertRunsChecks("mixed", Change("mixed", ("docs/guide.txt", "changed\n"), ("LICENSE.txt", "not the declared name\n")));
    }

    [Fact]
    public async Task A_declaration_does_not_take_a_covered_file_away_from_its_unit()
    {
        PushRemote(wt => Write(wt, "tests/units.toml", Rules.Replace("gate = true", "gate = true\nunchecked = [\"**\"]")));
        _proof.Result = ProofRecord.Missing;

        await AssertRunsChecks("covered", Change("covered", ("a.txt", "ONE\ntwo\n")));

        Assert.Equal(1, _proof.LookupCalls);
    }

    [Fact]
    public async Task A_declaration_that_is_not_a_list_runs_the_checks()
    {
        PushRemote(wt => Write(wt, "tests/units.toml", Rules.Replace("gate = true", "gate = true\nunchecked = \"docs\"")));

        await AssertRunsChecks("not-a-list", Change("not-a-list", ("a.txt", "ONE\ntwo\n")));
    }
}
