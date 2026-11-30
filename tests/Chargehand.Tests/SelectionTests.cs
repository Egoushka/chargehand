using System.Text.Json;
using Chargehand.Bench;

namespace Chargehand.Tests;

/// <summary>The replay draw (cycle B spec, decision 4): the same seed gives the same set, and the set meets the size bands, the cap per repository, the repository and ecosystem counts and both authors.</summary>
public sealed class SelectionTests
{
    private static IReadOnlyList<ReplayCandidate> Pool() =>
        ReplaySelector.ReadCandidates(Path.Combine(AppContext.BaseDirectory, "../../../../../evals/replay-candidates.example.json"));

    private static readonly DateTimeOffset Cutoff = DateTimeOffset.Parse("2026-06-30T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void SameSeedGivesTheSameDraw()
    {
        var rules = new ReplaySelectionRules(Seed: 42, PreferAfter: Cutoff);
        var a = ReplaySelector.Draw(Pool(), rules);
        var b = ReplaySelector.Draw(Pool(), rules);
        Assert.Equal(a.Chosen.Select(c => c.Id), b.Chosen.Select(c => c.Id));
        Assert.NotEqual(a.Chosen.Select(c => c.Id), ReplaySelector.Draw(Pool(), rules with { Seed = 43 }).Chosen.Select(c => c.Id));
    }

    [Fact]
    public void DrawMeetsDecisionFour()
    {
        var pick = ReplaySelector.Draw(Pool(), new ReplaySelectionRules(Seed: 1, PreferAfter: Cutoff));
        Assert.Empty(pick.Problems);
        Assert.Equal(20, pick.Chosen.Count);
        Assert.Equal(20, pick.Chosen.Select(c => c.Id).Distinct().Count());
        Assert.All(pick.Chosen, c => Assert.True(c.Valid));
        Assert.Equal(8, pick.Bands["small"]);
        Assert.Equal(8, pick.Bands["medium"]);
        Assert.Equal(4, pick.Bands["large"]);
        Assert.True(pick.Chosen.Select(c => c.Repository).Distinct().Count() >= 4);
        Assert.True(pick.Chosen.Select(c => c.Ecosystem).Distinct().Count() >= 3);
        Assert.All(pick.Chosen.GroupBy(c => c.Repository), g => Assert.True(g.Count() <= 5));
        Assert.Contains(pick.Chosen, c => c.AgentWritten);
        Assert.Contains(pick.Chosen, c => !c.AgentWritten);
        Assert.True(pick.DroppedInvalid > 0);
    }

    [Fact]
    public void LateMergesComeFirst()
    {
        var pool = Pool();
        var pick = ReplaySelector.Draw(pool, new ReplaySelectionRules(PreferAfter: Cutoff));
        Assert.True(pick.AfterCutoff > 0);
        Assert.Equal(pick.Chosen.Count(c => c.MergedAt > Cutoff), pick.AfterCutoff);
    }

    [Fact]
    public void ASmallPoolNamesWhatItCouldNotMeet()
    {
        var one = Pool().Where(c => c.Repository == "alpha-lib").ToList();
        var pick = ReplaySelector.Draw(one, new ReplaySelectionRules());
        Assert.Contains(pick.Problems, p => p.Contains("repositories"));
        Assert.Contains(pick.Problems, p => p.Contains("ecosystems"));
        Assert.True(pick.Chosen.Count <= 5);
    }
}
