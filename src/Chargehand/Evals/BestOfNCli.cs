using System.Text.Json;
using Chargehand.Config;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Evals;

using Chargehand.Modules.Evaluation.Api;

/// <summary>
/// <c>chargehand eval best-of-n [runs.jsonl] [--fixture] [--out file]</c>: pass rate per dollar for
/// best-of-N against single paid runs. Runs come from <c>runs/best-of-n.jsonl</c>; with none, or with <c>--fixture</c>, the
/// example rows in <c>evals/best-of-n.fixture.jsonl</c> stand in and the report says so. Profile-free: it reads files and prints.
/// </summary>
public static class BestOfNCli
{
    public const string RunsFile = "runs/best-of-n.jsonl";
    public const string FixtureFile = "evals/best-of-n.fixture.jsonl";
    public const string DefaultOut = "runs/best-of-n-report.json";

    public static int Run(IReadOnlyList<string> args, string root, string? profilePath, TextWriter output, TextWriter error)
    {
        string? Option(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var runs = args.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || args[i - 1] != "--out")).FirstOrDefault()
            ?? Path.Combine(root, RunsFile);
        var useFixture = args.Contains("--fixture") || !File.Exists(runs);
        var path = useFixture ? Path.Combine(root, FixtureFile) : runs;
        if (!File.Exists(path))
        {
            error.WriteLine($"no runs at {runs} and no fixture at {path}");
            return 2;
        }
        var report = BestOfNReport.Build(BestOfNReport.Load(path), new PriceTable(PriceCatalog.Shipped));
        var outFile = Path.GetFullPath(Option("--out") ?? Path.Combine(root, DefaultOut));
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        File.WriteAllText(outFile, report.ToJson() + "\n");
        output.WriteLine($"{report.Source}: best_of_n {report.BestOfN.Passed}/{report.BestOfN.Tasks}, single {report.SingleSonnet.Passed}/{report.SingleSonnet.Tasks} -> {outFile}");
        return 0;
    }
}
