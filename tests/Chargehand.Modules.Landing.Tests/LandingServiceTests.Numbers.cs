using Chargehand.Modules.Landing.Api;

namespace Chargehand.Modules.Landing.Tests;

public sealed partial class LandingServiceTests
{
    [Theory]
    [InlineData("ws test counts: selected=5 reused=2 run=3\n3 of 3 test files pass\n", "counted 5 2 3")]
    [InlineData("ws test counts: selected=6 reused=6 run=0\nwarm: this exact tree passed before\n", "counted 6 6 0")]
    [InlineData("cached 4 of 9 test files from the store\n9 of 9 test files pass, 2 known red\n", "counted 9 4 5")]
    [InlineData("7 of 7 test files pass\n", "counted 7 0 7")]
    [InlineData("ws test counts: selected=0 reused=0 run=0\nloadscope: no systemd-run here\ncached 1019 of 1027 test files from the store\nws test counts: selected=1027 reused=1019 run=8\n", "counted 1027 1019 8")]
    [InlineData("warm: this exact tree passed before\n", "warm-tree unknown unknown unknown")]
    [InlineData("all good\n", "unknown unknown unknown unknown")]
    public async Task A_passing_check_is_recorded_with_the_files_it_selected_reused_and_ran(string output, string expected)
    {
        // Filler after the lines: they are read from the whole output, not from the tail that is kept.
        var report = output + string.Concat(Enumerable.Repeat("filler\n", 60)) + "load-gate: admitted after 12s, 4 workers (quiet)\nthe end\n";
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), new ProcessCheckRunner());
        var change = Change("numbers", ("report.txt", report)) with { Checks = [new("unit", "cat report.txt")] };

        Assert.Equal(LandOutcome.Landed, (await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);

        var row = Assert.Single(CheckRows(svc, "numbers"));
        Assert.Equal(expected, $"{row["files"][0]} {row["selected"][0]} {row["reused"][0]} {row["run"][0]}");
        Assert.Equal(("unit", "run", "0", "1", "12"), (row["check"][0], row["source"][0], row["ahead"][0], row["passed"][0], row["gate_s"][0]));
        Assert.EndsWith("the end", row["tail"][0], StringComparison.Ordinal);
        Assert.InRange(row["tail"][0].Length, 1, 2000);
        Assert.True(double.Parse(row["run_s"][0], System.Globalization.CultureInfo.InvariantCulture) >= 0);
    }

    [Fact]
    public async Task The_kept_tail_of_a_passing_check_holds_no_key_and_no_listed_value()
    {
        const string Listed = "made-up-listed-value";
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc"), Literals: [Listed]), new GitMirror(), new ProcessCheckRunner());
        // Put together by the shell, so neither value is in the change itself, which the scan would refuse.
        var change = Change("tail", ("t.txt", "t\n")) with { Checks = [new("unit", "printf 'key AKIA%s\\n' IOSFODNN7EXAMPLE; printf '%s-listed-value\\n' made-up")] };

        Assert.Equal(LandOutcome.Landed, (await svc.SubmitAsync(change).WaitAsync(TimeSpan.FromSeconds(60))).Outcome);

        var tail = Assert.Single(CheckRows(svc, "tail"))["tail"][0];
        Assert.Contains("key ", tail, StringComparison.Ordinal);
        Assert.DoesNotContain("IOSFODNN7EXAMPLE", tail, StringComparison.Ordinal);
        Assert.DoesNotContain(Listed, tail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_that_waited_records_how_long_and_behind_which_landing()
    {
        var gate = new GateRunner("holds");
        var svc = new LandingService(new LandingOptions(Path.Combine(_dir.Path, "svc")), new GitMirror(), gate);
        var holds = svc.SubmitAsync(Named("holds", "holds.txt"));
        await gate.StartedAsync("holds");
        var waits = svc.SubmitAsync(Named("waits", "waits.txt"));
        await Task.WhenAny(waits, Task.Delay(TimeSpan.FromSeconds(1.2)));
        gate.Release("holds");
        await Task.WhenAll(holds, waits).WaitAsync(TimeSpan.FromSeconds(60));

        var first = Assert.Single(CheckRows(svc, "holds"));
        var row = Assert.Single(CheckRows(svc, "waits"));
        Assert.Equal([""], first["behind"]);
        Assert.Equal(["holds"], row["behind"]);
        Assert.Equal("0", row["restarts"][0]);
        Assert.True(Seconds(row, "queue_s") >= 1, "the turn came after the one in front");
        Assert.True(Seconds(row, "wait_s") >= Seconds(row, "queue_s"), "the check began after the turn");
        Assert.True(Seconds(row, "prepare_s") >= 0);
    }

    private static double Seconds(Dictionary<string, string[]> row, string field) => double.Parse(row[field][0], System.Globalization.CultureInfo.InvariantCulture);

    private static List<Dictionary<string, string[]>> CheckRows(LandingService svc, string id) =>
        [.. svc.Ledger.Rows("stage", id).Where(r => r["what"][0] == "check")];
}
