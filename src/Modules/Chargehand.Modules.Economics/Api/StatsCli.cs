using System.Globalization;
using System.Text;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Api;

/// <summary><c>chargehand stats report --since &lt;time&gt; [--json]</c>: billed dollars, price-table dollars and subscription share per day, model and account (slice 1 of the
/// subscription-dollars-and-stats spec). Exit 0; 2 on a usage error.</summary>
public static class StatsCli
{
    private const string Usage = "usage: chargehand stats report --since <time> [--json]";

    public static async Task<int> RunAsync(IReadOnlyList<string> args, RunLogData data, TextWriter output, TextWriter error, DateTimeOffset now, Func<StatsReport, string> json,
        CancellationToken ct)
    {
        var asJson = args.Contains("--json");
        var rest = args.Where(a => a != "--json").ToList();
        if (rest.Count != 2 || rest[0] != "--since" || !DateTimeOffset.TryParse(rest[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since))
        {
            error.WriteLine(Usage);
            return 2;
        }

        var report = StatsReportBuilder.Build(data, now, since);
        output.Write(asJson ? json(report) + "\n" : Render(report));
        return 0;
    }

    public static string Render(StatsReport report)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"rows since {report.Since:u}: {report.Rows.Count}");
        text.AppendLine("date | account | model | billed usd | usd at api price | 7d share pts | 5h share pts");
        foreach (var r in report.Rows)
            text.AppendLine(CultureInfo.InvariantCulture,
                $"{r.Date} | {r.Account} | {r.Model} | {r.BilledUsd:F2} | {r.UsdAtApiPrice:F2} | {Show(r.SevenDaySharePts)} | {Show(r.FiveHourSharePts)}");
        foreach (var note in report.NotRecorded)
            text.AppendLine("note: " + note);
        return text.ToString();
    }

    private static string Show(decimal? value) => value is { } v ? v.ToString("F2", CultureInfo.InvariantCulture) : "-";
}
