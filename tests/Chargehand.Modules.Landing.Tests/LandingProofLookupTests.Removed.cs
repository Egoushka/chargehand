using Chargehand.Modules.Landing.Api;
using Chargehand.Modules.Landing.Engine;

namespace Chargehand.Modules.Landing.Tests;

/// <summary>A change can take a file out of a unit's sight (deleted, renamed away, turned into another kind of entry). The merged
/// tree alone selects nothing for it, so the lookup must never read that as "nothing to check".</summary>
public sealed partial class LandingProofLookupTests
{
    private const string SetRules = Rules + "\n\n[[unit-set]]\nglob = \"tests/set-*.sh\"\nrun = \"bash {file}\"\n";

    private LandSubmission ChangeBy(string id, Action<string> apply)
    {
        var wt = Clone();
        apply(wt);
        Git(wt, "commit", "-q", "-m", "change " + id);
        Git(wt, "push", "-q", _svc.DirOf(Repo), $"HEAD:refs/landing/{id}");
        return new LandSubmission(Repo, id, Git(wt, "rev-parse", "HEAD"), [Unit]);
    }

    private void SeedSetUnit() => PushRemote(wt =>
    {
        Write(wt, "tests/units.toml", SetRules);
        Write(wt, "tests/set-d.sh", "#!/bin/sh\ncat d.txt\n");
        Write(wt, "d.txt", "dee\n");
    });

    private async Task AssertRunsChecks(string id, LandSubmission change)
    {
        var result = await _svc.SubmitAsync(change);

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(1, _runner.Calls);
        Assert.StartsWith("fallback:", Assert.Single(ProofStages(id))["detail"][0]);
    }

    [Fact]
    public async Task Deleting_a_covered_file_runs_the_checks_when_its_unit_has_no_record()
    {
        _proof.Result = ProofRecord.Missing;

        await AssertRunsChecks("del", ChangeBy("del", wt => Git(wt, "rm", "-q", "a.txt")));

        Assert.Equal(1, _proof.LookupCalls);
    }

    [Fact]
    public async Task Deleting_a_covered_file_skips_only_on_a_record_for_the_tree_without_it()
    {
        var result = await _svc.SubmitAsync(ChangeBy("del-ok", wt => Git(wt, "rm", "-q", "a.txt")));

        Assert.Equal(LandOutcome.Landed, result.Outcome);
        Assert.Equal(0, _runner.Calls);
        Assert.Equal([ExpectedKey("a-unit", "bash tests/check-a.sh", _proof.Image.Image, _proof.Image.Env,
            ("tests/check-a.sh", CheckA), ("tests/units.toml", Rules))], _proof.Keys);
    }

    [Fact]
    public async Task Deleting_a_file_no_unit_covers_runs_the_checks()
    {
        PushRemote(wt => Write(wt, "notes.md", "n\n"));

        await AssertRunsChecks("loose", ChangeBy("loose", wt => Git(wt, "rm", "-q", "notes.md")));
    }

    [Fact]
    public async Task Renaming_a_covered_file_away_runs_the_checks()
    {
        _proof.Result = ProofRecord.Missing;

        await AssertRunsChecks("mv", ChangeBy("mv", wt => Git(wt, "mv", "a.txt", "z.txt")));
    }

    [Fact]
    public async Task Deleting_the_file_that_declares_a_unit_runs_the_checks()
    {
        SeedSetUnit();

        await AssertRunsChecks("undeclare", ChangeBy("undeclare", wt => Git(wt, "rm", "-q", "tests/set-d.sh")));

        Assert.Equal(0, _proof.LookupCalls);
    }

    [Theory]
    [InlineData("declaration")]
    [InlineData("rules")]
    [InlineData("script")]
    public async Task Removing_or_narrowing_a_unit_along_with_the_file_it_covered_runs_the_checks(string how)
    {
        SeedSetUnit();
        _proof.Result = ProofRecord.Missing;

        await AssertRunsChecks(how, ChangeBy(how, wt =>
        {
            Git(wt, "rm", "-q", "d.txt");
            if (how == "script")
                Write(wt, "tests/set-d.sh", "#!/bin/sh\ntrue\n");
            else if (how == "rules")
                Write(wt, "tests/units.toml", SetRules + "\n[narrow]\n\"set-d\" = [\"d.txt\"]\n");
            else
                Write(wt, "tests/units.toml", Rules);
            Git(wt, "add", "-A");
        }));
    }

    [Fact]
    public async Task A_file_that_becomes_a_symlink_runs_the_checks_even_with_a_record_for_the_same_blob()
    {
        PushRemote(wt => Write(wt, "a.txt", "b.txt"));

        await AssertRunsChecks("link", ChangeBy("link", wt =>
        {
            File.Delete(Path.Combine(wt, "a.txt"));
            File.CreateSymbolicLink(Path.Combine(wt, "a.txt"), "b.txt");
            Git(wt, "add", "-A");
        }));
    }

    [Fact]
    public async Task A_symlink_pointed_elsewhere_runs_the_checks_even_with_a_record()
    {
        PushRemote(wt =>
        {
            File.Delete(Path.Combine(wt, "a.txt"));
            File.CreateSymbolicLink(Path.Combine(wt, "a.txt"), "b.txt");
        });

        await AssertRunsChecks("retarget", ChangeBy("retarget", wt =>
        {
            File.Delete(Path.Combine(wt, "a.txt"));
            File.CreateSymbolicLink(Path.Combine(wt, "a.txt"), "c.txt");
            Git(wt, "add", "-A");
        }));

        Assert.Contains("a.txt is a symlink", Assert.Single(ProofStages("retarget"))["detail"][0]);
    }

    [Fact]
    public async Task A_mode_change_runs_the_checks()
    {
        await AssertRunsChecks("mode", ChangeBy("mode", wt => Git(wt, "update-index", "--chmod=+x", "a.txt")));
    }

    [Fact]
    public async Task A_changed_entry_that_is_not_a_file_runs_the_checks()
    {
        await AssertRunsChecks("gitlink", ChangeBy("gitlink", wt =>
            Git(wt, "update-index", "--add", "--cacheinfo", $"160000,{Git(wt, "rev-parse", "HEAD")},vendor")));
    }
}
