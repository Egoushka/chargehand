using System.Diagnostics;

namespace Chargehand.Kernel.Tests;

/// <summary>Prints the cost of one <see cref="DiffScan.Scan"/> on the same large diff for both backends (ADR 0108). Run: <c>scripts/bench-diffscan.sh</c>.
/// The test asserts only that the two answer alike; the numbers are the output.</summary>
public class DiffScanBenchmarkTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Both_backends_find_the_same_on_a_large_diff_and_report_their_cost()
    {
        var aws = "AKIA" + "IOSFODNN7EXAMPLE";
        var sb = new System.Text.StringBuilder();
        for (var f = 0; f < 200; f++)
        {
            sb.Append("diff --git a/src/f" + f + ".cs b/src/f" + f + ".cs\n--- a/src/f" + f + ".cs\n+++ b/src/f" + f + ".cs\n@@ -0,0 +1,100 @@\n");
            for (var l = 0; l < 100; l++)
                sb.Append(f % 50 == 0 && l == 7 ? "+var key = \"" + aws + "\";\n" : "+    var value" + l + " = Compute(input, " + l + "); // ordinary added line number " + l + " of file " + f + "\n");
        }
        var diff = sb.ToString();
        string[] literals = ["not-in-this-diff-at-all-1", "another-credential-literal-2"];
        string[] paths = [.. Enumerable.Range(0, 200).Select(i => "src/f" + i + ".cs")];

        Assert.True(DiffScanNative.IsAvailable, "the Rust library did not load");
        var managed = DiffScan.ScanManaged(diff, literals, paths);
        var native = DiffScanNative.Scan(diff, literals, paths)!;
        Assert.Equal(managed.Count, native.Count);
        Assert.All(managed, m => Assert.Contains(m, native));

        output.WriteLine("diff: " + diff.Length / 1024 + " KiB, 20000 added lines, " + managed.Count + " findings");
        foreach (var (name, scan) in new (string, Func<object?>)[]
        {
            ("C#  ", () => DiffScan.ScanManaged(diff, literals, paths)),
            ("Rust", () => DiffScanNative.Scan(diff, literals, paths)),
        })
        {
            for (var i = 0; i < 20; i++) scan();
            const int Runs = 200;
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < Runs; i++) scan();
            sw.Stop();
            var line = name + ": " + (long)(sw.Elapsed.TotalMilliseconds * 1_000_000 / Runs) + " ns per Scan";
            output.WriteLine(line);
            Console.Error.WriteLine("BENCH " + line);
        }
    }
}
