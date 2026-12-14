using Chargehand.Modules.Economics.Api;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Tests;

public class LedgerReportTests
{
    private static readonly PoolsSettings Pools = new(Enabled: true, DefaultTier: "t", Tiers: [new("t", ["free/m", "paid/m"])],
        Order: [new("free", PoolKinds.Free, ["free/m"]), new("sub", PoolKinds.Weekly, ["paid/m"])]);

    private static readonly IPriceTable Prices = new PriceTable(new Dictionary<string, ModelPrice> { ["opus"] = new(15m, 75m, 1.5m, 18.75m) });

    private static RunLogData Log(params (string Id, RunRoute? Route, IReadOnlyList<RunRoute>? Routes, int HoursAgo)[] runs) => new([],
        [.. runs.Select(r => Fixtures.Run(r.Id, "driven", "o/r", 0.5m, 0).Run with { Route = r.Route, Routes = r.Routes, Finished = Fixtures.Now.AddHours(-r.HoursAgo) })], [], []);

    [Fact]
    public void A_run_row_names_its_pool_and_whether_it_was_paid_and_prices_the_same_tokens_at_opus()
    {
        var data = Log(("a", new RunRoute("free", "t", "free/m"), null, 1), ("b", new RunRoute("sub", "t", "paid/m"), null, 2));

        var report = LedgerReportBuilder.Build(data, Pools, Prices, Fixtures.Now.AddDays(-1), Fixtures.Now, Fixtures.Now);

        Assert.Equal(["a", "b"], report.Rows.Select(r => r.RunId));
        Assert.False(report.Rows[0].Paid);
        Assert.True(report.Rows[1].Paid);
        Assert.Equal((100 * 15m + 10 * 75m) / 1_000_000m, report.Rows[0].OpusUsd);
        Assert.Equal(report.Rows[0].OpusUsd, report.Rows[0].AvoidedUsd);
        Assert.Null(report.Rows[1].AvoidedUsd);
        Assert.Equal(1, report.FreeShare.Free);
        Assert.Equal(2, report.FreeShare.Total);
    }

    [Fact]
    public void A_run_with_no_route_is_counted_apart_and_a_pool_change_inside_a_run_is_a_notch()
    {
        var moved = new[] { new RunRoute("free", "t", "free/m"), new RunRoute("sub", "t", "paid/m") };
        var data = Log(("a", null, null, 1), ("b", null, moved, 2));

        var report = LedgerReportBuilder.Build(data, Pools, Prices, Fixtures.Now.AddDays(-1), Fixtures.Now, Fixtures.Now);

        Assert.Equal(1, report.Unrouted);
        var notch = Assert.Single(report.River.Notches);
        Assert.Equal(("free", "sub"), (notch.From, notch.To));
        Assert.Equal("sub", Assert.Single(report.River.Lanes).Pool);
    }

    [Fact]
    public void The_river_has_about_48_buckets_whatever_the_span_and_runs_outside_it_are_left_out()
    {
        var data = Log(("in", new RunRoute("free", "t", "free/m"), null, 1), ("old", new RunRoute("free", "t", "free/m"), null, 100));

        var report = LedgerReportBuilder.Build(data, Pools, Prices, Fixtures.Now.AddDays(-1), Fixtures.Now, Fixtures.Now);

        Assert.Equal("in", Assert.Single(report.Rows).RunId);
        Assert.Equal(48, Assert.Single(report.River.Lanes).Runs.Count);
        Assert.Equal(1800, report.River.StepSeconds);
    }
}
