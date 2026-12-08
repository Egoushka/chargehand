namespace Chargehand.Tests;

/// <summary>CHARGEHAND_FAST_BUILD=1 skips the analyzers for local edit-build-test loops. The checks that gate a merge must keep
/// the full set: CI, the final check script and any CI=true run.</summary>
public sealed class FastBuildSwitchTests
{
    [Fact]
    public void The_switch_is_ignored_when_CI_or_GitHub_Actions_is_set()
    {
        var props = File.ReadAllText(Repo.Path("Directory.Build.props"));
        Assert.Contains("'$(CHARGEHAND_FAST_BUILD)' == '1' And '$(CI)' != 'true' And '$(GITHUB_ACTIONS)' != 'true'", props);
    }

    [Fact]
    public void CI_and_the_final_check_never_turn_the_switch_on()
    {
        foreach (var workflow in Directory.GetFiles(Repo.Path(".github", "workflows"), "*.yml"))
            Assert.DoesNotContain("CHARGEHAND_FAST_BUILD", File.ReadAllText(workflow));
        Assert.Contains("unset CHARGEHAND_FAST_BUILD", File.ReadAllText(Repo.Path("scripts", "check.sh")));
    }
}
