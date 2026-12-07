using System.Globalization;
using System.Text;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Api;

/// <summary><c>chargehand cost report --since &lt;time&gt; [--json]</c>: every finished run since a time, labelled with issue, pr, task class and outcome, and what that says about cost per merged issue,
/// reviews per merged pull request, the free-first route, the billing pool and the day of a spike. Exit 0; 1 when any run has a label UNKNOWN (A1); 2 on a usage error.</summary>
public static class CostLedgerCli
{
    private const string Usage = "usage: chargehand cost report --since <time> [--json]";

    public static async Task<int> RunAsync(IReadOnlyList<string> args, RunLogData data, IPullRequestStates states, TextWriter output, TextWriter error, DateTimeOffset now,
        Func<CostLedgerReport, string> json, CancellationToken ct)
    {
        var asJson = args.Contains("--json");
        var rest = args.Where(a => a != "--json").ToList();
        if (rest.Count != 2 || rest[0] != "--since" || !DateTimeOffset.TryParse(rest[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since))
        {
            error.WriteLine(Usage);
            return 2;
        }

        var report = await CostLedgerBuilder.BuildAsync(data, states, now, since, ct).ConfigureAwait(false);
        output.Write(asJson ? json(report) + "\n" : Render(report));
        return CostLedgerBuilder.ExitCode(report);
    }

    public static string Render(CostLedgerReport report)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"runs since {report.Since:u}: {report.Rows.Count}, driven usd {report.DrivenUsd:F2}");
        text.AppendLine(CultureInfo.InvariantCulture, $"usd per merged issue: {Show(report.UsdPerMergedIssue)}; reviews per merged pr: {Show(report.ReviewsPerMergedPr)}; free share: {Show(report.FreeShare)}");
        text.AppendLine("unknown: " + Pairs(report.Unknown) + "; not applicable: " + Pairs(report.NotApplicable));
        text.AppendLine("free-first route: " + Pairs(report.FreeRoutes));
        text.AppendLine("task class | model | runs | usd");
        foreach (var c in report.ByClassModel)
            text.AppendLine(CultureInfo.InvariantCulture, $"{c.TaskClass} | {c.Model} | {c.Runs} | {c.Usd:F2}");
        text.AppendLine("usd by day: " + string.Join(", ", report.UsdByDay.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Key} {d.Value:F2}"))));
        text.AppendLine("usd by pool: " + string.Join(", ", report.UsdByPool.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Key} {d.Value:F2}"))));
        foreach (var note in report.NotRecorded)
            text.AppendLine("note: " + note);
        return text.ToString();
    }

    private static string Show(decimal? value) => value is { } v ? v.ToString("F2", CultureInfo.InvariantCulture) : "-";

    private static string Pairs(IReadOnlyDictionary<string, int> counts) => counts.Count == 0 ? "none" : string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}"));
}
