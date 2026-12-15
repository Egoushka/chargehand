using Chargehand.Config;
using Xunit;

namespace Chargehand.Tests;

/// <summary>Issue 1305: no verification timeout is a number in settings, presets or the verify-branch call; it comes from the repository's history or the live host.</summary>
public sealed class VerifyTimeoutIsDerivedTests
{
    [Fact]
    public void The_verify_settings_name_no_timeout_unless_the_operator_does()
    {
        Assert.Null(new VerifySettings().TimeoutSeconds);
        Assert.Null(new VerifySettings(null, 2).TimeoutSeconds);
    }

    [Fact]
    public void No_shipped_preset_fixes_a_verify_timeout()
    {
        var presets = Directory.EnumerateFiles(Repo.Path("presets"), "*.yaml").ToList();
        Assert.NotEmpty(presets);
        foreach (var preset in presets)
            Assert.DoesNotContain("timeout_seconds", File.ReadAllText(preset), StringComparison.Ordinal);
    }

    [Fact]
    public void The_verify_branch_call_passes_the_timeout_it_was_given()
    {
        foreach (var file in new[] { Repo.Path("src", "Modules", "Chargehand.Modules.Handover", "Api", "ContainerVerifier.cs"), Repo.Path("src", "Chargehand.Automation", "Bench", "AcceptanceRunner.cs") })
        {
            var line = File.ReadLines(file).First(l => l.Contains("\"--timeout-seconds\"", StringComparison.Ordinal) || l.Contains("var seconds", StringComparison.Ordinal));
            Assert.DoesNotMatch(@"TimeSpan\.From(Seconds|Minutes|Hours)\(\s*\d", line);
            Assert.DoesNotMatch(@"""--timeout-seconds""\s*,\s*""?\d", line);
        }
    }

    [Fact]
    public void The_handover_names_no_minutes_for_its_tests_but_a_git_command()
    {
        var api = Repo.Path("src", "Modules", "Chargehand.Modules.Handover", "Api");
        foreach (var file in Directory.EnumerateFiles(api, "Handover*.cs").Concat(Directory.EnumerateFiles(api, "ContainerVerifier.cs")))
            Assert.DoesNotContain(File.ReadLines(file), l => l.Contains("TimeSpan.FromMinutes(", StringComparison.Ordinal) && !l.Contains("GitTimeout", StringComparison.Ordinal));
    }
}
