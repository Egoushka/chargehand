using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chargehand.Bench;

/// <summary>One merged pull request considered for the replay set (<c>replay-candidates/v1</c> is a JSON array of these). <see cref="Lines"/> is added plus removed lines without generated files;
/// <see cref="Valid"/> is the oracle verdict of <c>bench replay baseline</c>. Candidate files hold real pull requests, so they stay in the gitignored <c>runs/</c>.</summary>
public sealed record ReplayCandidate(string Id, string Repository, string Ecosystem, int Lines, bool AgentWritten, DateTimeOffset MergedAt, bool Valid = true);

/// <summary>What the draw may ask for (cycle B spec, decision 4). The size bands come from line counts, the quotas from the share the spec names (8 small, 8 medium, 4 large of 20) scaled to <see cref="Count"/>.</summary>
public sealed record ReplaySelectionRules(int Count = 20, int Seed = 1, int MaxPerRepository = 5, int MinRepositories = 4, int MinEcosystems = 3, DateTimeOffset? PreferAfter = null)
{
    public const int SmallBelow = 50, LargeAbove = 300;
}

/// <param name="Problems">Each decision-4 requirement the pool could not meet; empty when the draw meets them all.</param>
public sealed record ReplaySelection(IReadOnlyList<ReplayCandidate> Chosen, int DroppedInvalid, int AfterCutoff, IReadOnlyDictionary<string, int> Bands, IReadOnlyList<string> Problems);

public static class ReplaySelector
{
    public static string Band(int lines) => lines < ReplaySelectionRules.SmallBelow ? "small" : lines <= ReplaySelectionRules.LargeAbove ? "medium" : "large";

    /// <summary>A stratified draw with a recorded seed: the same pool and seed always give the same set. Candidates after <see cref="ReplaySelectionRules.PreferAfter"/> go first inside a band; the repository cap holds
    /// throughout; the variety requirements (repositories, ecosystems, both authors) are met by swapping in a missing kind before the rest of a band fills.</summary>
    public static ReplaySelection Draw(IReadOnlyList<ReplayCandidate> pool, ReplaySelectionRules rules)
    {
        var valid = pool.Where(c => c.Valid).DistinctBy(c => c.Id).ToList();
        var after = rules.PreferAfter;
        bool Late(ReplayCandidate c) => after is { } a && c.MergedAt > a;
        var ordered = valid.OrderBy(c => Late(c) ? 0 : 1).ThenBy(c => Hash(rules.Seed, c.Id), StringComparer.Ordinal).ToList();

        var quota = Quotas(rules.Count);
        var chosen = new List<ReplayCandidate>();
        var perRepo = new Dictionary<string, int>();

        bool Take(ReplayCandidate c)
        {
            if (chosen.Count >= rules.Count || chosen.Contains(c) || perRepo.GetValueOrDefault(c.Repository) >= rules.MaxPerRepository) return false;
            chosen.Add(c);
            perRepo[c.Repository] = perRepo.GetValueOrDefault(c.Repository) + 1;
            return true;
        }

        // Variety first, one candidate at a time per missing kind, each from a band that still has room.
        var left = new Dictionary<string, int>(quota);
        bool TakeFrom(Func<ReplayCandidate, bool> want)
        {
            foreach (var c in ordered.Where(want))
            {
                var band = Band(c.Lines);
                if (left[band] > 0 && Take(c)) { left[band]--; return true; }
            }
            return false;
        }
        while (chosen.Select(c => c.Repository).Distinct().Count() < rules.MinRepositories && TakeFrom(c => !chosen.Any(x => x.Repository == c.Repository))) { }
        while (chosen.Select(c => c.Ecosystem).Distinct().Count() < rules.MinEcosystems && TakeFrom(c => !chosen.Any(x => x.Ecosystem == c.Ecosystem))) { }
        if (valid.Any(c => c.AgentWritten) && !chosen.Any(c => c.AgentWritten)) TakeFrom(c => c.AgentWritten);
        if (valid.Any(c => !c.AgentWritten) && !chosen.Any(c => !c.AgentWritten)) TakeFrom(c => !c.AgentWritten);

        foreach (var band in quota.Keys)
            foreach (var c in ordered.Where(c => Band(c.Lines) == band))
            {
                if (left[band] <= 0) break;
                if (Take(c)) left[band]--;
            }
        // A band the pool could not fill lends its room to the others.
        foreach (var c in ordered)
            if (chosen.Count < rules.Count) Take(c);

        var problems = new List<string>();
        if (chosen.Count < rules.Count) problems.Add($"only {chosen.Count} of {rules.Count} candidates fit the rules");
        var repos = chosen.Select(c => c.Repository).Distinct().Count();
        if (repos < rules.MinRepositories) problems.Add($"{repos} repositories, at least {rules.MinRepositories} wanted");
        var ecos = chosen.Select(c => c.Ecosystem).Distinct().Count();
        if (ecos < rules.MinEcosystems) problems.Add($"{ecos} ecosystems, at least {rules.MinEcosystems} wanted");
        if (!chosen.Any(c => c.AgentWritten) || !chosen.Any(c => !c.AgentWritten)) problems.Add("agent-written and human-written pull requests are not both present");
        var bands = chosen.GroupBy(c => Band(c.Lines)).ToDictionary(g => g.Key, g => g.Count());
        foreach (var b in quota.Keys) bands.TryAdd(b, 0);

        var ordering = chosen.OrderBy(c => Hash(rules.Seed, c.Id), StringComparer.Ordinal).ToList();
        return new ReplaySelection(ordering, pool.Count(c => !c.Valid), chosen.Count(Late), bands, problems);
    }

    /// <summary>8 : 8 : 4 of 20, scaled; the remainder goes to the medium band.</summary>
    internal static Dictionary<string, int> Quotas(int count)
    {
        var small = count * 8 / 20;
        var large = count * 4 / 20;
        return new Dictionary<string, int> { ["small"] = small, ["medium"] = count - small - large, ["large"] = large };
    }

    private static string Hash(int seed, string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{id}")));

    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static IReadOnlyList<ReplayCandidate> ReadCandidates(string path) =>
        JsonSerializer.Deserialize<List<ReplayCandidate>>(File.ReadAllText(path), Options) ?? throw new BenchException($"{path} is empty");
}
