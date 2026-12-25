using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>Main's units speak for a path only when the merged tree no longer has it. A file that stays and loses its cover is a file no record
/// speaks for, however it lost it.</summary>
public sealed partial class LandingProofLookupTests
{
    private const string AutoUnit = "\n\n[[unit]]\nid = \"d-unit\"\nrun = \"bash tests/set-d.sh\"\nfile = \"tests/set-d.sh\"\ncovers = \"auto\"\n";
    private const string AutoSet = "\n\n[[unit-set]]\nglob = \"tests/set-*.sh\"\nrun = \"bash {file}\"\n";

    /// <summary>A unit whose covers are read from its script: the script sources lib.sh, which sources the helper.</summary>
    private void SeedHelper(bool set) => PushRemote(wt =>
    {
        Write(wt, "tests/units.toml", Rules + (set ? AutoSet : AutoUnit));
        Write(wt, "tests/set-d.sh", "#!/bin/sh\n. tools/lib.sh\n. tools/direct.sh\n");
        Write(wt, "tools/lib.sh", ". tools/helper.sh\n");
        Write(wt, "tools/helper.sh", "echo helper\n");
        Write(wt, "tools/direct.sh", "echo direct\n");
        Write(wt, "tools/other.sh", "echo other\n");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_to_a_sourced_helper_alone_is_answered_by_the_record(bool set)
    {
        SeedHelper(set);

        var result = await _svc.SubmitAsync(Change("helper-only", ("tools/helper.sh", "echo changed\n")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, _runner.Calls);
    }

    [Theory]
    [InlineData(false, "removed")]
    [InlineData(true, "removed")]
    [InlineData(false, "replaced")]
    [InlineData(true, "replaced")]
    [InlineData(false, "indirect")]
    [InlineData(true, "indirect")]
    public async Task A_file_that_stays_and_loses_its_cover_runs_the_checks_when_it_changes(bool set, string how)
    {
        SeedHelper(set);
        var (script, content, broken) = how switch
        {
            "removed" => ("tests/set-d.sh", "#!/bin/sh\n. tools/lib.sh\n", "tools/direct.sh"),
            "replaced" => ("tests/set-d.sh", "#!/bin/sh\n. tools/lib.sh\n. tools/other.sh\n", "tools/direct.sh"),
            _ => ("tools/lib.sh", "echo no more helper\n", "tools/helper.sh"),
        };

        await AssertRunsChecks("dropped", Change("dropped", (script, content), (broken, "exit 1\n")));

        Assert.Contains(broken + " is covered by no unit", Assert.Single(ProofStages("dropped"))["detail"][0]);
    }

    [Theory]
    [InlineData("set member deleted", "tests/set-d.sh", null)]
    [InlineData("set member moved out of the glob", "tests/set-d.sh", "spare/set-d.sh")]
    public async Task A_deleted_test_file_of_a_set_runs_the_checks(string id, string file, string? to)
    {
        SeedSetUnit();

        await AssertRunsChecks(id.Replace(' ', '-'), ChangeBy(id.Replace(' ', '-'), wt => Remove(wt, file, to)));
    }

    [Theory]
    [InlineData("tests/check-a.sh", false)]
    [InlineData("tests/set-d.sh", true)]
    public async Task A_deleted_test_file_of_a_single_unit_runs_the_checks(string file, bool auto)
    {
        if (auto)
            SeedHelper(set: false);

        await AssertRunsChecks("gone-test", ChangeBy("gone-test", wt => Remove(wt, file, to: null)));
    }

    [Fact]
    public async Task A_unit_that_only_mains_paths_select_is_not_answered_when_the_merged_tree_makes_it_impure()
    {
        PushRemote(wt =>
        {
            Write(wt, "tests/units.toml", Rules
                + "\n\n[[unit]]\nid = \"go-unit\"\nrun = \"go test ./go\"\ncovers = [\"go/go.mod\", \"go/x.txt\"]\n"
                + "\n[[unit]]\nid = \"image-unit\"\nrun = \"bash tests/check-b.sh\"\ncovers = [\"images/runner/Dockerfile\"]\n");
            Write(wt, "go/go.mod", "module x\n\ngo 1.23\n");
            Write(wt, "go/x.txt", "x\n");
            Write(wt, "images/runner/Dockerfile", "ARG GO1=1.23.0\n");
        });

        await AssertRunsChecks("impure-now", ChangeBy("impure-now", wt =>
        {
            Git(wt, "rm", "-q", "go/x.txt");
            Write(wt, "images/runner/Dockerfile", "ARG GO1=1.22.0\n");
            Git(wt, "add", "-A");
        }));

        Assert.Contains("not pure: go-unit", Assert.Single(ProofStages("impure-now"))["detail"][0]);
    }

    private static void Remove(string wt, string file, string? to)
    {
        if (to is null)
        {
            Git(wt, "rm", "-q", file);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(wt, to))!);
        Git(wt, "mv", file, to);
    }
}
