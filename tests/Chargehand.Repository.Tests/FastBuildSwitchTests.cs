namespace Chargehand.Tests;

/// <summary>A developer may keep a gitignored Directory.Build.local.props to speed up local builds. The checks that gate a merge must
/// never read it: CI, the final check script and any CI=true run.</summary>
public sealed class FastBuildSwitchTests
{
    [Fact]
    public void The_local_override_is_not_imported_in_CI_or_by_the_final_check()
    {
        var props = File.ReadAllText(Repo.Path("Directory.Build.props"));
        Assert.Contains("Directory.Build.local.props", props);
        Assert.Contains("'$(CI)' != 'true' And '$(GITHUB_ACTIONS)' != 'true' And '$(CHARGEHAND_FULL_CHECK)' != '1'", props);
        Assert.Contains("export CHARGEHAND_FULL_CHECK=1", File.ReadAllText(Repo.Path("scripts", "check.sh")));
    }

    [Fact]
    public void The_local_override_is_never_committed()
    {
        Assert.Contains("Directory.Build.local.props", File.ReadAllText(Repo.Path(".gitignore")));
    }

    [Fact]
    public void The_analyzer_skip_is_off_in_CI_and_in_the_final_check()
    {
        var props = File.ReadAllText(Repo.Path("Directory.Build.props"));
        var gate = "'$(DOTNET_FAST_COMPILE)' == '1' And '$(CI)' != 'true' And '$(GITHUB_ACTIONS)' != 'true' And '$(ContinuousIntegrationBuild)' != 'true' And '$(CHARGEHAND_FULL_CHECK)' != '1'";
        Assert.Contains(gate, props);
        Assert.Contains("<RunAnalyzers>false</RunAnalyzers>", props);
        Assert.DoesNotContain("DOTNET_FAST_COMPILE", File.ReadAllText(Repo.Path(".github", "workflows", "ci.yml")));
    }
}
