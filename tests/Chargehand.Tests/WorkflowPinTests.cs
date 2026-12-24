using System.Text.RegularExpressions;

namespace Chargehand.Tests;

// The parts of one action repository (codeql-action's init and analyze) refuse to run together at two versions. Dependabot bumped them in separate pull
// requests, only one merged, and every CodeQL run failed until somebody read a tag's workflow run: CodeQL does not run on pull requests.
public sealed class WorkflowPinTests
{
    [Fact]
    public void One_workflow_pins_every_part_of_an_action_repository_at_one_commit()
    {
        var parts = 0;
        foreach (var file in Directory.GetFiles(Repo.Path(".github/workflows"), "*.yml"))
            foreach (var action in Regex.Matches(File.ReadAllText(file), @"uses:\s*([\w.-]+/[\w.-]+)/[\w./-]+@([0-9a-f]{40})").GroupBy(m => m.Groups[1].Value))
            {
                parts += action.Count();
                var commits = action.Select(m => m.Groups[2].Value).Distinct().ToList();
                Assert.True(commits.Count == 1, $"{Path.GetFileName(file)}: {action.Key} is pinned at {commits.Count} commits: {string.Join(", ", commits)}");
            }

        Assert.True(parts >= 2, "no multi-part action found: the pattern no longer matches the workflows");
    }
}
