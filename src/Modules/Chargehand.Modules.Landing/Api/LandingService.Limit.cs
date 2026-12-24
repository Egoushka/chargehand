namespace Chargehand.Modules.Landing.Api;

/// <summary>The time limit of a silent check, from the repository's own record.</summary>
public sealed partial class LandingService
{
    /// <summary>How long a landing of this repository normally takes at most, submit to verdict, from its own landed landings that ran a check; null with none
    /// yet. The upper fence of their times (Q3 + 1.5 x IQR, as in <c>ws land flow</c>), or the longest below four of them. A check that shows no sign of life for
    /// longer is dead, not slow. The slowest landing ever was the bound before: one 67-minute landing gave every later hang 67 minutes (2026-12-24).</summary>
    public TimeSpan? NormalLimit(string repo)
    {
        var submitted = new Dictionary<string, DateTimeOffset>();
        var took = new List<double>();
        foreach (var r in Ledger.Rows().Where(r => Field(r, "repo").Equals(repo, StringComparison.OrdinalIgnoreCase)))
        {
            if (!DateTimeOffset.TryParse(Field(r, "at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
                continue;
            var id = Field(r, "id");
            if (Field(r, "kind") == "stage" && Field(r, "what") == "submitted")
                submitted.TryAdd(id, when);   // a resend keeps the first time
            else if (Field(r, "kind") == "verdict" && Field(r, "outcome").Equals("landed", StringComparison.OrdinalIgnoreCase) && Field(r, "test_runs") != "0" && submitted.TryGetValue(id, out var from))
                took.Add((when - from).TotalSeconds);
        }
        return UpperFence(took) is { } s ? TimeSpan.FromSeconds(s) : null;
    }

    /// <summary>Tukey's upper fence with Python's exclusive quartiles, which <c>ws land flow</c> uses; the longest value below four of them.</summary>
    public static double? UpperFence(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        if (v.Length < 4)
            return v.Length == 0 ? null : v[^1];
        double Quartile(int q)
        {
            var at = q * (v.Length + 1);
            var j = Math.Clamp(at / 4, 1, v.Length - 1);
            var delta = at - j * 4;
            return (v[j - 1] * (4 - delta) + v[j] * delta) / 4;
        }
        var (q1, q3) = (Quartile(1), Quartile(3));
        return q3 + 1.5 * (q3 - q1);
    }
}
