using System.Text.Json;
using System.Text.Json.Serialization;
using Chargehand.Config;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Evals;

using Chargehand.Modules.Evaluation.Api;

/// <summary>One arm of the comparison. <c>PassRatePerUsd</c> is null when the arm spent no money: free calls cost 0, so the ratio is undefined there, not infinite.</summary>
public sealed record BestOfNArm(int Tasks, int Passed, double PassRate, decimal Usd, long Tokens, long FreeTokens, long PaidTokens, int Escalated, double? PassRatePerUsd,
    IReadOnlyList<string> UnpricedModels);

/// <summary>The file `chargehand eval best-of-n` writes.</summary>
/// <param name="Source"><c>fixture</c> when any row is an example, else <c>runs</c>.</param>
public sealed record BestOfNReport(string Source, bool Fixture, BestOfNArm BestOfN, BestOfNArm SingleSonnet, string? BetterPerDollar)
{
    public static IReadOnlyList<BestOfNRecord> Load(string path) =>
        [.. File.ReadLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<BestOfNRecord>(l, Profile.Json)!)];

    public static BestOfNReport Build(IReadOnlyList<BestOfNRecord> rows, IPriceTable prices)
    {
        var fixture = rows.Any(r => r.Fixture);
        var best = Arm(rows.Where(r => r.Arm == BestOfNRecord.BestOfNArm).ToList(), prices);
        var single = Arm(rows.Where(r => r.Arm == BestOfNRecord.SingleArm).ToList(), prices);
        var better = best.PassRatePerUsd is { } b && single.PassRatePerUsd is { } s ? b > s ? "best_of_n" : b < s ? "single_sonnet" : null : null;
        return new BestOfNReport(fixture ? "fixture" : "runs", fixture, best, single, better);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    private static readonly JsonSerializerOptions Options = new(Profile.Json) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    private static BestOfNArm Arm(List<BestOfNRecord> rows, IPriceTable prices)
    {
        var unpriced = new SortedSet<string>(StringComparer.Ordinal);
        decimal usd = 0;
        long free = 0, paid = 0;
        foreach (var call in rows.SelectMany(r => r.Calls))
        {
            if (call.Free)
            {
                free += call.TotalTokens;
                continue;
            }
            paid += call.TotalTokens;
            if (prices.PriceUsd(call.Model, call.Tokens) is { } price)
                usd += price;
            else
                unpriced.Add(call.Model);
        }
        free += rows.Sum(r => r.Ranking?.Evidence.Where(e => e.Kind == "critic").Sum(e => e.Tokens.Input + e.Tokens.Output + e.Tokens.Reasoning + e.Tokens.CacheRead + e.Tokens.CacheWrite) ?? 0);
        var passed = rows.Count(r => r.Passed);
        var rate = rows.Count == 0 ? 0 : (double)passed / rows.Count;
        return new BestOfNArm(rows.Count, passed, rate, usd, free + paid, free, paid, rows.Count(r => r.Escalation is not null),
            usd > 0 && unpriced.Count == 0 ? rate / (double)usd : null, [.. unpriced]);
    }
}
